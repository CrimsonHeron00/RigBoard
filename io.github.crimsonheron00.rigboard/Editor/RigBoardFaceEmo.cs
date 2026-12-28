using System.Collections.Generic;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
#if RIGBOARD_FACEEMO
using System;
using System.Linq;
using System.Text;
using Suzuryg.FaceEmo.AppMain;
using Suzuryg.FaceEmo.Components;
using Suzuryg.FaceEmo.Components.Data;
using Suzuryg.FaceEmo.Detail.AV3;
using Suzuryg.FaceEmo.Detail.AV3.Importers;
using Suzuryg.FaceEmo.Detail.Data;
using Suzuryg.FaceEmo.Detail.Drawing;
using Suzuryg.FaceEmo.Detail.Localization;
using Suzuryg.FaceEmo.Detail;
using Suzuryg.FaceEmo.Domain;
using Suzuryg.FaceEmo.UseCase;
using UnityEditor;
using UnityEditor.SceneManagement;
using FaceMenu = Suzuryg.FaceEmo.Domain.Menu;
using FaceAnimation = Suzuryg.FaceEmo.Domain.Animation;
#endif

namespace RigBoard
{
    /// <summary>FaceEmo の表情パターン 1 つ（またはパターンをまとめたグループ）</summary>
    public sealed class FaceEmoPattern
    {
        public sealed class Branch
        {
            /// <summary>いつ出すか（「左手 グー」など）</summary>
            public string When;
            public AnimationClip Clip;
            public bool Blink;
            public bool Talk;
            /// <summary>上の表情が先に当てはまり、出る場面がない</summary>
            public bool Hidden;
        }

        public string Id;
        public string Name;
        public bool IsGroup;
        public int Depth;
        /// <summary>FaceEmo のメニューに入っていて、アバターに適用される</summary>
        public bool On;
        /// <summary>最初に使われるパターン</summary>
        public bool Default;
        /// <summary>リグボードの表情から作ったもの（反映のたびに作り直す）</summary>
        public bool Ours;
        public readonly List<Branch> Branches = new List<Branch>();
    }

    /// <summary>
    /// FaceEmo のデータの読み書きと、アバターへの適用。どれも、プロジェクトに入っている FaceEmo の機能を呼ぶ。
    /// 利用者が FaceEmo で作ったパターンは残し、リグボードの表情は専用のグループ 1 つにまとめる。
    /// 変える処理の戻り値は、できなかった理由（できたら null）
    /// </summary>
    public static class RigBoardFaceEmo
    {
#if RIGBOARD_FACEEMO
        public const bool CanEdit = true;
        private const string GroupId = "RigBoard";
        private const string HandsId = "RigBoard/hands";
        private const string FaceIdHead = "RigBoard/face/";

        private static (int Menu, int Backup) _key;
        private static List<FaceEmoPattern> _patterns = new List<FaceEmoPattern>();
        private static bool _same;

        // ---------------------------------------------------------------------
        // 読み取り
        // ---------------------------------------------------------------------

        public static List<FaceEmoPattern> Read(GameObject launcher)
        {
            Refresh(launcher);
            return _patterns;
        }

        /// <summary>FaceEmo の今の設定が、最後にアバターへ適用したものと同じか（FaceEmo は適用のたびに控えを残す）</summary>
        public static bool Applied(GameObject launcher)
        {
            Refresh(launcher);
            return _same;
        }

        public static bool HasOurs(GameObject launcher) => Read(launcher).Exists(p => p.Id == GroupId);

