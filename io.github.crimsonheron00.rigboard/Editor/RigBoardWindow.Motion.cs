using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
#if RIGBOARD_APL
using com.hhotatea.avatar_pose_library.component;
using com.hhotatea.avatar_pose_library.model;
#endif

namespace RigBoard
{
    // モーション（IK でポーズを付けてキーを打ち、.anim に書き出す）のノード
    public sealed partial class RigBoardWindow
    {
        private static readonly Color MotionColor = new Color(0.72f, 0.61f, 1f);
        private const string MotionFolder = RigBoardMaterials.Root + "/Motions";
        private const string StandPose = "Packages/com.vrchat.avatars/Samples/AV3 Demo Assets/Animation/ProxyAnim/proxy_stand_still.anim";

        private static readonly HumanBodyBones[] TurnBones =
        {
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder,
        };

        [SerializeField] private RigBoardMotion _motion;
        [SerializeField] private float _time;
        [SerializeField] private bool _pinFeet = true;
        [SerializeField] private bool _pinHands;
        [SerializeField] private AnimationClip _importClip;
        [SerializeField] private float _importTime;
        private RigBoardPoser _poser;
        /// <summary>シーンでつかんでいる所: limb:0〜3 / hint:0〜3 / hips / turn:骨</summary>
        private string _grab;
        private bool _poseDirty;
        private bool _playing;
        private double _lastTick;
        private AnimationCurve[] _playCurves;

        private bool Posing => _poser != null && _poser.Alive;

        private void EnableMotion()
        {
            EditorApplication.update += TickMotion;
            SceneView.duringSceneGui += PoseInScene;
            AssemblyReloadEvents.beforeAssemblyReload += StopPosing;
            EditorApplication.playModeStateChanged += OnPlayMode;
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosing += OnSceneClosing;
            Undo.undoRedoPerformed += ShowTime;
        }

        private void DisableMotion()
        {
            EditorApplication.update -= TickMotion;
            SceneView.duringSceneGui -= PoseInScene;
            AssemblyReloadEvents.beforeAssemblyReload -= StopPosing;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosing -= OnSceneClosing;
            Undo.undoRedoPerformed -= ShowTime;
            StopPosing();
        }

        private void OnPlayMode(PlayModeStateChange change) => StopPosing();
        private void OnSceneClosing(UnityEngine.SceneManagement.Scene scene, bool removing) => StopPosing();

        private void BuildMotionNode()
        {
            if (_body.Human(HumanBodyBones.Hips) == null) return;
            var node = new Node { Id = "motion", Category = "モーション", Title = _motion != null ? _motion.name : "IK でポーズを付ける", Color = MotionColor, Column = 5, Outputs = new[] { "動き" } };
            var purple = new Color(0.40f, 0.30f, 0.62f);
            node.Blocks.Add(new Block
            {
                Id = "motion:edit", Title = "IK・ポーズ", Color = purple, Parts = BodyPart.All,
                Detail = _motion == null ? "まだ作っていません" : $"キー {_motion.Keys.Count} 個・{_motion.Length:0.##} 秒・{(_motion.Loop ? "くり返す" : "1 回")}",
            });
            _nodes.Add(node);
            _wires.Add(new Wire { From = node.Id, To = "avatar", In = 4, Color = MotionColor });
        }

        // ---------------------------------------------------------------------
        // 始める・終える・時刻
        // ---------------------------------------------------------------------

        private void NewMotion()
        {
            Directory.CreateDirectory(MotionFolder);
            AssetDatabase.Refresh();
            var motion = CreateInstance<RigBoardMotion>();
            AssetDatabase.CreateAsset(motion, AssetDatabase.GenerateUniqueAssetPath(MotionFolder + "/モーション.asset"));
            _motion = motion;
            _time = 0f;
            StartPosing();
        }

