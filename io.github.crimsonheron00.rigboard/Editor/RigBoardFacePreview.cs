using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RigBoard
{
    /// <summary>顔の見本。別の見えないシーンに分身を置いて写すので、本物のアバターの顔は変えない</summary>
    public sealed class RigBoardFacePreview : IDisposable
    {
        private readonly RigBoardFaceRig _rig;
        private readonly PreviewRenderUtility _view;
        private readonly GameObject _clone;
        private readonly SkinnedMeshRenderer _face;
        private readonly Material[] _sources;
        private readonly Material[] _materials;
        private readonly Vector3 _center;
        private readonly float _size;
        private RigBoardPaint _paint;
        private long _paintSignature;

        /// <summary>見る向き（度）と近さ</summary>
        public Vector2 Turn;
        public float Zoom = NormalZoom;
        public const float NormalZoom = 0.85f;

        public bool Alive => _clone != null && _face != null && _rig.Face != null;

        public RigBoardFacePreview(RigBoardFaceRig rig)
        {
            _rig = rig;
            _clone = RigBoardPoser.MakeClone(rig.Avatar);
            _view = new PreviewRenderUtility();
            _view.AddSingleGO(_clone);
            _clone.SetActive(true);
            _face = _clone.transform.Find(rig.Path)?.GetComponent<SkinnedMeshRenderer>();
            // 色も試せるように、顔のマテリアルは写しを使う
            _sources = rig.Face.sharedMaterials;
            PaintClone();
            _materials = _sources.Select(m => m == null ? null : new Material(m) { hideFlags = HideFlags.HideAndDontSave }).ToArray();
            if (_face != null) _face.sharedMaterials = _materials;

            var view = rig.Avatar.ViewPosition;
            var animator = _clone.GetComponent<Animator>();
            var head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            // 首の付け根から目までの高さを、顔の大きさの目安にする
            _size = head != null ? Mathf.Max(0.05f, view.y - head.position.y) * 2.6f : 0.25f;
            _center = new Vector3(0f, view.y - _size * 0.12f, head != null ? head.position.z : view.z);
            _view.camera.fieldOfView = 20f;
            _view.camera.nearClipPlane = 0.02f;
            _view.camera.farClipPlane = 20f;
            _view.camera.clearFlags = CameraClearFlags.SolidColor;
            _view.camera.backgroundColor = new Color(0.20f, 0.22f, 0.27f, 1f);
            _view.lights[0].intensity = 1f;
            _view.lights[0].transform.rotation = Quaternion.Euler(20f, 170f, 0f);
            _view.lights[1].intensity = 0f;
            _view.ambientColor = new Color(0.45f, 0.45f, 0.45f);
        }

        /// <summary>作った後で、付け足す見た目が変わったか（作り直しが要る）</summary>
        public bool Stale => _paintSignature != RigBoardPaint.Signature(_rig.Avatar);

        private void PaintClone()
        {
            _paintSignature = RigBoardPaint.Signature(_rig.Avatar);
            _paint = RigBoardPaint.Make(_rig.Avatar);
            _paint.Apply(_clone);
        }

        public void Dispose()
        {
            _paint.Dispose();
            _view.Cleanup();
            if (_clone != null) Object.DestroyImmediate(_clone);
            foreach (var m in _materials)
                if (m != null) Object.DestroyImmediate(m);
        }

        /// <summary>値を分身の顔に付ける。書いていない値は、本物の今の顔に合わせる</summary>
        private void Pose(Dictionary<string, float> values)
        {
            var mesh = _face.sharedMesh;
            for (int i = 0; i < mesh.blendShapeCount; i++)
                _face.SetBlendShapeWeight(i, values.TryGetValue("blendShape." + mesh.GetBlendShapeName(i), out var v) ? v : _rig.Face.GetBlendShapeWeight(i));
            for (int i = 0; i < _materials.Length; i++)
            {
                var m = _materials[i];
                if (m == null || _sources[i] == null) continue;
                m.CopyPropertiesFromMaterial(_sources[i]);
                _paint.Swap(m);
                foreach (var v in values)
                {
                    if (!v.Key.StartsWith("material.")) continue;
                    var name = v.Key.Substring(9);
                    var dot = name.LastIndexOf('.');
                    if (dot < 0)
                    {
                        if (m.HasProperty(name)) m.SetFloat(name, v.Value);
                        continue;
                    }
                    var channel = "rgba".IndexOf(name[name.Length - 1]);
                    if (channel < 0) channel = "xyzw".IndexOf(name[name.Length - 1]);
                    name = name.Substring(0, dot);
                    if (channel < 0 || !m.HasProperty(name)) continue;
                    var vector = m.GetVector(name);
                    vector[channel] = v.Value;
                    m.SetVector(name, vector);
                }
            }
        }

        private void Shoot(Vector2 turn, float zoom)
        {
            var rotation = Quaternion.Euler(turn.y, 180f + turn.x, 0f);
            var distance = _size * 0.5f / Mathf.Tan(10f * Mathf.Deg2Rad) / zoom;
            _view.camera.transform.SetPositionAndRotation(_center - rotation * Vector3.forward * distance, rotation);
            _view.Render(false, false);
        }

        /// <summary>右の欄に大きく出す（Repaint のときだけ呼ぶ）</summary>
        public void Draw(Rect rect, Dictionary<string, float> values)
        {
            Pose(values);
            _view.BeginPreview(rect, GUIStyle.none);
            Shoot(Turn, Zoom);
            GUI.DrawTexture(rect, _view.EndPreview(), ScaleMode.StretchToFill, false);
        }

        /// <summary>一覧に出す小さい絵</summary>
        public Texture2D Thumbnail(Dictionary<string, float> values, int size)
        {
            Pose(values);
            _view.BeginStaticPreview(new Rect(0f, 0f, size, size));
            Shoot(Vector2.zero, 0.95f);
            var texture = _view.EndStaticPreview();
            texture.hideFlags = HideFlags.HideAndDontSave;
            return texture;
        }
    }
}