        private static void Refresh(GameObject launcher)
        {
            var saved = launcher.TryGetComponent<MenuRepositoryComponent>(out var c) ? c.SerializableMenu : null;
            var backup = launcher.TryGetComponent<RestorationCheckpoint>(out var r) ? r.LatestBackup as FaceEmoProject : null;
            // FaceEmo は保存のたびに入れ物を作り直すので、同じ入れ物なら中身も同じ
            var key = (saved != null ? saved.GetInstanceID() : 0, backup != null ? backup.GetInstanceID() : 0);
            if (key == _key) return;
            _key = key;
            _patterns = new List<FaceEmoPattern>();
            _same = false;
            if (saved == null) return;
            var menu = saved.Load();
            Walk(menu, menu.Registered, true, 0, false);
            Walk(menu, menu.Unregistered, false, 0, false);
            _same = backup != null && backup.SerializableMenu != null && Dump(backup.SerializableMenu.Load()) == Dump(menu);
        }

        private static void Walk(FaceMenu menu, IMenuItemList list, bool on, int depth, bool ours)
        {
            foreach (var id in list.Order)
            {
                var pattern = new FaceEmoPattern { Id = id, On = on, Depth = depth, Ours = ours || id == GroupId, Default = on && menu.DefaultSelection == id };
                _patterns.Add(pattern);
                if (list.GetType(id) == MenuItemType.Group)
                {
                    pattern.IsGroup = true;
                    pattern.Name = list.GetGroup(id).DisplayName;
                    Walk(menu, list.GetGroup(id), on, depth + 1, pattern.Ours);
                    continue;
                }
                var mode = list.GetMode(id);
                var clip = ClipOf(mode.Animation);
                pattern.Name = mode.ChangeDefaultFace && mode.UseAnimationNameAsDisplayName && clip != null ? clip.name : mode.DisplayName;
                foreach (var b in mode.Branches)
                    pattern.Branches.Add(new FaceEmoPattern.Branch
                    {
                        When = b.Conditions.Count == 0 ? "条件なし（出ません）" : string.Join(" かつ ", b.Conditions.Select(TextOf)), Clip = ClipOf(b.BaseAnimation),
                        Blink = b.BlinkEnabled, Talk = b.MouthTrackingControl == MouthTrackingControl.Tracking, Hidden = !b.IsReachable,
                    });
            }
        }

        private static AnimationClip ClipOf(FaceAnimation animation) =>
            string.IsNullOrEmpty(animation?.GUID) ? null : AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(animation.GUID));

        private static string TextOf(Condition c)
        {
            var hand = c.Hand == Hand.Left ? "左手" : c.Hand == Hand.Right ? "右手" : c.Hand == Hand.OneSide ? "片手だけ" : c.Hand == Hand.Either ? "どちらかの手" : "両手";
            return hand + " " + (c.HandGesture == HandGesture.Neutral ? "何もしない" : RigBoardFaceRig.Gestures[(int)c.HandGesture]) + (c.ComparisonOperator == ComparisonOperator.NotEqual ? " 以外" : "");
        }

        /// <summary>中身を比べるための文</summary>
        private static string Dump(FaceMenu menu)
        {
            var text = new StringBuilder(menu.DefaultSelection);
            void List(IMenuItemList list)
            {
                text.Append('{');
                foreach (var id in list.Order)
                {
                    text.Append('\n').Append(id).Append('|');
                    if (list.GetType(id) == MenuItemType.Group)
                    {
                        text.Append(list.GetGroup(id).DisplayName);
                        List(list.GetGroup(id));
                        continue;
                    }
                    var m = list.GetMode(id);
                    text.Append($"{m.DisplayName}|{m.ChangeDefaultFace}|{m.UseAnimationNameAsDisplayName}|{m.EyeTrackingControl}|{m.MouthTrackingControl}|{m.BlinkEnabled}|{m.MouthMorphCancelerEnabled}|{m.Animation?.GUID}");
                    foreach (var b in m.Branches)
                        text.Append($"\n>{string.Join(",", b.Conditions.Select(c => $"{c.Hand}{c.ComparisonOperator}{c.HandGesture}"))}|{b.EyeTrackingControl}|{b.MouthTrackingControl}|{b.BlinkEnabled}|{b.MouthMorphCancelerEnabled}|{b.IsLeftTriggerUsed}|{b.IsRightTriggerUsed}|{b.BaseAnimation?.GUID}|{b.LeftHandAnimation?.GUID}|{b.RightHandAnimation?.GUID}|{b.BothHandsAnimation?.GUID}");
                }
                text.Append('}');
            }
            List(menu.Registered); // 使っていないパターンは、アバターに入らないので比べない
            return text.ToString();
        }