        private void StartPosing()
        {
            StopPosing();
            if (_avatar == null || _motion == null) return;
            _poser = new RigBoardPoser(_avatar);
            if (_motion.Keys.Count == 0)
            {
                var stand = AssetDatabase.LoadAssetAtPath<AnimationClip>(StandPose);
                if (stand != null) _poser.Sample(stand, 0f);
                _motion.SetKey(_poser.Capture(), 0f);
                EditorUtility.SetDirty(_motion);
            }
            ShowTime();
            Tools.hidden = true;
            var view = SceneView.lastActiveSceneView;
            if (view != null) view.Frame(new Bounds(new Vector3(0f, 0.8f, 0f), Vector3.one * 1.6f), false);
        }

        private void StopPosing()
        {
            _playing = false;
            if (_poser == null) return;
            _poser.Dispose();
            _poser = null;
            _grab = null;
            Tools.hidden = false;
            if (_motion != null) AssetDatabase.SaveAssetIfDirty(_motion);
            SceneView.RepaintAll();
            Repaint();
        }

        /// <summary>今の時刻のポーズを、分身に出す</summary>
        private void ShowTime()
        {
            if (!Posing || _motion == null) return;
            var curves = _motion.BuildCurves();
            if (curves != null) _poser.Apply(RigBoardMotion.Evaluate(curves, _time));
            RigBoardPoser.Redraw();
            Repaint();
        }

        private void TickMotion()
        {
            if (!_playing || !Posing || _playCurves == null) return;
            var now = EditorApplication.timeSinceStartup;
            _time += (float)(now - _lastTick);
            _lastTick = now;
            if (_time >= _motion.Length)
            {
                if (_motion.Loop) _time %= _motion.Length;
                else
                {
                    _time = _motion.Length;
                    _playing = false;
                }
            }
            _poser.Apply(RigBoardMotion.Evaluate(_playCurves, _time));
            RigBoardPoser.Redraw();
            Repaint();
        }

        /// <summary>今の分身の形を、今の時刻のキーにする</summary>
        private void WriteKey(string label)
        {
            _poseDirty = false;
            Undo.RecordObject(_motion, "リグボード: " + label);
            _time = RigBoardMotion.Snap(_time);
            _motion.SetKey(_poser.Capture(), _time);
            EditorUtility.SetDirty(_motion);
            ShowTime(); // 筋肉の値に直したあとの、書き出したときと同じ形を見せる
            MarkDirty();
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private void DrawMotionPanel()
        {
            EditorGUILayout.LabelField("モーション", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var picked = (RigBoardMotion)EditorGUILayout.ObjectField("編集するモーション", _motion, typeof(RigBoardMotion), false);
            if (EditorGUI.EndChangeCheck())
                _deferred += () =>
                {
                    StopPosing();
                    _motion = picked;
                    _time = 0f;
                };
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("新しく作る")) _deferred += NewMotion;
                using (new EditorGUI.DisabledScope(_motion == null))
                    if (GUILayout.Button(Posing ? "ポーズ付けを終える" : "ポーズを付ける")) _deferred += Posing ? StopPosing : (System.Action)StartPosing;
            }
            if (_motion == null)
            {
                EditorGUILayout.LabelField("「新しく作る」を押すと、シーンビューにポーズ用の分身が出ます。手足の球を動かすと、ひじやひざが付いてきます。", _panelText);
                return;
            }
            EditorGUI.BeginChangeCheck();
            var title = EditorGUILayout.DelayedTextField("名前", _motion.name);
            if (EditorGUI.EndChangeCheck() && title.Trim().Length > 0)
                _deferred += () =>
                {
                    var error = AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(_motion), title.Trim());
                    if (error.Length > 0) ShowNotification(new GUIContent("その名前は使えません"));
                    else if (_motion.Clip != null) AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(_motion.Clip), title.Trim());
                };
            EditorGUI.BeginChangeCheck();
            var length = EditorGUILayout.Slider("長さ（秒）", _motion.Length, 0.1f, Mathf.Max(20f, _motion.Length));
            var loop = EditorGUILayout.Toggle("くり返す", _motion.Loop);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_motion, "リグボード: モーションの設定");
                _motion.Length = RigBoardMotion.Snap(length);
                _motion.Loop = loop;
                EditorUtility.SetDirty(_motion);
                _time = Mathf.Min(_time, _motion.Length);
                if (_playing) _playCurves = _motion.BuildCurves();
            }
            if (Posing) DrawPosing();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("仕上げ", EditorStyles.boldLabel);
            if (GUILayout.Button("アニメーション（.anim）に書き出す"))
                _deferred += () =>
                {
                    var clip = _motion.Export();
                    if (clip != null) EditorGUIUtility.PingObject(clip);
                };
