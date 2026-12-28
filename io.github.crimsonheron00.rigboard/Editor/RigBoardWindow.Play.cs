using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

namespace RigBoard
{
    // メニューを円形で出し、押した結果を分身で見るノード
    public sealed partial class RigBoardWindow
    {
        private static readonly Color PlayColor = new Color(0.55f, 0.95f, 0.75f);
        private const float PlayWidth = 860f;
        private const float PlayHeight = 640f;
        private const float WheelRadius = 190f;
        private const float WheelHole = 58f;

        // 体の状態: 名前・前へ進む速さ・立っている高さ・座っているか
        private static readonly (string Label, float Speed, float Upright, bool Seated)[] Bodies =
        {
            ("立つ", 0f, 1f, false), ("歩く", 1.6f, 1f, false), ("走る", 3.4f, 1f, false), ("しゃがむ", 0f, 0.55f, false), ("伏せる", 0f, 0.25f, false), ("座る", 0f, 1f, true),
        };

        private RigBoardPlay _play;
        private long _playSignature;
        private bool _playOld;
        private double _playTime, _playCheck;
        /// <summary>開いているメニューの順（最後が今の階層）と、開いている間だけ入れておく値</summary>
        private readonly List<(VRCExpressionsMenu Menu, Control By)> _pages = new List<(VRCExpressionsMenu, Control)>();
        /// <summary>開いているつまみ・スティック</summary>
        private Control _puppet;
        private Vector2 _stick;
        private bool _puppetDrag, _playTurn;
        /// <summary>押しているボタンと、離せる時刻</summary>
        private Control _held;
        private double _heldUntil;
        private bool _release;
        private int _stance, _leftHand, _rightHand;

        private Node PlayNode => _nodes.Find(n => n.Id == "play");
        private bool Playing => _play != null && _play.Alive;

        private void BuildPlayNode()
        {
            var node = new Node { Id = "play", Category = "ためす", Title = "メニューで動かす", Color = PlayColor, Column = 7, Inputs = Playing ? Array.Empty<string>() : new[] { "メニュー" } };
            if (!Playing)
            {
                node.Lines.Add("円形のメニューを押して、動きを見る");
                node.Blocks.Add(new Block
                {
                    Id = "play-start", Title = "動かしてみる", Color = Color.Lerp(PlayColor, Ground, 0.65f), Press = EditorApplication.isPlayingOrWillChangePlaymode ? null : (Action)StartPlay,
                });
            }
            _nodes.Add(node);
            _wires.Add(new Wire { From = "menu", To = "play", In = 0, Color = PlayColor });
        }

        // ---------------------------------------------------------------------
        // 始める・終わる・進める
        // ---------------------------------------------------------------------

        private void StartPlay()
        {
            StopPlay();
            StopPosing();
            var signature = RigBoardFigure.Signature(_avatar);
            _play = RigBoardPlay.Make(_avatar);
            if (_play == null)
            {
                ShowNotification(new GUIContent("組み立てに失敗しました。Console の赤い文を見てください"));
                return;
            }
            _playSignature = signature;
            _playOld = false;
            ClearPlay();
            _playTime = EditorApplication.timeSinceStartup;
            EditorApplication.update += TickPlay;
            Select("play", null);
            Rebuild();
            var node = PlayNode;
            if (node == null) return;
            Layout(node).State = 0;
            PushDown(node);
            // すぐ触れるように、このノードを画面いっぱいに出す
            var r = NodeRect(node);
            var width = position.width - PanelWidth - 56f;
            _zoom = Mathf.Clamp(Mathf.Min(width / r.width, (position.height - TopBar - 40f) / r.height), 0.35f, 1.2f);
            _pan = new Vector2(20f, TopBar + 20f) - r.position * _zoom;
        }

        private void StopPlay()
        {
            EditorApplication.update -= TickPlay;
            if (_play == null) return;
            var play = _play;
            _play = null;
            _pages.Clear();
            _puppet = _held = null;
            play.Dispose();
            MarkDirty();
        }