        // ---------------------------------------------------------------------
        // 書き込み
        // ---------------------------------------------------------------------

        private static string Edit(GameObject launcher, string label, Func<FaceMenu, string> change)
        {
            if (!launcher.TryGetComponent<MenuRepositoryComponent>(out var component)) component = Undo.AddComponent<MenuRepositoryComponent>(launcher);
            var repository = new MenuRepository(component);
            string error;
            try
            {
                var menu = repository.Load("");
                error = change(menu);
                if (error != null) return error;
                repository.Save("", menu, "リグボード: " + label);
                // FaceEmo の画面が開いていれば、そちらにも出す（古い中身で上書きされないように）
                foreach (var window in Resources.FindObjectsOfTypeAll<MainWindow>()) window.UpdateMenu(menu, true);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return "FaceEmo の設定を変えられませんでした。Console に詳しい内容を出しました";
            }
            EditorSceneManager.MarkSceneDirty(launcher.scene);
            return null;
        }

        private static bool HasRoom(GameObject launcher, FaceMenu menu) => AV3Utility.GetActualRegisteredListFreeSpace(menu, launcher.GetComponent<FaceEmoLauncherComponent>().AV3Setting) > 0;

        private const string Full = "FaceEmo のメニューがいっぱいです。使わないパターンを切ってください";

        public static string SetOn(GameObject launcher, string id, bool on) => Edit(launcher, "FaceEmo のパターンの入切", menu =>
        {
            if (on && !HasRoom(launcher, menu)) return Full;
            menu.MoveMenuItem(new[] { id }, on ? FaceMenu.RegisteredId : FaceMenu.UnregisteredId);
            return null;
        });

        /// <summary>一番上の階層での順番を変える</summary>
        public static string Move(GameObject launcher, string id, int step) => Edit(launcher, "FaceEmo のパターンの順番", menu =>
        {
            var order = menu.Registered.Order.ToList();
            var to = order.IndexOf(id) + step;
            if (!order.Contains(id) || to < 0 || to >= order.Count) return null;
            menu.MoveMenuItem(new[] { id }, FaceMenu.RegisteredId, step > 0 ? to + 1 : to);
            return null;
        });

        public static string SetDefault(GameObject launcher, string id) => Edit(launcher, "FaceEmo の最初のパターン", menu =>
        {
            menu.SetDefaultSelection(id);
            return null;
        });

        public static string SetClip(GameObject launcher, string id, int branch, AnimationClip clip) => Edit(launcher, "FaceEmo の表情", menu =>
        {
            menu.SetAnimation(AnimationOf(clip), id, branch, BranchAnimationType.Base);
            return null;
        });

        public static string SetTracking(GameObject launcher, string id, int branch, bool blink, bool talk) => Edit(launcher, "FaceEmo のまばたき・口パク", menu =>
        {
            menu.ModifyBranchProperties(id, branch, blinkEnabled: blink, mouthTrackingControl: talk ? MouthTrackingControl.Tracking : MouthTrackingControl.Animation);
            return null;
        });

        public static string MoveBranch(GameObject launcher, string id, int branch, int to) => Edit(launcher, "FaceEmo の表情の順番", menu =>
        {
            menu.ChangeBranchOrder(id, branch, to);
            return null;
        });

        public static string RemoveBranch(GameObject launcher, string id, int branch) => Edit(launcher, "FaceEmo の表情を外す", menu =>
        {
            menu.RemoveBranch(id, branch);
            return null;
        });

