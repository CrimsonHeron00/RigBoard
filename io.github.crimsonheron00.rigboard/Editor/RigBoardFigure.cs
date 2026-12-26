using System.Collections.Generic;
using System.Linq;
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

        public static RigBoardFigure Make(VRCAvatarDescriptor avatar, int width, int height, Color background)
        {
            var figure = new RigBoardFigure();
            var clone = RigBoardPoser.MakeClone(avatar);
            var view = new PreviewRenderUtility();
            try
            {
                view.AddSingleGO(clone);
                clone.SetActive(true);
                var animator = clone.GetComponent<Animator>();
                if (animator == null || !animator.isHuman) return figure;
                var points = RigBoardParts.List.Select(p => (p.Part, Bone: animator.GetBoneTransform(p.Bone))).Where(p => p.Bone != null).ToDictionary(p => p.Part, p => p.Bone.position);
                // 頭の飾りも入るように、目の高さから少し余裕を取る
                var top = avatar.ViewPosition.y * 1.22f;
                var bottom = Mathf.Min(0f, clone.transform.position.y) - avatar.ViewPosition.y * 0.04f;
                var half = points.Values.Max(p => Mathf.Abs(p.x)) + avatar.ViewPosition.y * 0.1f;
                var size = Mathf.Max((top - bottom) * 0.5f, half * height / width);
                var middle = (top + bottom) * 0.5f;

                var camera = view.camera;
                camera.orthographic = true;
                camera.orthographicSize = size;
                camera.transform.SetPositionAndRotation(new Vector3(0f, middle, 10f), Quaternion.Euler(0f, 180f, 0f));
                camera.nearClipPlane = 0.1f;
                camera.farClipPlane = 20f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = background;
                view.lights[0].intensity = 1f;
                view.lights[0].transform.rotation = Quaternion.Euler(20f, 170f, 0f);
                view.lights[1].intensity = 0f;
                view.ambientColor = new Color(0.45f, 0.45f, 0.45f);
                view.BeginStaticPreview(new Rect(0f, 0f, width, height));
                view.Render(false, false);
                figure.Image = view.EndStaticPreview();
                figure.Image.hideFlags = HideFlags.HideAndDontSave;

                points[BodyPart.Head] = new Vector3(0f, avatar.ViewPosition.y, 0f);
                foreach (var p in points)
                    figure.Anchors[p.Key] = new Vector2(0.5f - p.Value.x / (size * 2f * width / height), 0.5f - (p.Value.y - middle) / (size * 2f));
                return figure;
            }
            finally
            {
                view.Cleanup();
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
