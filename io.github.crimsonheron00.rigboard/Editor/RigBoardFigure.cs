using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>アバターの全身を正面から写した絵と、部位の場所。分身を写すので、シーンには触らない</summary>
    public sealed class RigBoardFigure
    {
        public Texture2D Image;
        /// <summary>部位の場所（絵の左上を 0、右下を 1 とした比）</summary>
        public readonly Dictionary<BodyPart, Vector2> Anchors = new Dictionary<BodyPart, Vector2>();

        /// <summary>付け足した目印の場所と、写している側を向いているか</summary>
        public readonly Dictionary<string, (Vector2 At, bool Front)> Marks = new Dictionary<string, (Vector2, bool)>();

        /// <summary>写す範囲（高さの半分と、真ん中の高さ）と、部位の場所</summary>
        internal static (float Size, float Middle, Dictionary<BodyPart, Vector3> Points) Frame(VRCAvatarDescriptor avatar, GameObject clone, int width, int height)
        {
            var animator = clone.GetComponent<Animator>();
            if (animator == null || !animator.isHuman) return default;
            var points = RigBoardParts.List.Select(p => (p.Part, Bone: animator.GetBoneTransform(p.Bone))).Where(p => p.Bone != null).ToDictionary(p => p.Part, p => p.Bone.position);
            // 頭を大きくすると目線も上がる。それに合わせて引いて写すと頭が大きく見えないので、元の大きさでの目の高さから写す範囲を決める
            var eye = avatar.ViewPosition.y;
            var top = eye * 1.22f;
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            var original = avatar.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var ratio = original != null ? RigBoardBody.Ratio(original).y : 1f;
            if (head != null && ratio > 0.01f)
            {
                var pivot = head.position.y;
                eye = pivot + (eye - pivot) / ratio;
                // 頭の飾りも入るように、目の高さから少し余裕を取る。はみ出すほど大きいときだけ、写す範囲を広げる
                top = Mathf.Max(eye * 1.22f, pivot + (eye * 1.12f - pivot) * ratio);
            }
            var bottom = Mathf.Min(0f, clone.transform.position.y) - eye * 0.04f;
            var half = points.Values.Max(p => Mathf.Abs(p.x)) + eye * 0.1f;
            return (Mathf.Max((top - bottom) * 0.5f, half * height / width), (top + bottom) * 0.5f, points);
        }

        public static RigBoardFigure Make(VRCAvatarDescriptor avatar, int width, int height, Color background, bool back = false)
        {
            var figure = new RigBoardFigure();
            var clone = RigBoardPoser.MakeClone(avatar);
            var view = new PreviewRenderUtility();
            var paint = RigBoardPaint.Make(avatar);
            try
            {
                view.AddSingleGO(clone);
                clone.SetActive(true);
                var (size, middle, points) = Frame(avatar, clone, width, height);
                if (points == null) return figure;
                paint.Apply(clone);
                var side = back ? -1f : 1f;

                var camera = view.camera;
                camera.orthographic = true;
                camera.orthographicSize = size;
                camera.transform.SetPositionAndRotation(new Vector3(0f, middle, 10f * side), Quaternion.Euler(0f, back ? 0f : 180f, 0f));
                camera.nearClipPlane = 0.1f;
                camera.farClipPlane = 20f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = background;
                view.lights[0].intensity = 1f;
                view.lights[0].transform.rotation = Quaternion.Euler(20f, back ? -10f : 170f, 0f);
                view.lights[1].intensity = 0f;
                view.ambientColor = new Color(0.45f, 0.45f, 0.45f);
                view.BeginStaticPreview(new Rect(0f, 0f, width, height));
                view.Render(false, false);
                figure.Image = view.EndStaticPreview();
                figure.Image.hideFlags = HideFlags.HideAndDontSave;

                points[BodyPart.Head] = new Vector3(0f, avatar.ViewPosition.y, 0f);
                Vector2 At(Vector3 p) => new Vector2(0.5f - p.x * side / (size * 2f * width / height), 0.5f - (p.y - middle) / (size * 2f));
                foreach (var p in points) figure.Anchors[p.Key] = At(p.Value);
                foreach (var (id, position, normal) in paint.Marks(clone)) figure.Marks[id] = (At(position), normal.z * side > 0f);
                return figure;
            }
            finally
            {
                view.Cleanup();
                paint.Dispose();
                if (clone != null) Object.DestroyImmediate(clone);
            }
        }

        public void Dispose()
        {
            if (Image != null) Object.DestroyImmediate(Image);
        }

        /// <summary>見た目に関わる物の、書き換えられた回数の合計。変わったら絵を描き直す（値を全部比べるより軽い）</summary>
        public static long Signature(VRCAvatarDescriptor avatar)
        {
            var sum = 17L;
            foreach (var t in avatar.GetComponentsInChildren<Transform>(true))
            {
                sum = sum * 31 + EditorUtility.GetDirtyCount(t) * 7L + EditorUtility.GetDirtyCount(t.gameObject) * 3L + (t.gameObject.activeSelf ? 1 : 0) + (t.CompareTag("EditorOnly") ? 2 : 0);
                if (t.localScale != Vector3.one) sum = sum * 31 + t.localScale.GetHashCode();
            }
            foreach (var a in avatar.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true)) sum = sum * 31 + a.Scale.GetHashCode();
            sum = sum * 31 + RigBoardPaint.Signature(avatar);
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                sum = sum * 31 + EditorUtility.GetDirtyCount(r);
                foreach (var m in r.sharedMaterials)
                    if (m != null) sum = sum * 31 + EditorUtility.GetDirtyCount(m) * 5L + m.GetInstanceID();
                if (!(r is SkinnedMeshRenderer s) || s.sharedMesh == null) continue;
                for (int i = 0; i < s.sharedMesh.blendShapeCount; i++) sum = sum * 31 + s.GetBlendShapeWeight(i).GetHashCode();
            }
            return sum;
        }
    }
}