        private static FaceAnimation AnimationOf(AnimationClip clip) => new FaceAnimation(clip == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip)));

        /// <summary>
        /// リグボードの表情を書き込む。手の形と条件はパターン 1 つに、メニューの表情は 1 つずつのパターンにする。
        /// 割り当てのない手の形では今までの表情が出るように、元の最初のパターン（usual）の中身を後ろに続ける。
        /// 使う表情がなければ、専用のグループを外して元に戻す
        /// </summary>
        public static string WriteFaces(GameObject launcher, List<RigBoardFace> faces, List<RigBoardCondition> conditions, ref string usual)
        {
            var from = usual;
            var error = Edit(launcher, "表情を FaceEmo に反映", menu =>
            {
                bool had = menu.ContainsGroup(GroupId), hadHands = menu.ContainsMode(HandsId);
                var selected = menu.DefaultSelection;
                bool Usable(string id) => menu.ContainsMode(id) && !id.StartsWith(GroupId + "/");
                if (!hadHands && Usable(selected)) from = selected;
                if (!Usable(from)) from = Modes(menu, menu.Registered).FirstOrDefault(Usable);
                var hands = Hands(faces, conditions);

                if (faces.Count == 0)
                {
                    if (had) menu.RemoveMenuItem(GroupId);
                    if (from != null) menu.SetDefaultSelection(from);
                    return null;
                }
                if (!had)
                {
                    if (!HasRoom(launcher, menu)) return Full;
                    menu.AddGroup(FaceMenu.RegisteredId, GroupId);
                    menu.ModifyGroupProperties(GroupId, RigBoardFaceRig.HolderName);
                }
                foreach (var id in menu.GetGroup(GroupId).Order.ToList()) menu.RemoveMenuItem(id);

                // まばたきを FaceEmo が受け持っていないときは、目の動きごと止める
                var eyes = launcher.GetComponent<FaceEmoLauncherComponent>().AV3Setting.ReplaceBlink ? EyeTrackingControl.Tracking : EyeTrackingControl.Animation;
                if (hands.Count > 0)
                {
                    menu.AddMode(GroupId, HandsId);
                    menu.ModifyModeProperties(HandsId, displayName: "手の形");
                    foreach (var (face, when) in hands)
                    {
                        menu.AddBranch(HandsId, when);
                        var i = menu.GetMode(HandsId).Branches.Count - 1;
                        menu.ModifyBranchProperties(HandsId, i, face.HoldBlink ? eyes : EyeTrackingControl.Tracking, face.HoldMouth ? MouthTrackingControl.Animation : MouthTrackingControl.Tracking, !face.HoldBlink, !face.HoldMouth);
                        menu.SetAnimation(AnimationOf(face.Clip), HandsId, i, BranchAnimationType.Base);
                    }
                    if (from != null)
                    {
                        var m = menu.GetMode(from);
                        menu.ModifyModeProperties(HandsId, m.ChangeDefaultFace, null, false, m.EyeTrackingControl, m.MouthTrackingControl, m.BlinkEnabled, m.MouthMorphCancelerEnabled);
                        if (m.Animation != null) menu.SetAnimation(m.Animation, HandsId);
                        for (int i = 0; i < m.Branches.Count; i++) menu.CopyBranch(from, i, HandsId);
                    }
                }

                // メニューの 1 階層は 8 個まで。入りきらない分は「つづき」に入れる
                var shown = faces.Where(f => f.InMenu).ToList();
                var place = GroupId;
                for (int i = 0; i < shown.Count; i++)
                {
                    if (menu.GetGroup(place).FreeSpace == 1 && i < shown.Count - 1)
                    {
                        place = menu.AddGroup(place, GroupId + "/more/" + i);
                        menu.ModifyGroupProperties(place, "つづき");
                    }
                    var face = shown[i];
                    var id = menu.AddMode(place, FaceIdHead + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(face)));
                    menu.ModifyModeProperties(id, true, face.name, false, face.HoldBlink ? eyes : EyeTrackingControl.Tracking, face.HoldMouth ? MouthTrackingControl.Animation : MouthTrackingControl.Tracking, !face.HoldBlink, !face.HoldMouth);
                    menu.SetAnimation(AnimationOf(face.Clip), id);
                }

                // 手の形のパターンは最初から使う。FaceEmo はメニューを切ると一番上のパターンに戻るので、一番上に置く
                var on = menu.Registered.Order.Contains(GroupId);
                if (hands.Count > 0 && !hadHands)
                {
                    menu.SetDefaultSelection(HandsId);
                    if (on) menu.MoveMenuItem(new[] { GroupId }, FaceMenu.RegisteredId, 0);
                }
                else if (hands.Count == 0 && hadHands)
                {
                    if (on) menu.MoveMenuItem(new[] { GroupId }, FaceMenu.RegisteredId);
                    if (from != null) menu.SetDefaultSelection(from);
                }
                else menu.SetDefaultSelection(menu.ContainsMode(selected) ? selected : from ?? HandsId);
                return null;
            });
            if (error == null) usual = from;
            return error;
        }

        private static IEnumerable<string> Modes(FaceMenu menu, IMenuItemList list) =>
            list.Order.SelectMany(id => list.GetType(id) == MenuItemType.Mode ? new[] { id } : Modes(menu, list.GetGroup(id)));

        /// <summary>手の形で出す表情。FaceEmo は上にあるものほど優先なので、条件（上から）→ 左手 → 右手 の順に並べる</summary>
        private static List<(RigBoardFace Face, Condition[] When)> Hands(List<RigBoardFace> faces, List<RigBoardCondition> conditions)
        {
            var list = new List<(RigBoardFace, Condition[])>();
            Condition Is(bool left, int gesture, bool not) => new Condition(left ? Hand.Left : Hand.Right, (HandGesture)gesture, not ? ComparisonOperator.NotEqual : ComparisonOperator.Equals);
            // FaceEmo の条件は「かつ」だけなので、「どれか」は分けて並べ、「どれでもない」は 1 つに重ねる
            List<Condition[]> Side(bool left, int mask, bool not)
            {
                var gestures = Enumerable.Range(1, 7).Where(g => (mask & 1 << g) != 0).ToList();
                return not ? new List<Condition[]> { gestures.Select(g => Is(left, g, true)).ToArray() } : gestures.Select(g => new[] { Is(left, g, false) }).ToList();
            }
            foreach (var c in conditions)
                foreach (var l in Side(true, c.Left, c.LeftNot))
                    foreach (var r in Side(false, c.Right, c.RightNot)) list.Add((c.Face, l.Concat(r).ToArray()));
            foreach (var left in new[] { true, false })
                for (int g = 1; g <= 7; g++)
                {
                    var face = faces.Find(f => ((left ? f.Left : f.Right) & 1 << g) != 0);
                    if (face != null) list.Add((face, new[] { Is(left, g, false) }));
                }
            return list;
        }

        // ---------------------------------------------------------------------
        // アバターへの適用
        // ---------------------------------------------------------------------

        /// <summary>FaceEmo の「アバターに適用」と同じことをする</summary>
        public static string Apply(GameObject launcher)
        {
            var avatar = launcher.GetComponent<FaceEmoLauncherComponent>().AV3Setting.TargetAvatar;
            if (avatar == null) return "FaceEmo の設定に、対象のアバターがありません";
            var used = new List<IDisposable>();
            try
            {
                var container = new FaceEmoInstaller(launcher).Container;
                var menu = container.Resolve<IMenuRepository>().Load("");
                if (menu.Registered.Order.Count == 0)
                {
                    // 使うパターンが 1 つもなければ、アバターの部品を外す
                    var old = avatar.transform.Find(AV3Constants.MARootObjectName);
                    if (old != null) Undo.DestroyObjectImmediate(old.gameObject);
                    return null;
                }
                used.Add(container.Resolve<ModeNameProvider>());
                used.Add(container.Resolve<ExMenuThumbnailDrawer>());
                var backupper = container.Resolve<IBackupper>();
                used.Add(backupper);
                var generator = container.Resolve<IFxGenerator>();
                var prefabs = generator.GetParentPrefabPathOfMARootObjects();
                if (prefabs.Count > 0 && !EditorUtility.DisplayDialog("FaceEmo をアバターに適用", "FaceEmo の部品がプレハブの中にあります。次のプレハブのファイルを書き換えます。\n\n" + string.Join("\n", prefabs), "書き換える", "やめる", DialogOptOutDecisionType.ForThisSession, "RigBoard.FaceEmoPrefab")) return "やめました";
                generator.Generate(menu, prefabs);
                backupper.SetName(launcher.name);
                backupper.AutoBackup();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return "FaceEmo をアバターに適用できませんでした。Console に詳しい内容を出しました";
            }
            finally
            {
                foreach (var d in used) d.Dispose();
            }
            EditorSceneManager.MarkSceneDirty(launcher.scene);
            return null;
        }

        /// <summary>FaceEmo を使い始める。FaceEmo の取り込みで、アバターに元からある表情もパターンにする</summary>
        public static string Start(VRCAvatarDescriptor avatar)
        {
            GameObject launcher = null;
            try
            {
                var selected = Selection.objects;
                launcher = FaceEmoLauncher.CreateCommand();
                Selection.objects = selected;
                var container = new FaceEmoInstaller(launcher).Container;
                var setting = launcher.GetComponent<FaceEmoLauncherComponent>().AV3Setting;
                setting.TargetAvatar = avatar;
                var repository = container.Resolve<IMenuRepository>();
                var menu = repository.Load("");
                var importer = new ExpressionImporter(menu, setting, ImportUtility.GetNewAssetDir(), container.Resolve<IReadOnlyLocalizationSetting>());
                importer.ForceBlinkDisable = importer.ImportOptionalClips(avatar).blink != null;
                importer.ImportExpressionPatterns(avatar);
                new ContactSettingImporter(setting).Import(avatar);
                setting.AddParameterPrefix = FxParameterChecker.CheckPrefixNeeds(avatar);
                if (menu.DefaultSelection == null) menu.SetDefaultSelection(Modes(menu, menu.Registered).FirstOrDefault());
                repository.Save("", menu, "リグボード: FaceEmo を使い始める");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (launcher != null) UnityEngine.Object.DestroyImmediate(launcher);
                return "FaceEmo を始められませんでした。Console に詳しい内容を出しました";
            }
            EditorSceneManager.MarkSceneDirty(launcher.scene);
            return null;
        }
#else
        // FaceEmo が入っていない（または、確かめていない版の）とき
        public const bool CanEdit = false;
        private const string None = "この版の FaceEmo には対応していません";
        public static List<FaceEmoPattern> Read(GameObject launcher) => new List<FaceEmoPattern>();
        public static bool Applied(GameObject launcher) => true;
        public static bool HasOurs(GameObject launcher) => false;
        public static string SetOn(GameObject launcher, string id, bool on) => None;
        public static string Move(GameObject launcher, string id, int step) => None;
        public static string SetDefault(GameObject launcher, string id) => None;
        public static string SetClip(GameObject launcher, string id, int branch, AnimationClip clip) => None;
        public static string SetTracking(GameObject launcher, string id, int branch, bool blink, bool talk) => None;
        public static string MoveBranch(GameObject launcher, string id, int branch, int to) => None;
        public static string RemoveBranch(GameObject launcher, string id, int branch) => None;
        public static string WriteFaces(GameObject launcher, List<RigBoardFace> faces, List<RigBoardCondition> conditions, ref string usual) => None;
        public static string Apply(GameObject launcher) => None;
        public static string Start(VRCAvatarDescriptor avatar) => None;
#endif
    }
}