        /// <summary>体の形に出ない変更（設定の値など）をしたときに、「組み立て直す」を出す</summary>
        private void AskRebuildPlay()
        {
            _playSignature = long.MinValue;
            _playOld = true;
        }

        /// <summary>メニューを閉じ、値を最初に戻す</summary>
        private void ClearPlay()
        {
            _pages.Clear();
            _pages.Add((_play.Menu, null));
            _puppet = _held = null;
            _stick = Vector2.zero;
            _release = _puppetDrag = false;
            _stance = _leftHand = _rightHand = 0;
        }

        private void TickPlay()
        {
            if (!Playing || _avatar == null || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                StopPlay();
                return;
            }
            var now = EditorApplication.timeSinceStartup;
            var passed = now - _playTime;
            if (passed < 1.0 / 30.0) return;
            _playTime = now;
            if (_release && now >= _heldUntil)
            {
                _release = false;
                if (_held != null) SetControl(_held, false);
                _held = null;
            }
            _play.Tick(Mathf.Min((float)passed, 0.1f));
            if (now > _playCheck)
            {
                _playCheck = now + 1.0;
                _playOld = RigBoardFigure.Signature(_avatar) != _playSignature;
            }
            Repaint();
        }

        // ---------------------------------------------------------------------
        // メニューの操作
        // ---------------------------------------------------------------------

        private List<Control> Page => _pages.Count > 0 && _pages[_pages.Count - 1].Menu != null ? _pages[_pages.Count - 1].Menu.controls : new List<Control>();

        /// <summary>押しても効かない項目か（パラメータがアバターに登録されていない）</summary>
        private bool Dead(Control c)
        {
            var needs = c.type == Control.ControlType.Button || c.type == Control.ControlType.Toggle;
            return needs && _play.Find(c.parameter?.name) == null || c.type == Control.ControlType.SubMenu && c.subMenu == null;
        }

        private bool IsOn(Control c) => _play.Find(c.parameter?.name) != null && Mathf.Abs(_play.Get(c.parameter.name) - c.value) < 0.005f;

        private void SetControl(Control c, bool on)
        {
            if (_play.Find(c.parameter?.name) != null) _play.Set(c.parameter.name, on ? c.value : 0f);
        }

        private void SetSub(Control c, int index, float value)
        {
            var name = c.subParameters != null && index < c.subParameters.Length ? c.subParameters[index]?.name : null;
            if (_play.Find(name) != null) _play.Set(name, value);
        }

        private float GetSub(Control c, int index)
        {
            var name = c.subParameters != null && index < c.subParameters.Length ? c.subParameters[index]?.name : null;
            return _play.Find(name) != null ? _play.Get(name) : 0f;
        }

        private void PressControl(Control c)
        {
            if (Dead(c)) return;
            switch (c.type)
            {
                case Control.ControlType.Toggle:
                    SetControl(c, !IsOn(c));
                    break;
                case Control.ControlType.SubMenu:
                    SetControl(c, true);
                    _pages.Add((c.subMenu, c));
                    break;
                case Control.ControlType.RadialPuppet:
                case Control.ControlType.TwoAxisPuppet:
                case Control.ControlType.FourAxisPuppet:
                    SetControl(c, true);
                    _puppet = c;
                    _stick = Vector2.zero;
                    break;
                default:
                    if (_held != null) SetControl(_held, false);
                    SetControl(c, true);
                    _held = c;
                    _release = false;
                    _heldUntil = EditorApplication.timeSinceStartup + 0.2;
                    break;
            }
        }

        private void PlayBack()
        {
            if (_puppet != null)
            {
                if (_puppet.type != Control.ControlType.RadialPuppet) MoveStick(Vector2.zero);
                SetControl(_puppet, false);
                _puppet = null;
                return;
            }
            if (_pages.Count <= 1)
            {
                _play.Reset();
                ClearPlay();
                return;
            }
            var by = _pages[_pages.Count - 1].By;
            _pages.RemoveAt(_pages.Count - 1);
            if (by != null) SetControl(by, false);
        }