#if RIGBOARD_APL
            if (GUILayout.Button("書き出して、アバターのメニューに登録", GUILayout.Height(26f))) _deferred += Register;
            EditorGUILayout.LabelField("Avatar Pose Library を使って、アップロード時に VRChat のメニューへ入ります。", _panelText);
#endif
        }

        private void DrawPosing()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("時間とキー", EditorStyles.boldLabel);
            var bar = GUILayoutUtility.GetRect(10f, 22f, GUILayout.ExpandWidth(true));
            DrawTimeline(bar);
            EditorGUI.BeginChangeCheck();
            var time = EditorGUILayout.Slider("時刻（秒）", _time, 0f, _motion.Length);
            if (EditorGUI.EndChangeCheck()) Seek(time);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("◀ 前のキー")) Seek(_motion.Keys.Where(k => k.Time < _time - 0.01f).Select(k => k.Time).DefaultIfEmpty(0f).Last());
                if (GUILayout.Button(_playing ? "■ 止める" : "▶ 再生"))
                {
                    _playing = !_playing;
                    _lastTick = EditorApplication.timeSinceStartup;
                    _playCurves = _motion.BuildCurves();
                    if (_time >= _motion.Length) _time = 0f;
                    if (!_playing) Seek(_time);
                }
                if (GUILayout.Button("次のキー ▶")) Seek(_motion.Keys.Where(k => k.Time > _time + 0.01f).Select(k => k.Time).DefaultIfEmpty(_motion.Length).First());
            }
            using (new EditorGUI.DisabledScope(_playing))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("ここにキーを打つ")) WriteKey("キーを打つ");
                    using (new EditorGUI.DisabledScope(_motion.Keys.Count < 2 || _motion.KeyAt(_time) == null))
                        if (GUILayout.Button("このキーを消す"))
                        {
                            Undo.RecordObject(_motion, "リグボード: キーを消す");
                            _motion.Keys.Remove(_motion.KeyAt(_time));
                            EditorUtility.SetDirty(_motion);
                            ShowTime();
                        }
                }
                EditorGUILayout.LabelField("時刻を選んでポーズを変えると、そこに自動でキーが打たれます。", _panelText);
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("IK", EditorStyles.boldLabel);
                _pinFeet = EditorGUILayout.Toggle("足をその場に固定", _pinFeet);
                _pinHands = EditorGUILayout.Toggle("手をその場に固定", _pinHands);
                EditorGUILayout.LabelField("シーンビューの球を押してから、矢印・輪で動かします。\n水色 = 手足　黄 = ひじ・ひざの向き　橙 = 腰　白 = 背骨・首・頭・肩", _panelText);
                foreach (var left in new[] { true, false })
                {
                    var pose = _poser.Capture();
                    EditorGUI.BeginChangeCheck();
                    var grip = EditorGUILayout.Slider(left ? "左手の握り" : "右手の握り", RigBoardPoser.GripOf(pose, left), 0f, 1f);
                    if (!EditorGUI.EndChangeCheck()) continue;
                    RigBoardPoser.Grip(ref pose, left, grip);
                    _poser.Apply(pose);
                    WriteKey("指");
                }
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("ほかのモーションからポーズを取り込む", EditorStyles.boldLabel);
                _importClip = (AnimationClip)EditorGUILayout.ObjectField("クリップ", _importClip, typeof(AnimationClip), false);
                if (_importClip == null) return;
                if (!_importClip.isHumanMotion)
                {
                    EditorGUILayout.HelpBox("ヒト型（Humanoid）のクリップだけ取り込めます。", MessageType.Warning);
                    return;
                }
                _importTime = EditorGUILayout.Slider("取り込む時刻", _importTime, 0f, _importClip.length);
                if (GUILayout.Button("今の時刻に取り込む"))
                {
                    _poser.Sample(_importClip, _importTime);
                    WriteKey("ポーズの取り込み");
                }
            }
        }

        private void Seek(float time)
        {
            _playing = false;
            _time = RigBoardMotion.Snap(Mathf.Clamp(time, 0f, _motion.Length));
            ShowTime();
        }

        private void DrawTimeline(Rect r)
        {
            var e = Event.current;
            if ((e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && r.Contains(e.mousePosition))
            {
                var time = Mathf.InverseLerp(r.x + 6f, r.xMax - 6f, e.mousePosition.x) * _motion.Length;
                // キーの近くを押したら、そのキーに合わせる
                var near = _motion.Keys.OrderBy(k => Mathf.Abs(k.Time - time)).FirstOrDefault();
                if (near != null && Mathf.Abs(near.Time - time) / _motion.Length * r.width < 6f) time = near.Time;
                Seek(time);
                e.Use();
            }
            if (e.type != EventType.Repaint) return;
            float X(float time) => Mathf.Lerp(r.x + 6f, r.xMax - 6f, time / _motion.Length);
            Fill(r, new Color(0.08f, 0.09f, 0.12f), 4f);
            foreach (var k in _motion.Keys.Where(k => k.Time <= _motion.Length + 0.001f)) Fill(new Rect(X(k.Time) - 4f, r.center.y - 4f, 8f, 8f), MotionColor, 4f);
            Fill(new Rect(X(_time) - 1f, r.y, 2f, r.height), new Color(1f, 0.35f, 0.3f));
        }

#if RIGBOARD_APL
        private void Register()
        {
            var clip = _motion.Export();
            if (clip == null) return;
            const string holderName = "リグボードのモーション";
            var library = _avatar.GetComponentsInChildren<AvatarPoseLibrary>(true).FirstOrDefault(l => l.gameObject.name == holderName);
            if (library == null)
            {
                var holder = new GameObject(holderName);
                Undo.RegisterCreatedObjectUndo(holder, "リグボード: メニューに登録");
                holder.transform.SetParent(_avatar.transform, false);
                library = Undo.AddComponent<AvatarPoseLibrary>(holder);
                library.data = new AvatarPoseData { name = holderName };
                library.data.categories.Add(new PoseCategory { name = "モーション" });
                library.isInitialized = true;
            }
            Undo.RecordObject(library, "リグボード: メニューに登録");
            if (library.data.categories.Count == 0) library.data.categories.Add(new PoseCategory { name = "モーション" });
            var entry = library.data.categories.SelectMany(c => c.poses).FirstOrDefault(p => p.animationClip == clip);
            if (entry == null)
            {
                entry = new PoseEntry { animationClip = clip, autoThumbnail = true };
                library.data.categories[0].poses.Add(entry);
            }
            entry.name = _motion.name;
            entry.tracking.loop = _motion.Loop;
            RigBoardBody.Changed(library);
            Selection.activeGameObject = library.gameObject;
            ShowNotification(new GUIContent("メニューに登録しました（シーンを保存してください）"));
        }
#endif

        // ---------------------------------------------------------------------
        // シーンビューの操作
        // ---------------------------------------------------------------------

        private void PoseInScene(SceneView view)
        {
            if (!Posing || _playing || _motion == null) return;
            var hips = _poser.Animator.GetBoneTransform(HumanBodyBones.Hips);
            for (int i = 0; i < _poser.Limbs.Count; i++)
            {
                var limb = _poser.Limbs[i];
                Handles.color = new Color(1f, 0.85f, 0.2f, 0.7f);
                Handles.DrawDottedLine(limb.Lower.position, limb.Hint, 3f);
                Dot("limb:" + i, limb.End.position, 0.13f, new Color(0.35f, 0.8f, 1f, 0.9f));
                Dot("hint:" + i, limb.Hint, 0.08f, new Color(1f, 0.85f, 0.2f, 0.9f));
            }
            Dot("hips", hips.position, 0.15f, new Color(1f, 0.6f, 0.25f, 0.9f));
            foreach (var bone in TurnBones)
            {
                var t = _poser.Animator.GetBoneTransform(bone);
                if (t != null) Dot("turn:" + bone, t.position, 0.08f, new Color(1f, 1f, 1f, 0.85f));
            }

            EditorGUI.BeginChangeCheck();
            if (_grab != null && _grab.StartsWith("limb:"))
            {
                var limb = _poser.Limbs[_grab[5] - '0'];
                Vector3 position = limb.Target;
                Quaternion rotation = limb.Rotation;
                Handles.TransformHandle(ref position, ref rotation);
                if (EditorGUI.EndChangeCheck()) MoveLimb(limb, position, rotation);
            }
            else if (_grab != null && _grab.StartsWith("hint:"))
            {
                var limb = _poser.Limbs[_grab[5] - '0'];
                var hint = Handles.PositionHandle(limb.Hint, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    limb.Hint = hint;
                    limb.Solve();
                    _poseDirty = true;
                    RigBoardPoser.Redraw();
                }
            }
            else if (_grab == "hips")
            {
                Vector3 position = hips.position;
                Quaternion rotation = hips.rotation;
                Handles.TransformHandle(ref position, ref rotation);
                if (EditorGUI.EndChangeCheck()) MoveBody(hips, position, rotation);
            }
            else if (_grab != null && System.Enum.TryParse<HumanBodyBones>(_grab.Substring(5), out var turn))
            {
                var t = _poser.Animator.GetBoneTransform(turn);
                var rotation = Handles.RotationHandle(t.rotation, t.position);
                if (EditorGUI.EndChangeCheck()) MoveBody(t, t.position, rotation);
            }
            else EditorGUI.EndChangeCheck();

            // 離したときに、まとめて 1 つのキーにする（Ctrl+Z 1 回で 1 つ戻る）
            if (_poseDirty && GUIUtility.hotControl == 0) WriteKey("ポーズ");
        }

        private void Dot(string id, Vector3 position, float size, Color color)
        {
            Handles.color = _grab == id ? Color.white : color;
            size *= Mathf.Min(1f, HandleUtility.GetHandleSize(position));
            if (_grab == id) size *= 0.5f;
            if (Handles.Button(position, Quaternion.identity, size * 0.6f, size * 0.8f, Handles.SphereHandleCap)) _grab = id;
            Handles.color = Color.white;
        }

        private void MoveLimb(RigBoardPoser.Limb limb, Vector3 position, Quaternion rotation)
        {
            limb.Hint += position - limb.Target; // ひじ・ひざの向きを保つ
            limb.Target = position;
            limb.Rotation = rotation;
            limb.Solve();
            _poseDirty = true;
            RigBoardPoser.Redraw();
        }

        private void MoveBody(Transform bone, Vector3 position, Quaternion rotation)
        {
            bone.SetPositionAndRotation(position, rotation);
            _poser.AfterBodyMove(_pinHands, _pinFeet);
            _poseDirty = true;
            RigBoardPoser.Redraw();
        }
    }
}
