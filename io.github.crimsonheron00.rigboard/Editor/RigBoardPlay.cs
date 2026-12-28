using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using VRC.SDKBase.Editor.BuildPipeline;
using Layer = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;
using Object = UnityEngine.Object;

namespace RigBoard
{
    /// <summary>
    /// アップロードと同じ形に組み立てた分身を、再生モードに入らずに動かす。
    /// VRChat と同じ順番で動きの層を重ね、メニューや手の形の値を渡す。本物のアバターには触らない
    /// </summary>
    public sealed class RigBoardPlay : IDisposable
    {
        private const string Samples = "Packages/com.vrchat.avatars/Samples/AV3 Demo Assets/Animation/Controllers/";

        // 重ねる順番（後ろほど上）と、アバターに指定がないときに VRChat が使う動き
        private static readonly (Layer Type, string Default)[] Order =
        {
            (Layer.Base, "vrc_AvatarV3LocomotionLayer"), (Layer.Additive, "vrc_AvatarV3IdleLayer"), (Layer.Sitting, "vrc_AvatarV3SittingLayer"),
            (Layer.Gesture, "vrc_AvatarV3HandsLayer"), (Layer.Action, "vrc_AvatarV3ActionLayer"), (Layer.FX, "vrc_AvatarV3FaceLayer"),
        };

        /// <summary>少しずつ変わる重み</summary>
        private sealed class Fade
        {
            public float From, To, Time, Length;
            public float Next(float dt)
            {
                Time += dt;
                return Time >= Length ? To : Mathf.Lerp(From, To, Time / Length);
            }
            public bool Done => Time >= Length;
        }

        private sealed class Part
        {
            public Layer Type;
            public int Input;
            public AnimatorControllerPlayable Playable;
            public readonly Dictionary<string, AnimatorControllerParameterType> Parameters = new Dictionary<string, AnimatorControllerParameterType>();
            /// <summary>層ごとの、状態 → そこに入ったときにすること</summary>
            public readonly List<Dictionary<int, StateMachineBehaviour[]>> Behaviours = new List<Dictionary<int, StateMachineBehaviour[]>>();
            public int[] Entered;
            public Fade Fade;
            public readonly Dictionary<int, Fade> LayerFades = new Dictionary<int, Fade>();
        }

        private readonly GameObject _clone;
        private readonly Animator _animator;
        private readonly PreviewRenderUtility _view;
        private readonly VRCAvatarDescriptor _descriptor;
        private readonly List<Part> _parts = new List<Part>();
        private readonly Dictionary<string, float> _values = new Dictionary<string, float>();
        private readonly List<Object> _made = new List<Object>();
        private PlayableGraph _graph;
        private AnimationLayerMixerPlayable _mixer;
        private readonly float _eye;
        private bool _seated;
        private Dictionary<string, AnimationClip> _hands;

        public readonly VRCExpressionsMenu Menu;
        /// <summary>アバターに登録されているパラメータ（メニューから変えられるもの）</summary>
        public readonly List<VRCExpressionParameters.Parameter> Declared = new List<VRCExpressionParameters.Parameter>();
        public Vector2 Turn;
        public float Zoom = 1f;
        public bool Alive => _clone != null && _animator != null && _graph.IsValid();

        // ---------------------------------------------------------------------
        // 組み立て
        // ---------------------------------------------------------------------

        /// <summary>分身を組み立てる。組み立てに失敗したら null（理由は Console に出る）</summary>
        public static RigBoardPlay Make(VRCAvatarDescriptor avatar)
        {
            var clone = Object.Instantiate(avatar.gameObject);
            clone.name = avatar.gameObject.name + "(Clone)";
            var made = false;
            try
            {
                EditorUtility.DisplayProgressBar("リグボード", "アップロードと同じ形に組み立てています…", 0.5f);
                if (!VRCBuildPipelineCallbacks.OnPreprocessAvatar(clone) || clone == null) return null;
                var play = new RigBoardPlay(clone, avatar.ViewPosition.y);
                made = true;
                return play;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (!made)
                {
                    if (clone != null) Object.DestroyImmediate(clone);
                    VRCBuildPipelineCallbacks.OnPostprocessAvatar();
                }
            }
        }