        /// <summary>スティックを倒す（右と上がプラス、長さは 1 まで）</summary>
        private void MoveStick(Vector2 v)
        {
            _stick = Vector2.ClampMagnitude(v, 1f);
            if (_puppet.type == Control.ControlType.TwoAxisPuppet)
            {
                SetSub(_puppet, 0, _stick.x);
                SetSub(_puppet, 1, _stick.y);
                return;
            }
            SetSub(_puppet, 0, Mathf.Max(0f, _stick.y));
            SetSub(_puppet, 1, Mathf.Max(0f, _stick.x));
            SetSub(_puppet, 2, Mathf.Max(0f, -_stick.y));
            SetSub(_puppet, 3, Mathf.Max(0f, -_stick.x));
        }

        private void MovePuppet(Vector2 p, Vector2 center)
        {
            var v = new Vector2(p.x - center.x, center.y - p.y);
            if (_puppet.type != Control.ControlType.RadialPuppet)
            {
                MoveStick(v / (WheelRadius * 0.8f));
                return;
            }
            var turn = Mathf.Repeat(Mathf.Atan2(v.x, v.y) / (Mathf.PI * 2f), 1f);
            var now = GetSub(_puppet, 0);
            // 一番上をまたいだときに、0% と 100% の間を飛ばないようにする
            if (_puppetDrag && Mathf.Abs(turn - now) > 0.5f) turn = now > 0.5f ? 1f : 0f;
            SetSub(_puppet, 0, turn);
        }

        // ---------------------------------------------------------------------
        // 場所
        // ---------------------------------------------------------------------

        private Rect PlayFigure(Node n)
        {
            var r = NodeRect(n);
            return new Rect(r.x + 10f, r.y + HeaderHeight + 10f, 400f, PlayHeight);
        }

        private Vector2 WheelCenter(Node n)
        {
            var f = PlayFigure(n);
            return new Vector2(f.xMax + 220f, f.y + WheelRadius + 8f);
        }

        /// <summary>円の下のボタン</summary>
        private IEnumerable<(Rect Row, string Label, bool On, Action Press)> PlayButtons(Node n)
        {
            var f = PlayFigure(n);
            var x = f.xMax + 12f;
            var y = f.y + WheelRadius * 2f + 34f;
            for (int i = 0; i < Bodies.Length; i++)
            {
                var index = i;
                yield return (new Rect(x + 56f + i * 60f, y, 57f, 24f), Bodies[i].Label, _stance == i, () =>
                {
                    _stance = index;
                    _play.SetBody(Bodies[index].Speed, Bodies[index].Upright, Bodies[index].Seated);
                });
            }
            for (int hand = 0; hand < 2; hand++)
                for (int g = 0; g < 8; g++)
                {
                    var left = hand == 0;
                    var gesture = g;
                    yield return (new Rect(x + 56f + g % 4 * 90f, y + 36f + hand * 60f + g / 4 * 27f, 87f, 24f), g == 0 ? "なし" : RigBoardFaceRig.Gestures[g], (left ? _leftHand : _rightHand) == g, () =>
                    {
                        if (left) _leftHand = gesture;
                        else _rightHand = gesture;
                        _play.SetHand(left, gesture);
                    });
                }
            yield return (new Rect(x, y + 164f, 206f, 26f), "組み立て直す", false, () => _deferred += StartPlay);
            yield return (new Rect(x + 212f, y + 164f, 206f, 26f), "終わる", false, () => _deferred += StopPlay);
        }

        /// <summary>円のどの区切りか。-1: 真ん中、0: 一番上（戻る）、1〜: 項目、-2: 円の外</summary>
        private int SliceAt(Vector2 p, Vector2 center)
        {
            var v = p - center;
            if (v.magnitude > WheelRadius) return -2;
            if (v.magnitude < WheelHole) return -1;
            var count = Page.Count + 1;
            return Mathf.FloorToInt(Mathf.Repeat(Mathf.Atan2(v.x, -v.y) / (Mathf.PI * 2f) + 0.5f / count, 1f) * count) % count;
        }

        // ---------------------------------------------------------------------
        // マウス
        // ---------------------------------------------------------------------

