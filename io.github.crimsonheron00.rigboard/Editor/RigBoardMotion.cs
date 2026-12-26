using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    /// <summary>1 つのキー（その時刻のポーズ）。ヒト型の筋肉の値で持つので、骨の名前や大きさが違っても使える</summary>
    [Serializable]
    public sealed class MotionKey
    {
        public float Time;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.identity;
        public float[] Muscles;

        public static MotionKey From(HumanPose pose, float time) => new MotionKey
        {
            Time = time, Position = pose.bodyPosition, Rotation = pose.bodyRotation, Muscles = (float[])pose.muscles.Clone(),
        };

        public HumanPose ToPose() => new HumanPose { bodyPosition = Position, bodyRotation = Rotation, muscles = (float[])Muscles.Clone() };
    }

    /// <summary>リグボードで作るモーション。キーはここに残り、いつでも続きから直せる。書き出すと .anim になる</summary>
    public sealed class RigBoardMotion : ScriptableObject
    {
        public const float FrameRate = 30f;

        public List<MotionKey> Keys = new List<MotionKey>();
        public float Length = 2f;
        public bool Loop = true;
        public AnimationClip Clip;

        public static float Snap(float time) => Mathf.Round(time * FrameRate) / FrameRate;

        public MotionKey KeyAt(float time) => Keys.Find(k => Mathf.Abs(k.Time - time) < 0.5f / FrameRate);

        public void SetKey(HumanPose pose, float time)
        {
            time = Snap(time);
            Keys.RemoveAll(k => Mathf.Abs(k.Time - time) < 0.5f / FrameRate);
            Keys.Add(MotionKey.From(pose, time));
            Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        }

        /// <summary>キーの間をなめらかにつなぐ曲線（画面での再生と書き出しで同じものを使う）。並びは 位置 3・向き 4・筋肉</summary>
        public AnimationCurve[] BuildCurves()
        {
            var keys = Keys.Where(k => k.Time <= Length + 0.001f).ToList();
            if (keys.Count == 0) return null;
            var curves = new AnimationCurve[7 + HumanTrait.MuscleCount];
            for (int c = 0; c < curves.Length; c++) curves[c] = new AnimationCurve();
            var times = keys.Select(k => k.Time).ToList();
            // くり返すときは、最後に最初のポーズを足して、つなぎ目をなくす
            if (Loop && keys.Count > 1 && Length - times[times.Count - 1] > 0.5f / FrameRate)
            {
                keys.Add(keys[0]);
                times.Add(Length);
            }
            // 1 枚だけのポーズも、長さのあるクリップにする
            if (keys.Count == 1)
            {
                keys.Add(keys[0]);
                times = new List<float> { 0f, Mathf.Max(Length, 1f / FrameRate) };
            }
            var last = keys[0].Rotation;
            for (int i = 0; i < keys.Count; i++)
            {
                var k = keys[i];
                // 同じ向きを表す 2 つの値のうち、前のキーに近い方を使う（遠回りに回らないように）
                var q = Quaternion.Dot(last, k.Rotation) < 0f ? new Quaternion(-k.Rotation.x, -k.Rotation.y, -k.Rotation.z, -k.Rotation.w) : k.Rotation;
                last = q;
                for (int a = 0; a < 3; a++) curves[a].AddKey(times[i], k.Position[a]);
                for (int a = 0; a < 4; a++) curves[3 + a].AddKey(times[i], q[a]);
                for (int m = 0; m < HumanTrait.MuscleCount; m++) curves[7 + m].AddKey(times[i], k.Muscles[m]);
            }
            foreach (var curve in curves)
                for (int i = 0; i < curve.length; i++)
                {
                    AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
                    AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
                }
            return curves;
        }

        public static HumanPose Evaluate(AnimationCurve[] curves, float time)
        {
            var pose = new HumanPose
            {
                bodyPosition = new Vector3(curves[0].Evaluate(time), curves[1].Evaluate(time), curves[2].Evaluate(time)),
                bodyRotation = new Quaternion(curves[3].Evaluate(time), curves[4].Evaluate(time), curves[5].Evaluate(time), curves[6].Evaluate(time)).normalized,
                muscles = new float[HumanTrait.MuscleCount],
            };
            for (int m = 0; m < pose.muscles.Length; m++) pose.muscles[m] = curves[7 + m].Evaluate(time);
            return pose;
        }

        /// <summary>筋肉の名前を、アニメーションクリップでの名前に直す（指だけ書き方が違う）</summary>
        public static string Attribute(string muscle)
        {
            var m = Regex.Match(muscle, @"^(Left|Right) (Thumb|Index|Middle|Ring|Little) (.+)$");
            return m.Success ? $"{m.Groups[1].Value}Hand.{m.Groups[2].Value}.{m.Groups[3].Value}" : muscle;
        }

        /// <summary>.anim に書き出す。前に書き出した物があれば同じファイルを書き換える（メニューへの登録が切れないように）</summary>
        public AnimationClip Export()
        {
            var curves = BuildCurves();
            if (curves == null) return null;
            var clip = Clip;
            if (clip == null)
            {
                clip = new AnimationClip();
                var path = AssetDatabase.GetAssetPath(this);
                AssetDatabase.CreateAsset(clip, AssetDatabase.GenerateUniqueAssetPath(path.Substring(0, path.Length - ".asset".Length) + ".anim"));
                Clip = clip;
                EditorUtility.SetDirty(this);
            }
            clip.ClearCurves();
            clip.frameRate = FrameRate;
            var root = new[] { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
            var bindings = root.Concat(HumanTrait.MuscleName.Select(Attribute)).Select(a => EditorCurveBinding.FloatCurve("", typeof(Animator), a)).ToArray();
            AnimationUtility.SetEditorCurves(clip, bindings, curves);
            // VRChat ではモーションで本体が移動しないので、位置と向きはポーズの側に入れる
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = Loop;
            settings.loopBlendOrientation = settings.loopBlendPositionY = settings.loopBlendPositionXZ = true;
            settings.keepOriginalOrientation = settings.keepOriginalPositionY = settings.keepOriginalPositionXZ = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
            AssetDatabase.SaveAssetIfDirty(this);
            return clip;
        }
    }
}