        private RigBoardPlay(GameObject clone, float eye)
        {
            _clone = clone;
            _eye = eye;
            _descriptor = clone.GetComponent<VRCAvatarDescriptor>();
            _animator = clone.GetComponent<Animator>();
            Menu = _descriptor.expressionsMenu;
            if (_descriptor.expressionParameters != null) Declared.AddRange(_descriptor.expressionParameters.parameters.Where(p => p != null && !string.IsNullOrEmpty(p.name)));
            clone.transform.SetParent(null, false);
            clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            foreach (var t in clone.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.HideAndDontSave;
            // 編集中の Unity は、骨を動かしてもメッシュの形をすぐには作り直さないので、描くたびに作り直させる
            foreach (var r in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                r.forceMatrixRecalculationPerRender = true;
                r.updateWhenOffscreen = true;
            }
            _view = new PreviewRenderUtility();
            _view.AddSingleGO(clone);
            clone.SetActive(true);
            _view.camera.orthographic = true;
            _view.camera.nearClipPlane = 0.1f;
            _view.camera.farClipPlane = 40f;
            _view.camera.clearFlags = CameraClearFlags.SolidColor;
            _view.lights[0].intensity = 1f;
            _view.lights[1].intensity = 0f;
            _view.ambientColor = new Color(0.45f, 0.45f, 0.45f);
            _animator.applyRootMotion = false;
            _animator.runtimeAnimatorController = null;
            _animator.updateMode = AnimatorUpdateMode.Normal;
            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            Reset();
        }

        public void Dispose()
        {
            if (_graph.IsValid()) _graph.Destroy();
            _view.Cleanup();
            if (_clone != null) Object.DestroyImmediate(_clone);
            foreach (var o in _made)
                if (o != null) Object.DestroyImmediate(o);
            // 組み立てで作られた一時ファイルは、使い終わってから片付けてもらう
            VRCBuildPipelineCallbacks.OnPostprocessAvatar();
        }

        private AvatarMask MakeMask(params AvatarMaskBodyPart[] on)
        {
            var mask = new AvatarMask { hideFlags = HideFlags.HideAndDontSave };
            for (var p = AvatarMaskBodyPart.Root; p < AvatarMaskBodyPart.LastBodyPart; p++) mask.SetHumanoidBodyPartActive(p, on.Contains(p));
            _made.Add(mask);
            return mask;
        }

        /// <summary>全部の値と動きを、アバターに入った直後に戻す</summary>
        public void Reset()
        {
            if (_graph.IsValid()) _graph.Destroy();
            _parts.Clear();
            _values.Clear();
            _seated = false;
            _graph = PlayableGraph.Create("RigBoardPlay");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            _mixer = AnimationLayerMixerPlayable.Create(_graph, Order.Length + 1);
            AnimationPlayableOutput.Create(_graph, "RigBoardPlay", _animator).SetSourcePlayable(_mixer);
            var layers = _descriptor.baseAnimationLayers.Concat(_descriptor.specialAnimationLayers).ToList();
            for (int i = 0; i < Order.Length; i++)
            {
                var (type, fallback) = Order[i];
                var at = layers.FindIndex(l => l.type == type);
                var custom = at >= 0 && _descriptor.customizeAnimationLayers && !layers[at].isDefault || at >= 0 && type == Layer.Sitting && !layers[at].isDefault;
                var controller = custom ? layers[at].animatorController : AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(Samples + fallback + ".controller");
                if (controller == null) continue;
                var part = new Part { Type = type, Input = i + 1, Playable = AnimatorControllerPlayable.Create(_graph, Real(controller)) };
                for (int p = 0; p < part.Playable.GetParameterCount(); p++)
                {
                    var parameter = part.Playable.GetParameter(p);
                    part.Parameters[parameter.name] = parameter.type;
                }
                ReadBehaviours(part, controller);
                part.Entered = new int[part.Playable.GetLayerCount()];
                _mixer.ConnectInput(part.Input, part.Playable, 0, type == Layer.Sitting || type == Layer.Action ? 0f : 1f);
                if (type == Layer.Additive) _mixer.SetLayerAdditive((uint)part.Input, true);
                var mask = custom ? layers[at].mask : null;
                if (mask == null && type == Layer.FX) mask = MakeMask();
                if (mask == null && type == Layer.Gesture && !custom) mask = MakeMask(AvatarMaskBodyPart.LeftFingers, AvatarMaskBodyPart.RightFingers);
                if (mask != null) _mixer.SetLayerMaskFromAvatarMask((uint)part.Input, mask);
                _parts.Add(part);
            }
            foreach (var p in Declared) Write(p.name, p.defaultValue);
            foreach (var (name, value) in new[]
                     {
                         ("Upright", 1f), ("Grounded", 1f), ("TrackingType", 3f), ("AvatarVersion", 3f), ("IsAnimatorEnabled", 1f), ("ScaleFactor", 1f), ("ScaleFactorInverse", 1f),
                         ("IsLocal", 1f), ("EyeHeightAsMeters", _eye), ("EyeHeightAsPercent", (_eye - 0.2f) / 4.8f), ("VRMode", 0f), ("GestureLeft", 0f), ("GestureRight", 0f),
                     }) Write(name, value);
            _graph.Play();
            _graph.Evaluate(0f);
            Enter();
            // 最初の数回で、初期値に合わせた切り替えが終わる
            Tick(0.3f);
        }

        // SDK に入っている標準の動きは、止まった仮の姿勢だけ（ゲーム内で本物に差し替わる）。Gesture Manager が入っていれば、その動きを借りる
        private const string Borrowed = "Packages/vrchat.blackstartx.gesture-manager/Resources/Gm/Animations/Emote/";
        private static readonly Dictionary<string, string> Emotes = new Dictionary<string, string>
        {
            { "proxy_stand_wave", "[EMOTE 1] Wave" }, { "proxy_stand_clap", "[EMOTE 2] Clap" }, { "proxy_stand_point", "[EMOTE 3] Point" }, { "proxy_stand_cheer", "[EMOTE 4] Cheer" },
            { "proxy_dance", "[EMOTE 5] Dance" }, { "proxy_backflip", "[EMOTE 6] BackFlip" }, { "proxy_die", "[EMOTE 7] Die" }, { "proxy_stand_sadkick", "[EMOTE 8] Sad" },
            { "proxy_seated_laugh", "[EMOTE 1] Laugh" }, { "proxy_seated_point", "[EMOTE 2] Point" }, { "proxy_seated_raise_hand", "[EMOTE 3] Raise Hand" }, { "proxy_seated_drum", "[EMOTE 4] Drum" },
            { "proxy_seated_clap", "[EMOTE 5] Clap" }, { "proxy_seated_shake_fist", "[EMOTE 6] Angry Fist" }, { "proxy_seated_disbelief", "[EMOTE 7] Disbelief" }, { "proxy_seated_disapprove", "[EMOTE 8] Disapprove" },
        };
        public static bool HasEmotes => AssetDatabase.LoadAssetAtPath<AnimationClip>(Borrowed + "[EMOTE 5] Dance.anim") != null;

        // 手の形ごとの、伸ばす指（親指・人さし指・中指・薬指・小指）
        private static readonly (string Name, string Fingers)[] Hands =
        {
            ("proxy_hands_fist", "00000"), ("proxy_hands_open", "11111"), ("proxy_hands_point", "01000"), ("proxy_hands_peace", "01100"), ("proxy_hands_rock", "01001"), ("proxy_hands_gun", "11000"), ("proxy_hands_thumbs_up", "10000"),
        };

        private Dictionary<string, AnimationClip> MakeHands()
        {
            var fingers = new[] { "Thumb", "Index", "Middle", "Ring", "Little" };
            return Hands.ToDictionary(h => h.Name, h =>
            {
                var clip = new AnimationClip { name = h.Name, hideFlags = HideFlags.HideAndDontSave };
                foreach (var muscle in HumanTrait.MuscleName.Where(m => m.EndsWith("Stretched")))
                {
                    var finger = Array.FindIndex(fingers, muscle.Contains);
                    if (finger < 0 || RigBoardMotion.Attribute(muscle) == muscle) continue;
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), RigBoardMotion.Attribute(muscle)), AnimationCurve.Constant(0f, 1f, h.Fingers[finger] == '1' ? 0.7f : -0.9f));
                }
                _made.Add(clip);
                return clip;
            });
        }

        /// <summary>仮の姿勢を、動く物に差し替える</summary>
        private RuntimeAnimatorController Real(RuntimeAnimatorController controller)
        {
            _hands = _hands ?? MakeHands();
            var swaps = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            foreach (var clip in controller.animationClips.Where(c => c != null).Distinct())
            {
                if (!_hands.TryGetValue(clip.name, out var to) && Emotes.TryGetValue(clip.name, out var file))
                {
                    to = AssetDatabase.LoadAssetAtPath<AnimationClip>(Borrowed + file + ".anim");
                    if (to != null && to.isLooping != clip.isLooping)
                    {
                        // 踊りのように続く動きは、元の指定どおり繰り返す（借りたファイルは書き換えない）
                        to = Object.Instantiate(to);
                        to.hideFlags = HideFlags.HideAndDontSave;
                        var settings = AnimationUtility.GetAnimationClipSettings(to);
                        settings.loopTime = clip.isLooping;
                        AnimationUtility.SetAnimationClipSettings(to, settings);
                        _made.Add(to);
                    }
                }
                if (to != null) swaps.Add(new KeyValuePair<AnimationClip, AnimationClip>(clip, to));
            }
            if (swaps.Count == 0) return controller;
            var over = new AnimatorOverrideController(controller) { hideFlags = HideFlags.HideAndDontSave };
            over.ApplyOverrides(swaps);
            _made.Add(over);
            return over;
        }

        private static void ReadBehaviours(Part part, RuntimeAnimatorController runtime)
        {
            while (runtime is AnimatorOverrideController over) runtime = over.runtimeAnimatorController;
            if (!(runtime is AnimatorController controller)) return;
            foreach (var layer in controller.layers)
            {
                var map = new Dictionary<int, StateMachineBehaviour[]>();
                part.Behaviours.Add(map);
                if (layer.syncedLayerIndex >= 0 || layer.stateMachine == null) continue;
                // 状態のまとまりに付いた分は、その中のどの状態に入ったときにも行われる
                void Walk(AnimatorStateMachine machine, string path, StateMachineBehaviour[] outer)
                {
                    var around = outer.Concat(machine.behaviours).ToArray();
                    foreach (var s in machine.states)
                    {
                        if (s.state == null) continue;
                        var all = around.Concat(s.state.behaviours).Where(b => b != null).ToArray();
                        if (all.Length > 0) map[Animator.StringToHash(path + "." + s.state.name)] = all;
                    }
                    foreach (var m in machine.stateMachines)
                        if (m.stateMachine != null) Walk(m.stateMachine, path + "." + m.stateMachine.name, around);
                }
                var none = new StateMachineBehaviour[0];
                Walk(layer.stateMachine, layer.name, none);
                if (layer.stateMachine.name != layer.name) Walk(layer.stateMachine, layer.stateMachine.name, none);
            }
        }

        // ---------------------------------------------------------------------
        // 値
        // ---------------------------------------------------------------------

        public VRCExpressionParameters.Parameter Find(string name) => string.IsNullOrEmpty(name) ? null : Declared.Find(p => p.name == name);

        /// <summary>今の値。動きの中で変わる値もあるので、動きの側を先に見る</summary>
        public float Get(string name)
        {
            foreach (var part in _parts)
            {
                if (!part.Parameters.TryGetValue(name, out var type)) continue;
                switch (type)
                {
                    case AnimatorControllerParameterType.Float: return part.Playable.GetFloat(name);
                    case AnimatorControllerParameterType.Int: return part.Playable.GetInteger(name);
                    default: return part.Playable.GetBool(name) ? 1f : 0f;
                }
            }
            return _values.TryGetValue(name, out var v) ? v : 0f;
        }

        /// <summary>値を入れる。登録されたパラメータは、VRChat と同じ範囲に収める</summary>
        public void Set(string name, float value)
        {
            var p = Find(name);
            if (p != null) value = p.valueType == VRCExpressionParameters.ValueType.Bool ? (value != 0f ? 1f : 0f) : p.valueType == VRCExpressionParameters.ValueType.Int ? Mathf.Clamp(Mathf.Round(value), 0f, 255f) : Mathf.Clamp(value, -1f, 1f);
            Write(name, value);
        }

        private void Write(string name, float value)
        {
            _values[name] = value;
            foreach (var part in _parts)
            {
                if (!part.Parameters.TryGetValue(name, out var type) || part.Playable.IsParameterControlledByCurve(name)) continue;
                switch (type)
                {
                    case AnimatorControllerParameterType.Float: part.Playable.SetFloat(name, value); break;
                    case AnimatorControllerParameterType.Int: part.Playable.SetInteger(name, Mathf.RoundToInt(value)); break;
                    case AnimatorControllerParameterType.Bool: part.Playable.SetBool(name, value != 0f); break;
                    case AnimatorControllerParameterType.Trigger:
                        if (value != 0f) part.Playable.SetTrigger(name);
                        break;
                }
            }
        }

        /// <summary>手の形（0: 何もしない〜7）</summary>
        public void SetHand(bool left, int gesture)
        {
            Write(left ? "GestureLeft" : "GestureRight", gesture);
            Write(left ? "GestureLeftWeight" : "GestureRightWeight", gesture == 0 ? 0f : 1f);
        }

        /// <summary>体の状態。speed は前へ進む速さ（m/秒）、upright は立っている高さの割合</summary>
        public void SetBody(float speed, float upright, bool seated)
        {
            _seated = seated;
            Write("VelocityZ", speed);
            Write("VelocityMagnitude", speed);
            Write("Upright", upright);
            Write("Seated", seated ? 1f : 0f);
            Write("InStation", seated ? 1f : 0f);
            var sitting = _parts.Find(p => p.Type == Layer.Sitting);
            if (sitting != null) _mixer.SetInputWeight(sitting.Input, seated ? 1f : 0f);
        }

        // ---------------------------------------------------------------------
        // 進める
        // ---------------------------------------------------------------------

        public void Tick(float seconds)
        {
            // 短く刻むと、一瞬だけ通る状態も見落とさない
            for (var steps = Mathf.Clamp(Mathf.CeilToInt(seconds * 60f), 1, 60); steps > 0 && Alive; steps--)
            {
                const float dt = 1f / 60f;
                _graph.Evaluate(dt);
                Enter();
                foreach (var part in _parts)
                {
                    if (part.Fade != null)
                    {
                        _mixer.SetInputWeight(part.Input, part.Fade.Next(dt));
                        if (part.Fade.Done) part.Fade = null;
                    }
                    foreach (var pair in part.LayerFades.ToList())
                    {
                        part.Playable.SetLayerWeight(pair.Key, pair.Value.Next(dt));
                        if (pair.Value.Done) part.LayerFades.Remove(pair.Key);
                    }
                }
            }
            _clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            // 座る動きは腰が原点に来るので、いすの高さまで持ち上げる
            var hips = _seated && _animator.isHuman ? _animator.GetBoneTransform(HumanBodyBones.Hips) : null;
            if (hips != null) _clone.transform.position = Vector3.up * (_eye * 0.36f - hips.position.y);
        }

        /// <summary>新しく入った状態の「入ったときにすること」を行う。編集中は Unity が呼ばないので、自分で行う</summary>
        private void Enter()
        {
            foreach (var part in _parts)
                for (int i = 0; i < part.Entered.Length; i++)
                {
                    var hash = (part.Playable.IsInTransition(i) ? part.Playable.GetNextAnimatorStateInfo(i) : part.Playable.GetCurrentAnimatorStateInfo(i)).fullPathHash;
                    if (hash == part.Entered[i]) continue;
                    part.Entered[i] = hash;
                    if (i >= part.Behaviours.Count || !part.Behaviours[i].TryGetValue(hash, out var list)) continue;
                    foreach (var b in list)
                        if (b is VRC_AvatarParameterDriver driver) Drive(driver);
                        else if (b is VRC_PlayableLayerControl whole)
                        {
                            var to = _parts.Find(p => p.Type.ToString() == whole.layer.ToString());
                            if (to != null) to.Fade = new Fade { From = _mixer.GetInputWeight(to.Input), To = whole.goalWeight, Length = whole.blendDuration };
                        }
                        else if (b is VRC_AnimatorLayerControl one)
                        {
                            var to = _parts.Find(p => p.Type.ToString() == one.playable.ToString());
                            if (to != null && one.layer >= 0 && one.layer < to.Entered.Length)
                                to.LayerFades[one.layer] = new Fade { From = to.Playable.GetLayerWeight(one.layer), To = one.goalWeight, Length = one.blendDuration };
                        }
                }
        }

        private void Drive(VRC_AvatarParameterDriver driver)
        {
            foreach (var p in driver.parameters)
                switch (p.type)
                {
                    case VRC_AvatarParameterDriver.ChangeType.Set: Set(p.name, p.value); break;
                    case VRC_AvatarParameterDriver.ChangeType.Add: Set(p.name, Get(p.name) + p.value); break;
                    case VRC_AvatarParameterDriver.ChangeType.Copy:
                        var v = Get(p.source);
                        Set(p.name, p.convertRange && !Mathf.Approximately(p.sourceMin, p.sourceMax) ? Mathf.LerpUnclamped(p.destMin, p.destMax, (v - p.sourceMin) / (p.sourceMax - p.sourceMin)) : v);
                        break;
                    case VRC_AvatarParameterDriver.ChangeType.Random:
                        var type = Find(p.name)?.valueType;
                        if (type == VRCExpressionParameters.ValueType.Bool) Set(p.name, UnityEngine.Random.value < p.chance ? 1f : 0f);
                        else if (type == VRCExpressionParameters.ValueType.Int) Set(p.name, UnityEngine.Random.Range(Mathf.RoundToInt(p.valueMin), Mathf.RoundToInt(p.valueMax) + 1));
                        else Set(p.name, UnityEngine.Random.Range(p.valueMin, p.valueMax));
                        break;
                }
        }

        // ---------------------------------------------------------------------
        // 描く
        // ---------------------------------------------------------------------

        /// <summary>今の形を描く（Repaint のときだけ呼ぶ）</summary>
        public void Draw(Rect rect, Color background)
        {
            _view.camera.backgroundColor = background;
            var rotation = Quaternion.Euler(Turn.y, 180f + Turn.x, 0f);
            // 引くと全身、寄ると顔が真ん中に来るようにする
            var height = Mathf.Lerp(_eye * 0.6f, _eye * 0.97f, Mathf.InverseLerp(1f, 3f, Zoom));
            _view.camera.orthographicSize = _eye * 0.68f / Zoom;
            _view.camera.transform.SetPositionAndRotation(new Vector3(0f, height, 0f) - rotation * Vector3.forward * 15f, rotation);
            _view.lights[0].transform.rotation = Quaternion.Euler(20f, 170f + Turn.x, 0f);
            _view.BeginPreview(rect, GUIStyle.none);
            _view.Render(false, false);
            GUI.DrawTexture(rect, _view.EndPreview(), ScaleMode.StretchToFill, false);
        }

        /// <summary>分身の中の物（動作確認用）</summary>
        public Transform At(string path) => _clone.transform.Find(path);
    }
}