        private bool OnPlay(Vector2 p, out Node node)
        {
            node = PlayNode;
            return Playing && node != null && Layout(node).State == 0 && _nodes.LastOrDefault(n => NodeRect(n).Contains(p)) == node;
        }

        private bool PressPlay(Vector2 p)
        {
            if (!OnPlay(p, out var node)) return false;
            if (PlayFigure(node).Contains(p))
            {
                Select("play", null);
                _playTurn = true;
                return true;
            }
            var button = PlayButtons(node).FirstOrDefault(b => b.Row.Contains(p));
            if (button.Press != null)
            {
                button.Press();
                return true;
            }
            var center = WheelCenter(node);
            var slice = SliceAt(p, center);
            if (slice == -2) return false;
            if (_selectedNode != "play") Select("play", null);
            if (slice == -1 && (_puppet == null || _puppet.type == Control.ControlType.RadialPuppet) || slice == 0 && _puppet == null) PlayBack();
            else if (_puppet != null)
            {
                MovePuppet(p, center);
                _puppetDrag = true;
            }
            else if (slice > 0) PressControl(Page[slice - 1]);
            return true;
        }

        private bool DragPlay(Vector2 p, Vector2 delta)
        {
            if (_playTurn && Playing)
            {
                _play.Turn += new Vector2(delta.x * 0.6f, delta.y * 0.3f);
                _play.Turn.y = Mathf.Clamp(_play.Turn.y, -60f, 60f);
                return true;
            }
            if (!_puppetDrag || _puppet == null || !Playing || PlayNode == null) return false;
            MovePuppet(p, WheelCenter(PlayNode));
            return true;
        }

        private void ReleasePlay()
        {
            _playTurn = false;
            if (_held != null) _release = true;
            if (_puppetDrag && _puppet != null && Playing && _puppet.type != Control.ControlType.RadialPuppet) MoveStick(Vector2.zero);
            _puppetDrag = false;
        }

        /// <summary>分身の上でホイールを回すと、分身に寄る</summary>
        private bool ScrollPlay(Vector2 p, float delta)
        {
            if (!OnPlay(p, out var node) || !PlayFigure(node).Contains(p)) return false;
            _play.Zoom = Mathf.Clamp(_play.Zoom * Mathf.Pow(0.94f, delta), 0.7f, 5f);
            return true;
        }

        // ---------------------------------------------------------------------
        // 描く
        // ---------------------------------------------------------------------

        private void DrawPlay(Node n)
        {
            var figure = PlayFigure(n);
            // 画面の外なら、重い絵は描かない
            if (S(figure).Overlaps(new Rect(0f, TopBar, position.width, position.height))) _play.Draw(S(figure), Ground);
            Fill(S(figure), Edge, 6f * _zoom, 1f);
            Label(new Rect(figure.x + 10f, figure.yMax - 24f, figure.width - 20f, 18f), "ドラッグで回す・ホイールで寄る", _small, Muted);
            if (_playOld) Label(new Rect(figure.x + 10f, figure.y + 6f, figure.width - 20f, 18f), "アバターが変わりました。「組み立て直す」で反映します", _small, new Color(1f, 0.72f, 0.3f));

            DrawWheel(WheelCenter(n));
            var first = true;
            var y = figure.y + WheelRadius * 2f + 34f;
            foreach (var (row, label, on, _) in PlayButtons(n))
            {
                Fill(S(row), on ? Color.Lerp(PlayColor, Ground, 0.45f) : BlockOff, 5f * _zoom);
                Label(new Rect(row.x + 2f, row.y, row.width - 4f, row.height), label, _pill, on ? Color.white : TextColor);
                if (!first) continue;
                first = false;
                Label(new Rect(figure.xMax + 12f, y + 2f, 52f, 20f), "体", _bold, Muted);
                Label(new Rect(figure.xMax + 12f, y + 38f, 52f, 20f), "左手", _bold, LeftHandColor);
                Label(new Rect(figure.xMax + 12f, y + 98f, 52f, 20f), "右手", _bold, RightHandColor);
            }
        }

