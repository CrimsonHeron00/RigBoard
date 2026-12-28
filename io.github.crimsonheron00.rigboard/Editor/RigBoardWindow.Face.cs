using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // 表情のノード。顔の形を作り、手の形やメニューに割り当てる
    public sealed partial class RigBoardWindow
    {
        private static readonly Color FaceColor = new Color(1f, 0.62f, 0.76f);
        private const float FaceViewHeight = 250f;
        private const int ThumbSize = 208;

        private RigBoardFaceRig _faceRig;
        private List<RigBoardFace> _faces = new List<RigBoardFace>();
        private bool _facesApplied;
        /// <summary>表情の反映先の FaceEmo の設定。FaceEmo を使っていないアバターでは null</summary>
        private GameObject _faceLauncher;
        private RigBoardFacePreview _facePreview;
        private readonly Dictionary<string, Texture2D> _thumbs = new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, Dictionary<string, float>> _thumbQueue = new Dictionary<string, Dictionary<string, float>>();
        [SerializeField] private string _faceSearch = "";
        [SerializeField] private bool _faceChangedOnly;

        private bool ShowsFaces => _panelOpen && _selectedNode == "faces" && !EditorApplication.isPlayingOrWillChangePlaymode;
        private RigBoardFace EditedFace => _selectedNode == "faces" ? _faces.Find(f => f != null && FaceId(f) == _selectedBlock) : null;

        private static string FaceId(RigBoardFace face) => "face:" + face.GetInstanceID();

        private void EnableFace()
        {
            EditorApplication.update += TickFace;
            EditorApplication.projectChanged += ForgetFaceRig;
        }

        private void DisableFace()
        {
            EditorApplication.update -= TickFace;
            EditorApplication.projectChanged -= ForgetFaceRig;
            CloseFacePreview();
            ClearThumbs();
        }

        private void ForgetFaceRig()
        {
            _faceRig = null;
            RigBoardWear.ForgetCache();
            MarkDirty();
        }

        private void CloseFacePreview()
        {
            if (_facePreview == null) return;
            _facePreview.Dispose();
            _facePreview = null;
            foreach (var f in _faces)
                if (f != null) AssetDatabase.SaveAssetIfDirty(f);
        }

        private void ClearThumbs()
        {
            foreach (var t in _thumbs.Values)
                if (t != null) DestroyImmediate(t);
            _thumbs.Clear();
            _thumbQueue.Clear();
        }

        private void BuildFaceNode()
        {
            if (_faceRig == null || _faceRig.Avatar != _avatar || _faceRig.Face != null && _faceRig.Face != _avatar.VisemeSkinnedMesh)
            {
                if (_faceRig != null && _faceRig.Avatar != _avatar) ClearThumbs();
                CloseFacePreview();
                _faceRig = RigBoardFaceRig.Read(_avatar);
            }
            _faces = _faceRig.Face != null ? RigBoardFaceRig.All(_avatar) : new List<RigBoardFace>();
            if (_faceRig.Shapes.Count == 0) return;
            ReadConditions();
            _faceLauncher = RigBoardFaceEmo.CanEdit ? RigBoardGimmick.LauncherOf(_avatar) : null;
            _facesApplied = _faceLauncher != null ? _faceRig.UpToDateInFaceEmo(_faces, _faceLauncher) : _faceRig.UpToDate(_faces);
            var node = new Node { Id = "faces", Category = "表情", Title = "表情を作る", Color = FaceColor, Column = 3, Outputs = new[] { "表情" } };
            // いつも 1 行出す（線をつないだとたんに行が増えて、表情の場所がずれないように）
            node.Lines.Add(_faces.Count == 0 ? "まだ表情がありません" : _facesApplied ? _faceLauncher != null ? "FaceEmo に反映済み" : "アバターに反映済み" : _faceLauncher != null ? "まだ FaceEmo に反映していません" : "まだアバターに反映していません");
            node.Blocks.Add(new Block { Id = "faces:list", Title = "一覧・新しく作る", Tail = $"元 {_faceRig.Clips.Count} 個", Color = new Color(0.50f, 0.24f, 0.36f), Parts = BodyPart.Head });
            foreach (var f in _faces) node.Blocks.Add(new Block { Id = FaceId(f), Title = f.name, Detail = TriggerText(f), Color = new Color(0.66f, 0.30f, 0.46f), Parts = BodyPart.Head });
            _nodes.Add(node);
            _wires.Add(new Wire { From = node.Id, To = "avatar", In = 5, Color = FaceColor });
            BuildTriggerNodes();
        }

        private string TriggerText(RigBoardFace f)
        {
            string Hand(string side, int mask) => mask == 0 ? null : side + " " + string.Join("・", Enumerable.Range(1, 7).Where(g => (mask & 1 << g) != 0).Select(g => RigBoardFaceRig.Gestures[g]));
            var parts = new[] { Hand("左手", f.Left), Hand("右手", f.Right), f.InMenu ? "メニュー" : null, _conditions.Any(c => c.Ready && c.Face == f) ? "条件" : null }.Where(p => p != null).ToList();
            return parts.Count == 0 ? "まだ割り当てていません" : string.Join("　", parts);
        }

        // ---------------------------------------------------------------------
        // 見本
        // ---------------------------------------------------------------------

        private void TickFace()
        {
            if (!ShowsFaces || _faceRig == null || _faceRig.Face == null)
            {
                CloseFacePreview();
                return;
            }
            if (_facePreview != null && !_facePreview.Alive) CloseFacePreview();
            if (_facePreview == null)
            {
                _facePreview = new RigBoardFacePreview(_faceRig);
                Repaint();
            }
            // 1 回に 1 枚ずつ作り、画面が止まらないようにする
            if (_thumbQueue.Count == 0) return;
            var next = _thumbQueue.First();
            _thumbQueue.Remove(next.Key);
            _thumbs[next.Key] = _facePreview.Thumbnail(next.Value, ThumbSize);
            Repaint();
        }

        private Texture2D Thumb(string id, Dictionary<string, float> values)
        {
            var key = id + "|" + string.Join(";", values.OrderBy(v => v.Key).Select(v => v.Key + v.Value.ToString("0.#")));
            if (_thumbs.TryGetValue(key, out var texture) && texture != null) return texture;
            _thumbQueue[key] = values;
            return null;
        }

        /// <summary>右の欄の上に、見本を固定して出す（スライダーを下へ送っても見えるように）。戻り値は使った高さ</summary>
        private float DrawFaceView(Rect panel)
        {
            var face = EditedFace;
            if (face == null || _showPresets || !ShowsFaces) return 0f;
            var r = new Rect(panel.x + 12f, panel.y + 12f, panel.width - 24f, FaceViewHeight);
            var e = Event.current;
            var id = GUIUtility.GetControlID("RigBoardFaceView".GetHashCode(), FocusType.Passive, r);
            if (e.type == EventType.Repaint)
            {
                Fill(r, Ground, 6f);
                if (_facePreview != null && _facePreview.Alive) _facePreview.Draw(r, face.ToTable());
            }
            if (_facePreview == null) return FaceViewHeight + 8f;
            if (e.type == EventType.MouseDown && r.Contains(e.mousePosition))
            {
                GUIUtility.hotControl = id;
                if (e.clickCount == 2)
                {
                    _facePreview.Turn = Vector2.zero;
                    _facePreview.Zoom = RigBoardFacePreview.NormalZoom;
                }
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && GUIUtility.hotControl == id)
            {
                _facePreview.Turn += new Vector2(e.delta.x, e.delta.y) * 0.6f;
                _facePreview.Turn.y = Mathf.Clamp(_facePreview.Turn.y, -80f, 80f);
                e.Use();
                Repaint();
            }
            else if (e.rawType == EventType.MouseUp && GUIUtility.hotControl == id) GUIUtility.hotControl = 0;
            else if (e.type == EventType.ScrollWheel && r.Contains(e.mousePosition))
            {
                _facePreview.Zoom = Mathf.Clamp(_facePreview.Zoom * Mathf.Pow(0.96f, e.delta.y), 0.2f, 4f);
                e.Use();
                Repaint();
            }
            return FaceViewHeight + 8f;
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private void DrawFacePanel()
        {
            var face = EditedFace;
            if (face != null) DrawFaceEditor(face);
            else DrawFaceList();
        }

        private void DrawApplyFaces()
        {
            var place = _faceLauncher != null ? "FaceEmo" : "アバター";
            if (GUILayout.Button(_facesApplied ? place + "に反映済み（もう一度反映）" : place + "に反映する", GUILayout.Height(26f)))
                _deferred += () =>
                {
                    if (_faces.Count > 0 && _faces.All(f => f.Left == 0 && f.Right == 0 && !f.InMenu) && !_conditions.Any(c => c.Ready) && !FacesInstalled)
                    {
                        ShowNotification(new GUIContent("先に、表情を手の形・メニュー・条件のどれかにつないでください"));
                        return;
                    }
                    if (_faceLauncher != null)
                    {
                        FacesToFaceEmo(_faces);
                        return;
                    }
                    var count = _faceRig.Install(_faces);
                    ShowNotification(new GUIContent(count > 0 ? $"表情 {count} 個を反映しました（シーンを保存してください）" : "表情をアバターから外しました"));
                };
        }

        private bool FacesInstalled => RigBoardFaceRig.HolderOf(_avatar) != null || _faceLauncher != null && RigBoardFaceEmo.HasOurs(_faceLauncher);

        private void FacesToFaceEmo(List<RigBoardFace> faces)
        {
            var (error, count) = _faceRig.InstallToFaceEmo(faces, _faceLauncher);
            AskRebuildPlay();
            ShowNotification(new GUIContent(error ?? (count > 0 ? $"表情 {count} 個を FaceEmo に反映し、アバターに適用しました（シーンを保存してください）" : "表情を FaceEmo から外しました")));
        }

        private void DrawFaceList()
        {
            EditorGUILayout.LabelField("表情", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(_faceLauncher != null
                ? $"作った表情は、FaceEmo のメニューに「{RigBoardFaceRig.HolderName}」として入ります。FaceEmo で作ったパターンは残ります。割り当てていない手の形では、今までの表情が出ます。"
                : "作った表情は、今の表情の上に重なります。割り当てていない手の形では、今までの表情がそのまま出ます。", _panelText);
            if (GUILayout.Button("今の顔から新しく作る", GUILayout.Height(26f))) NewFace("表情", new Dictionary<string, float>());
            if (_faces.Count > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("作った表情（押すと編集）", EditorStyles.boldLabel);
                DrawThumbs(_faces.Select(f => (f.name, Thumb("f" + f.GetInstanceID(), f.ToTable()), (System.Action)(() => Select("faces", FaceId(f))))).ToList());
                DrawApplyFaces();
                if (FacesInstalled && GUILayout.Button(_faceLauncher != null ? "FaceEmo から外す" : "アバターから外す"))
                    _deferred += () =>
                    {
                        if (_faceLauncher != null) FacesToFaceEmo(new List<RigBoardFace>());
                        else _faceRig.Remove();
                    };
            }
            if (_faceRig.Clips.Count == 0) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("元からある表情（押すと、それを元に新しく作る）", EditorStyles.boldLabel);
            DrawThumbs(_faceRig.Clips.Select(c =>
            {
                var values = _faceRig.ValuesOf(c);
                return (c.name, Thumb("c" + c.GetInstanceID(), values), (System.Action)(() => NewFace(c.name, values)));
            }).ToList());
        }

        private void NewFace(string title, Dictionary<string, float> values)
        {
            _deferred += () =>
            {
                var face = _faceRig.Create(title, values);
                Rebuild();
                var node = _nodes.Find(n => n.Id == "faces");
                if (node != null) PushDown(node);
                Select("faces", FaceId(face));
            };
        }

        private void DrawThumbs(List<(string Name, Texture2D Image, System.Action Click)> items)
        {
            const int columns = 3;
            var width = (PanelWidth - 24f - 18f) / columns;
            for (int i = 0; i < items.Count; i += columns)
            {
                var row = GUILayoutUtility.GetRect(width * columns, width + 18f, GUILayout.ExpandWidth(false));
                for (int c = 0; c < columns && i + c < items.Count; c++)
                {
                    var (title, image, click) = items[i + c];
                    var r = new Rect(row.x + c * width, row.y, width - 6f, width + 14f);
                    if (GUI.Button(r, new GUIContent("", title), GUIStyle.none)) click();
                    if (Event.current.type != EventType.Repaint) continue;
                    Fill(r, Card, 5f);
                    if (image != null) GUI.DrawTexture(new Rect(r.x + 3f, r.y + 3f, r.width - 6f, r.width - 6f), image, ScaleMode.ScaleAndCrop, true);
                    _pill.normal.textColor = TextColor;
                    GUI.Label(new Rect(r.x + 3f, r.yMax - 17f, r.width - 6f, 16f), title.Replace("k02_face_", ""), _pill);
                }
            }
        }

        private void DrawFaceEditor(RigBoardFace face)
        {
            EditorGUILayout.LabelField("見本: ドラッグで向き、ホイールで近さ、2 回押すと正面。シーンの顔は変わりません。", _panelText);
            EditorGUI.BeginChangeCheck();
            var title = EditorGUILayout.DelayedTextField("名前", face.name);
            if (EditorGUI.EndChangeCheck() && title.Trim().Length > 0)
                _deferred += () =>
                {
                    var file = RigBoardMaterials.FileName(title);
                    if (AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(face), file).Length > 0) ShowNotification(new GUIContent("その名前は使えません"));
                    else if (face.Clip != null) AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(face.Clip), file);
                };

            EditorGUILayout.LabelField("いつ出すか", EditorStyles.boldLabel);
            DrawHand(face, true);
            DrawHand(face, false);
            var bits = RigBoardFaceRig.MenuBits(_faces.Count(f => f.InMenu));
            FaceToggle(face, "メニューにも入れる", face.InMenu, on => face.InMenu = on, _faceLauncher != null ? "FaceEmo のパターンとして入ります。同期の容量は増えません" : bits > 0 ? $"メニューの表情全部で、同期の容量を {bits} ビット使います" : "同期の容量を 2 ビット以上使います");
            FaceToggle(face, "まばたきを止める", face.HoldBlink, on => face.HoldBlink = on, "目を閉じる・細める表情で、まぶたが二重に動くのを防ぎます");
            FaceToggle(face, "口パクを止める", face.HoldMouth, on => face.HoldMouth = on, "口を動かす表情で、話している間に口の形が崩れるのを防ぎます");
            DrawApplyFaces();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("顔の形", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                _faceSearch = EditorGUILayout.TextField(_faceSearch, EditorStyles.toolbarSearchField);
                _faceChangedOnly = GUILayout.Toggle(_faceChangedOnly, "変えたものだけ", GUILayout.Width(110f));
            }
            DrawColorSlider(face, "material._Color2nd.a", "ほほの赤み");
            DrawColorSlider(face, "material._Color3rd.a", "青ざめ");
            var open = RigBoardState.instance.OpenGroups;
            var search = _faceSearch.Trim();
            foreach (var section in _faceRig.Shapes.GroupBy(s => s.Section))
            {
                var list = section.Where(s => search.Length == 0 || s.Name.IndexOf(search, System.StringComparison.OrdinalIgnoreCase) >= 0 || s.Label.Contains(search))
                    .Where(s => !_faceChangedOnly || Changed(face, s.Property)).ToList();
                if (list.Count == 0) continue;
                var changed = section.Count(s => Changed(face, s.Property));
                var key = "facesection:" + section.Key;
                var flat = search.Length > 0 || _faceChangedOnly;
                var isOpen = EditorGUILayout.Foldout(flat || open.Contains(key), section.Key + (changed > 0 ? $"（変更 {changed}）" : ""), true);
                if (!flat && isOpen != open.Contains(key))
                {
                    if (isOpen) open.Add(key);
                    else open.Remove(key);
                }
                if (!isOpen) continue;
                foreach (var s in list) DrawFaceValue(face, s.Property, new GUIContent(s.Label, s.Name), 100f);
            }

            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var clip = (AnimationClip)EditorGUILayout.ObjectField("ほかから取り込む", null, typeof(AnimationClip), false);
            if (EditorGUI.EndChangeCheck() && clip != null)
            {
                var values = _faceRig.ValuesOf(clip);
                if (values.Count == 0) ShowNotification(new GUIContent("この顔に使える値がありません"));
                else
                {
                    Undo.RecordObject(face, "リグボード: 表情の取り込み");
                    face.Values.Clear();
                    foreach (var v in values) face.Set(v.Key, v.Value);
                    EditorUtility.SetDirty(face);
                }
            }
            if (GUILayout.Button("全部「今の顔」に戻す"))
            {
                Undo.RecordObject(face, "リグボード: 表情を戻す");
                face.Values.Clear();
                EditorUtility.SetDirty(face);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("複製する")) NewFace(face.name, face.ToTable());
                if (GUILayout.Button("消す") && EditorUtility.DisplayDialog("表情を消す", $"「{face.name}」をごみ箱へ移します。", "消す", "やめる"))
                    _deferred += () =>
                    {
                        if (face.Clip != null) AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(face.Clip));
                        AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(face));
                        Select("faces", "faces:list");
                    };
            }
        }

        private bool Changed(RigBoardFace face, string property) => face.Has(property) && Mathf.Abs(face.Values.Find(v => v.Property == property).Number - _faceRig.Base(property)) > 0.01f;

        private void DrawHand(RigBoardFace face, bool left)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(left ? "左手" : "右手", GUILayout.Width(28f));
                for (int g = 1; g <= 7; g++)
                {
                    var on = ((left ? face.Left : face.Right) & 1 << g) != 0;
                    var other = _faces.Find(f => f != face && ((left ? f.Left : f.Right) & 1 << g) != 0);
                    var tip = other != null ? $"今は「{other.name}」。押すと、こちらに変わります" : "";
                    var next = GUILayout.Toggle(on, new GUIContent(RigBoardFaceRig.Gestures[g] + (other != null ? "*" : ""), tip), EditorStyles.miniButton, GUILayout.MinWidth(20f));
                    if (next != on) RigBoardFaceRig.Assign(_faces, face, left, g, next);
                }
            }
        }

        private static void FaceToggle(RigBoardFace face, string label, bool value, System.Action<bool> set, string tip)
        {
            EditorGUI.BeginChangeCheck();
            var next = EditorGUILayout.ToggleLeft(new GUIContent(label, tip), value);
            if (!EditorGUI.EndChangeCheck()) return;
            Undo.RecordObject(face, "リグボード: " + label);
            set(next);
            EditorUtility.SetDirty(face);
        }

        /// <summary>色で付ける効果。元からある表情が使っているアバターでだけ出す</summary>
        private void DrawColorSlider(RigBoardFace face, string property, string label)
        {
            if (_faceRig.Touched.Contains(property)) DrawFaceValue(face, property, new GUIContent(label, property), 1f);
        }

        private void DrawFaceValue(RigBoardFace face, string property, GUIContent label, float max)
        {
            var has = face.Has(property);
            var value = has ? face.Values.Find(v => v.Property == property).Number : _faceRig.Base(property);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var next = EditorGUILayout.Slider(label, value, 0f, max);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(face, "リグボード: 表情");
                    face.Set(property, next);
                    EditorUtility.SetDirty(face);
                }
                using (new EditorGUI.DisabledScope(!Changed(face, property)))
                    if (GUILayout.Button(new GUIContent("戻", "今の顔の値に戻す"), EditorStyles.miniButton, GUILayout.Width(24f)))
                    {
                        Undo.RecordObject(face, "リグボード: 表情を戻す");
                        face.Values.RemoveAll(v => v.Property == property);
                        EditorUtility.SetDirty(face);
                    }
            }
        }
    }
}
