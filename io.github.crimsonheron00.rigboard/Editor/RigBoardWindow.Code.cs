using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // ノードの中身をコードに展開して、数値を直接書き換える欄
    public sealed partial class RigBoardWindow
    {
        // IMGUI の文字の欄は、長すぎると描けない
        private const int MaxCode = 14000;

        private bool _codeOpen, _codeDirty, _codeBad;
        private string _codeText = "", _codeKey, _codeStatus = "";
        private GUIStyle _codeStyle;
        private Vector2 _codeScroll;

        private static Rect CodeButton(Rect r) => new Rect(r.xMax - 62f, r.y + 8f, 28f, 20f);

        /// <summary>コードで見せる部品。コードにしないノードなら空</summary>
        private List<Component> CodeSource(Node n, string block)
        {
            var list = new List<Component>();
            if (n == null || _avatar == null) return list;
            block = block ?? "";
            if (n.Id.StartsWith("spring:"))
            {
                var groups = _model.Springs.Where(g => "spring:" + g.Category == n.Id).ToList();
                var one = groups.Find(g => "pb:" + g.Key == block);
                list.AddRange(one != null ? one.Bones : groups.SelectMany(g => g.Bones));
            }
            else if (n.Id == "colliders")
            {
                var one = _model.Colliders.Find(c => "col:" + c.GetInstanceID() == block);
                if (one != null) list.Add(one);
                else list.AddRange(_model.Colliders);
            }
            else if (IsToolNode(n) || IsGimmickNode(n))
            {
                var parts = IsToolNode(n) ? _tools.Find(t => t.Id == n.Id)?.Parts : GimmickParts(_gimmicks.Find(g => g.NodeId == n.Id));
                if (parts == null || parts.Count == 0) return list;
                var one = PartOf(block);
                if (one != null && parts.Contains(one)) list.Add(one);
                else if (IsGimmickNode(n) && parts[0].GetType().Name != nameof(ModularAvatarParameters)) list.Add(parts[0]); // 設定の部品。パラメータは、ブロックを選ぶと出る
                else list.AddRange(parts);
            }
            return list.Where(c => c != null).ToList();
        }

        private List<CodePart> CodeParts(List<Component> source)
        {
            var parts = RigBoardCode.Parts(source, _avatar.transform);
            // パラメータのブロックを選んでいるときは、そのパラメータだけ
            var slash = _selectedBlock != null && _selectedBlock.StartsWith("cmp:") ? _selectedBlock.IndexOf('/') : -1;
            if (slash > 0 && parts.Count == 1) parts[0].Row = _selectedBlock.Substring(slash + 1);
            return parts;
        }

        private bool HasCode(Node n) => CodeSource(n, null).Count > 0;

        private void ClickCode(Node n)
        {
            var open = !(_codeOpen && _selectedNode == n.Id);
            if (!TrySelect(n.Id, _selectedNode == n.Id ? _selectedBlock : null)) return;
            _codeOpen = open;
        }

        /// <summary>書き換え中のコードがあるときは、反映するか元に戻すまで、ほかへ移らない</summary>
        partial void HoldSelection(string node, string block, ref bool held)
        {
            if (!_codeDirty || !_codeOpen || node == _selectedNode && block == _selectedBlock) return;
            ShowNotification(new GUIContent("コードを書き換えています。「反映」か「元に戻す」を押してください"));
            held = true;
        }

        partial void ClickCodeButton(Node n, Rect r, Vector2 p, ref bool used)
        {
            if (!CodeButton(r).Contains(p) || !HasCode(n)) return;
            ClickCode(n);
            used = true;
        }

        partial void DrawCodeButton(Node n, Rect r)
        {
            if (!HasCode(n)) return;
            var code = CodeButton(r);
            var on = _codeOpen && n.Id == _selectedNode;
            Fill(S(code), on ? n.Color : Edge, 5f * _zoom);
            Label(code, "</>", _pill, on ? Ground : TextColor);
        }

        partial void DrawCodeHint() => EditorGUILayout.LabelField("見出しの </> を押すと、中身をコードで見て、数値を直接書き換えられます。", _panelText);

        partial void DrawCodePanel(Node node, ref bool drawn) => drawn = DrawCode(node);

        partial void ForgetCode()
        {
            _codeDirty = false;
            _codeKey = null;
            _codeStatus = "";
        }

        /// <summary>右の欄の一番上の「値 / コード」。コードを出したら true</summary>
        private bool DrawCode(Node node)
        {
            var source = CodeSource(node, _selectedBlock);
            if (source.Count == 0) return false;
            using (new EditorGUI.DisabledScope(_codeDirty))
            {
                var next = GUILayout.Toolbar(_codeOpen ? 1 : 0, new[] { "値", "</> コード" }) == 1;
                if (next != _codeOpen) _deferred += () => _codeOpen = next;
            }
            EditorGUILayout.Space(4f);
            if (!_codeOpen) return false;

            var parts = CodeParts(source);
            var key = node.Id + "|" + _selectedBlock;
            // 書き換えていない間は、今の値を見せ続ける。部品の数が途中で変わらないように、Layout のときだけ読む
            if (!_codeDirty && (Event.current.type == EventType.Layout || _codeKey != key))
            {
                if (_codeKey != key) _codeStatus = "";
                _codeKey = key;
                _codeText = RigBoardCode.Write(parts, MaxCode);
            }
            EditorGUILayout.LabelField(node.Title, EditorStyles.boldLabel);
            if (_codeText == null)
            {
                EditorGUILayout.LabelField("長すぎて、まとめては出せません。ノードのブロックを 1 つ押すと、その部品だけのコードが出ます。部品だけでも長いときは、中のパラメータを押してください。", _panelText);
                return true;
            }
            EditorGUILayout.LabelField(_codeDirty ? "書き換えています。反映するまで、アバターは変わりません。" : "数値を書き換えて「反映」（Ctrl+Enter）を押してください。// の行は、ここでは変えられません。", _panelText);

            var e = Event.current;
            if (_codeDirty && e.type == EventType.KeyDown && e.control && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                _deferred += ApplyCode;
                e.Use();
            }
            if (_codeStyle == null)
                _codeStyle = new GUIStyle(EditorStyles.textArea) { font = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "MS Gothic", "Courier New" }, 12), fontSize = 12, wordWrap = false, richText = false, padding = new RectOffset(6, 6, 6, 6) };
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!_codeDirty))
                {
                    if (GUILayout.Button("反映", GUILayout.Height(24f))) _deferred += ApplyCode;
                    if (GUILayout.Button("元に戻す", GUILayout.Height(24f))) _deferred += () =>
                    {
                        ForgetCode();
                        GUIUtility.keyboardControl = 0;
                    };
                }
                if (GUILayout.Button("コピー", GUILayout.Height(24f), GUILayout.Width(60f))) EditorGUIUtility.systemCopyBuffer = _codeText;
            }
            if (_codeStatus.Length > 0) EditorGUILayout.HelpBox(_codeStatus, _codeBad ? MessageType.Error : MessageType.Info);
            var size = _codeStyle.CalcSize(new GUIContent(_codeText));
            // 横に長いコードだけを横へ動かす（上のボタンは動かさない）
            _codeScroll = EditorGUILayout.BeginScrollView(_codeScroll, GUILayout.Height(size.y + 40f));
            var text = GUILayout.TextArea(_codeText, _codeStyle, GUILayout.Width(Mathf.Max(PanelWidth - 48f, size.x + 12f)), GUILayout.Height(size.y + 16f));
            EditorGUILayout.EndScrollView();
            if (text != _codeText)
            {
                _codeText = text;
                _codeDirty = true;
                _codeStatus = "";
            }
            return true;
        }

        private void ApplyCode()
        {
            var node = _nodes.Find(n => n.Id == _selectedNode);
            if (!_codeDirty || node == null) return;
            var errors = new List<string>();
            var changed = RigBoardCode.Apply(CodeParts(CodeSource(node, _selectedBlock)), _codeText, errors);
            _codeBad = errors.Count > 0;
            if (_codeBad)
            {
                _codeStatus = "間違いがあるので、何も変えていません。\n" + string.Join("\n", errors.Take(8)) + (errors.Count > 8 ? $"\nほか {errors.Count - 8} 個" : "");
                return;
            }
            _codeDirty = false;
            GUIUtility.keyboardControl = 0;
            _codeStatus = changed.Count == 0 ? "変わった値はありません。" : $"{changed.Sum(c => c.Keys.Count)} 個の値を変えました（Ctrl+Z で戻せます）。";
            foreach (var (component, keys) in changed) Written(component, keys);
        }
    }
}