        /// <summary>一番上を 0 とした割合を、時計回りの向きに直す</summary>
        private static Vector2 Around(float turn) => new Vector2(Mathf.Sin(turn * Mathf.PI * 2f), -Mathf.Cos(turn * Mathf.PI * 2f));

        private void DrawWheel(Vector2 center)
        {
            var c = (Vector3)S(center);
            var radius = WheelRadius * _zoom;
            var dark = new Color(0.10f, 0.16f, 0.20f);
            var line = new Color(0.25f, 0.50f, 0.52f);
            Handles.color = line;
            Handles.DrawSolidDisc(c, Vector3.forward, radius + 2f);
            Handles.color = dark;
            Handles.DrawSolidDisc(c, Vector3.forward, radius);
            if (_puppet != null) DrawPuppet(center, c, radius);
            else
            {
                var page = Page;
                var count = page.Count + 1;
                var hover = SliceAt((Event.current.mousePosition - _pan) / _zoom, center);
                for (int i = 0; i < count; i++)
                {
                    var control = i == 0 ? null : page[i - 1];
                    var on = control != null && (control.type == Control.ControlType.Toggle && IsOn(control) || control == _held);
                    if (on || hover == i)
                    {
                        Handles.color = on ? Color.Lerp(PlayColor, dark, hover == i ? 0.45f : 0.6f) : Color.Lerp(line, dark, 0.6f);
                        Handles.DrawSolidArc(c, Vector3.forward, Around((i - 0.5f) / count), 360f / count, radius);
                    }
                }
                Handles.color = line;
                for (int i = 0; i < count && count > 1; i++)
                {
                    var d = (Vector3)Around((i - 0.5f) / count);
                    Handles.DrawAAPolyLine(2f, c + d * WheelHole * _zoom, c + d * radius);
                }
                for (int i = 0; i < count; i++)
                {
                    var at = center + Around((float)i / count) * (WheelRadius * 0.67f);
                    if (i == 0)
                    {
                        Label(new Rect(at.x - 50f, at.y - 10f, 100f, 20f), _pages.Count > 1 ? "戻る" : "最初に戻す", _pill, TextColor);
                        continue;
                    }
                    var control = page[i - 1];
                    var dead = Dead(control);
                    var text = RigBoardMenu.Plain(control.name, "");
                    var hasIcon = control.icon != null;
                    var tint = GUI.color;
                    if (dead) GUI.color = new Color(1f, 1f, 1f, 0.35f);
                    if (hasIcon) GUI.DrawTexture(S(new Rect(at.x - 20f, at.y - (text.Length > 0 ? 28f : 20f), 40f, 40f)), control.icon, ScaleMode.ScaleToFit, true);
                    GUI.color = tint;
                    Label(new Rect(at.x - 48f, at.y + (hasIcon ? 13f : -10f), 96f, 18f), text, _pill, dead ? Muted : Color.white);
                    var mark = control.type == Control.ControlType.SubMenu ? "▶" : control.type == Control.ControlType.RadialPuppet ? $"{GetSub(control, 0) * 100f:0}%"
                        : control.type == Control.ControlType.TwoAxisPuppet || control.type == Control.ControlType.FourAxisPuppet ? "＋" : null;
                    if (mark != null) Label(new Rect(at.x - 30f, at.y + (hasIcon ? 29f : 8f), 60f, 16f), mark, _pill, Muted);
                }
            }
            if (_puppet != null && _puppet.type != Control.ControlType.RadialPuppet) return;
            Handles.color = line;
            Handles.DrawSolidDisc(c, Vector3.forward, WheelHole * _zoom);
            Handles.color = Ground;
            Handles.DrawSolidDisc(c, Vector3.forward, WheelHole * _zoom - 2f);
            Handles.color = Color.white;
            var title = _puppet != null ? $"{GetSub(_puppet, 0) * 100f:0}%" : _pages.Count > 1 ? RigBoardMenu.Plain(_pages[_pages.Count - 1].By.name, "メニュー") : "メニュー";
            Label(new Rect(center.x - WheelHole + 4f, center.y - 18f, WheelHole * 2f - 8f, 20f), title, _pill, TextColor);
            if (_puppet != null || _pages.Count > 1) Label(new Rect(center.x - WheelHole + 4f, center.y + 2f, WheelHole * 2f - 8f, 16f), "押すと戻る", _pill, Muted);
        }

        private void DrawPuppet(Vector2 center, Vector3 c, float radius)
        {
            var fill = Color.Lerp(PlayColor, Ground, 0.35f);
            if (_puppet.type == Control.ControlType.RadialPuppet)
            {
                var value = Mathf.Clamp01(GetSub(_puppet, 0));
                Handles.color = fill;
                Handles.DrawSolidArc(c, Vector3.forward, Vector3.down, value * 360f, radius * 0.92f);
                var knob = c + (Vector3)Around(value) * radius * 0.75f;
                Handles.color = Color.white;
                Handles.DrawSolidDisc(knob, Vector3.forward, 9f * _zoom);
                return;
            }
            Handles.color = new Color(1f, 1f, 1f, 0.12f);
            Handles.DrawAAPolyLine(2f, c + Vector3.left * radius, c + Vector3.right * radius);
            Handles.DrawAAPolyLine(2f, c + Vector3.up * radius, c + Vector3.down * radius);
            var at = c + new Vector3(_stick.x, -_stick.y) * radius * 0.8f;
            Handles.color = fill;
            Handles.DrawAAPolyLine(4f, c, at);
            Handles.DrawSolidDisc(at, Vector3.forward, 14f * _zoom);
            Handles.color = Color.white;
            var labels = _puppet.labels ?? Array.Empty<Control.Label>();
            for (int i = 0; i < labels.Length && i < 4; i++)
            {
                var p = center + Around(i / 4f) * (WheelRadius * 0.85f);
                Label(new Rect(p.x - 45f, p.y - 9f, 90f, 18f), RigBoardMenu.Plain(labels[i].name, ""), _pill, TextColor);
            }
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private void DrawPlayPanel()
        {
            EditorGUILayout.LabelField("ためす・メニューで動かす", EditorStyles.boldLabel);
            if (!Playing)
            {
                EditorGUILayout.LabelField("アップロードと同じ形に組み立てた分身を、円形のメニューで動かします。再生モードには入りません。アバターは変わりません。組み立ての間、Unity が少し止まります。", _panelText);
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button("動かしてみる", GUILayout.Height(26f))) _deferred += StartPlay;
                return;
            }
            EditorGUILayout.LabelField("円の項目を押すと、ゲーム内のメニューと同じように動きます。真ん中か「戻る」で 1 つ戻ります。", _panelText);
            if (_puppet != null)
                EditorGUILayout.LabelField(_puppet.type == Control.ControlType.RadialPuppet ? "円の上をドラッグすると、値が変わります。" : "円の中をドラッグすると、スティックを倒せます。離すと 0 に戻ります。円の外の「スティックを閉じる」で終わります。", _panelText);
            if (_puppet != null && _puppet.type != Control.ControlType.RadialPuppet && GUILayout.Button("スティックを閉じる")) PlayBack();
            EditorGUILayout.LabelField("揺れ物・パーティクル・音・触れて動く仕掛け・ほかの人からの見え方は、ここでは出ません。" + (RigBoardPlay.HasEmotes ? "VRChat 標準の歩き・走りは、止まった姿勢で出ます。" : "VRChat 標準の歩き・走り・エモートは、止まった姿勢で出ます（Gesture Manager を入れると、エモートは動きます）。"), _panelText);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("今の値", EditorStyles.boldLabel);
            foreach (var p in _play.Declared)
            {
                var v = _play.Get(p.name);
                EditorGUILayout.LabelField(p.name, p.valueType == VRCExpressionParameters.ValueType.Bool ? v != 0f ? "オン" : "オフ" : p.valueType == VRCExpressionParameters.ValueType.Int ? $"{v:0}" : $"{v:0.00}");
            }
        }
    }
}
