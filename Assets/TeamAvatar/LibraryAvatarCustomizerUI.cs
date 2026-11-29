#if CAMPUS_SUNBOX_AVATAR

using System;
using System.Collections.Generic;
using CampusCommons.Account;
using CampusCommons.Multiplayer;
using UnityEngine;
using Sunbox.Avatars;

namespace CampusCommons.GrandLibrary
{
    /// <summary>
    /// PR #33 + merged PR #59 integration.
    /// The account's campus_avatar_v1 (or its unsent pending copy) is authoritative.
    /// A first-setup screen is shown only after a signup completed in this client.
    /// Existing accounts without appearance metadata never get an unsolicited setup
    /// screen or an automatic write of the default avatar to their account.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class LibraryAvatarCustomizerUI : MonoBehaviour
    {
        private const string LegacyKeyPrefix = "CampusCommons.AvatarInitialLook.v1.";
        private const string FirstSetupPendingKeyPrefix = "CampusCommons.Avatar.FirstSetupPending.v1.";
        private const int LegacySaveVersion = 1;

        [Serializable]
        private sealed class LegacyAvatarLook
        {
            public int version = LegacySaveVersion;
            public int gender;
            public int skin;
            public int hairStyle;
            public int hairColor;
        }

        private AvatarCustomization avatar;
        private Vector2 scroll;
        private LobbyAvatarStyle style;
        private LobbyAppearance defaultAppearance, currentAppearance, pendingAppearance;
        private AccountSession appearanceSession;
        private string appearanceUser, appearanceKey;

        private bool firstSetupRequired;
        private bool signupFlowObserved;
        private bool deferFirstSetupSave;

        public bool IsOpen { get; private set; }

        public void Initialize(GameObject avatarVisual)
        {
            if (!avatarVisual)
            {
                Debug.LogWarning("[CampusCommons] AvatarVisual missing.");
                return;
            }
            avatar = avatarVisual.GetComponentInChildren<AvatarCustomization>(true);
            style = new LobbyAvatarStyle(avatarVisual.transform);
            if (!avatar)
                Debug.LogWarning("[CampusCommons] Sunbox AvatarCustomization missing.");
        }

        // Keep #59's C-key editing. Initial setup cannot be bypassed using C/ESC.
        public void Toggle()
        {
            if (!avatar || appearanceSession == null || !appearanceSession.IsAuthenticated)
                return;
            if (firstSetupRequired)
            {
                IsOpen = true;
                return;
            }
            IsOpen = !IsOpen;
        }

        public void Close()
        {
            if (!firstSetupRequired) IsOpen = false;
        }

        private void ObserveSignupFlow(AccountGate gate)
        {
            if (!gate) return;
            switch (gate.Page)
            {
                case AccountGate.Screen.SignupReceipt:
                    // This screen is reached only after SignupAsync succeeded.
                    signupFlowObserved = true;
                    break;
                case AccountGate.Screen.Login:
                case AccountGate.Screen.Start:
                case AccountGate.Screen.Signup:
                case AccountGate.Screen.RecoveryEmail:
                case AccountGate.Screen.RecoveryCode:
                case AccountGate.Screen.NewPassword:
                    // Prevent a signup attempt followed by a different user's login
                    // from being treated as a newly created account.
                    signupFlowObserved = false;
                    break;
            }
        }

        private void LateUpdate()
        {
            AccountGate gate = AccountGate.Instance;
            ObserveSignupFlow(gate);
            AccountSession session = gate != null && gate.Ready &&
                gate.Session != null && gate.Session.IsAuthenticated &&
                gate.Session.Profile != null &&
                gate.Session.Profile.user_id == gate.Session.UserId
                    ? gate.Session : null;

            if (session == null)
            {
                appearanceSession = null;
                appearanceUser = appearanceKey = null;
                currentAppearance = pendingAppearance = null;
                firstSetupRequired = false;
                IsOpen = false;
                return;
            }

            if (!avatar || style == null || avatar.AvatarReferences == null)
                return;

            defaultAppearance ??= style.Capture();
            if (defaultAppearance == null) return;

            if (appearanceSession != session || appearanceUser != session.UserId)
            {
                bool fromFreshSignup = signupFlowObserved;
                signupFlowObserved = false;
                RestoreAppearance(session, fromFreshSignup);
            }

            if (pendingAppearance != null &&
                pendingAppearance.Matches(session.SavedAvatarAppearance))
            {
                pendingAppearance = null;
                if (!string.IsNullOrEmpty(appearanceKey))
                    PlayerPrefs.DeleteKey(appearanceKey);
                // Once the cloud has confirmed this look, old local-only setup
                // preferences are no longer needed for this account.
                if (!string.IsNullOrEmpty(appearanceUser))
                    PlayerPrefs.DeleteKey(LegacyKeyPrefix + appearanceUser);
                PlayerPrefs.Save();
            }
        }

        private static string PendingKey(AccountSession session) =>
            "CampusCommons.Avatar.Pending.v1." + session.UserId;

        private static LobbyAppearance ReadPendingAppearance(string key)
        {
            string stored = PlayerPrefs.GetString(key);
            if (string.IsNullOrEmpty(stored)) return null;
            try { return JsonUtility.FromJson<LobbyAppearance>(stored); }
            catch (ArgumentException) { return null; }
        }

        private void RestoreAppearance(AccountSession session, bool freshSignup)
        {
            appearanceSession = session;
            appearanceUser = session.UserId;
            appearanceKey = PendingKey(session);
            pendingAppearance = ReadPendingAppearance(appearanceKey);
            string firstSetupKey = FirstSetupPendingKeyPrefix + session.UserId;
            bool unfinishedFirstSetup = PlayerPrefs.GetInt(firstSetupKey, 0) == 1;
            firstSetupRequired = false;
            IsOpen = false;

            // First reset the prior account's appearance; never let account A's
            // clothing/skin leak into account B, including during relogin.
            style.Apply(defaultAppearance);

            // #59 local unsent selection overrides the older cloud version.
            if (pendingAppearance != null && style.Apply(pendingAppearance))
            {
                if (!pendingAppearance.Matches(session.SavedAvatarAppearance))
                    session.QueueAvatarAppearance(pendingAppearance);
                currentAppearance = style.Capture();
                PlayerPrefs.DeleteKey(firstSetupKey);
                return;
            }

            pendingAppearance = null;

            // Existing account (even on a new PC): cloud metadata takes precedence.
            if (session.SavedAvatarAppearance != null &&
                style.Apply(session.SavedAvatarAppearance))
            {
                currentAppearance = style.Capture();
                PlayerPrefs.DeleteKey(firstSetupKey);
                return;
            }

            // Old #33 local-only completion can be migrated once, but ONLY if
            // there is no cloud appearance to overwrite.
            if (TryRestoreLegacyAppearance(session.UserId))
            {
                currentAppearance = style.Capture();
                PlayerPrefs.DeleteKey(firstSetupKey);
                SaveAppearance(true);
                return;
            }

            currentAppearance = style.Capture();

            // Metadata absent is not proof that this is a new user. Existing
            // accounts without cloud appearance should not be force-prompted.
            if (!freshSignup && !unfinishedFirstSetup) return;

            PlayerPrefs.SetInt(firstSetupKey, 1);
            PlayerPrefs.Save();
            ApplyStarterClothes(avatar.CurrentGender);
            currentAppearance = style.Capture();
            firstSetupRequired = true;
            IsOpen = true;
            scroll = Vector2.zero;
        }

        private bool TryRestoreLegacyAppearance(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            string data = PlayerPrefs.GetString(LegacyKeyPrefix + userId, "");
            if (string.IsNullOrEmpty(data)) return false;
            try
            {
                LegacyAvatarLook old = JsonUtility.FromJson<LegacyAvatarLook>(data);
                if (old == null || old.version != LegacySaveVersion) return false;
                // The #33 data stored only body/skin/hair. Preserve the prefab's
                // default clothing; do not erase saved clothes from #59.
                var gender = old.gender == 1
                    ? AvatarCustomization.AvatarGender.Female
                    : AvatarCustomization.AvatarGender.Male;
                ApplyStarterClothes(gender);
                LobbyAppearance look = style.Capture();
                if (look == null || !look.HasSlots) return false;
                look.body = old.gender == 1 ? 1 : 0;
                look.skin = old.skin;
                look.hair = old.hairStyle;
                look.hair_color = old.hairColor;
                return style.Apply(look);
            }
            catch (ArgumentException) { return false; }
        }

        private void SaveAppearance(bool force = false)
        {
            // Onboarding previews stay local until the user clicks Complete.
            if (deferFirstSetupSave && !force) return;
            if (appearanceSession == null || !appearanceSession.IsAuthenticated ||
                appearanceUser != appearanceSession.UserId ||
                string.IsNullOrEmpty(appearanceKey) || style == null) return;

            LobbyAppearance selected = style.Capture();
            if (selected == null || (!force && selected.Matches(currentAppearance)))
                return;

            currentAppearance = pendingAppearance = selected;
            PlayerPrefs.SetString(appearanceKey, JsonUtility.ToJson(selected));
            PlayerPrefs.Save();
            appearanceSession.QueueAvatarAppearance(selected);
        }

        private void FirstSetupEdit(Action edit)
        {
            if (!firstSetupRequired || edit == null) return;
            deferFirstSetupSave = true;
            try { edit(); }
            finally { deferFirstSetupSave = false; }
        }

        private void FinishFirstSetup()
        {
            if (!firstSetupRequired || appearanceSession == null ||
                !appearanceSession.IsAuthenticated) return;
            // Force persistence even if the player accepted the default look.
            SaveAppearance(true);
            PlayerPrefs.DeleteKey(FirstSetupPendingKeyPrefix + appearanceUser);
            PlayerPrefs.Save();
            firstSetupRequired = false;
            IsOpen = false;
        }

        private static int Wrap(int value, int count) =>
            count > 0 ? (value % count + count) % count : 0;

        private bool Compatible(ClothingItem item,
            AvatarCustomization.AvatarGender gender)
        {
            if (item == null || item.IsEmpty) return false;
            return gender == AvatarCustomization.AvatarGender.Male
                ? item.MaleMesh != null : item.FemaleMesh != null;
        }

        private List<ClothingItem> GetClothes(SlotType slot,
            AvatarCustomization.AvatarGender gender)
        {
            var result = new List<ClothingItem>();
            var references = avatar != null ? avatar.AvatarReferences : null;
            var items = references != null ? references.AvailableClothingItems : null;
            if (items == null) return result;
            foreach (var item in items)
                if (item != null && item.SlotType == slot && Compatible(item, gender))
                    result.Add(item);
            return result;
        }

        private ClothingItem SuitableClothing(SlotType slot, ClothingItem current,
            AvatarCustomization.AvatarGender gender)
        {
            if (Compatible(current, gender)) return current;
            var options = GetClothes(slot, gender);
            return options.Count > 0 ? options[0] : null;
        }

        private void ApplyStarterClothes(AvatarCustomization.AvatarGender gender)
        {
            if (!avatar || avatar.AvatarReferences == null) return;
            avatar.ClothingItemTop = SuitableClothing(SlotType.Top, avatar.ClothingItemTop, gender);
            avatar.ClothingItemBottom = SuitableClothing(SlotType.Bottom, avatar.ClothingItemBottom, gender);
            avatar.ClothingItemShoes = SuitableClothing(SlotType.Shoes, avatar.ClothingItemShoes, gender);
            avatar.ClothingItemHat = null;
            avatar.ClothingItemGlasses = null;
            avatar.UpdateCustomization();
        }

        // Keep method names/signatures used by the merged #59 editor test.
        private void ChangeGender(AvatarCustomization.AvatarGender gender)
        {
            if (avatar.CurrentGender == gender) return;
            avatar.ClothingItemTop = SuitableClothing(SlotType.Top, avatar.ClothingItemTop, gender);
            avatar.ClothingItemBottom = SuitableClothing(SlotType.Bottom, avatar.ClothingItemBottom, gender);
            avatar.ClothingItemShoes = SuitableClothing(SlotType.Shoes, avatar.ClothingItemShoes, gender);
            if (avatar.ClothingItemHat != null)
                avatar.ClothingItemHat = SuitableClothing(SlotType.Hat, avatar.ClothingItemHat, gender);
            if (avatar.ClothingItemGlasses != null)
                avatar.ClothingItemGlasses = SuitableClothing(SlotType.Glasses, avatar.ClothingItemGlasses, gender);
            avatar.SetGender(gender);
            SaveAppearance();
        }

        private void ChangeHair(int direction)
        {
            var hairs = avatar.AvatarReferences.HairItems;
            if (hairs == null || hairs.Length == 0) return;
            avatar.HairStyleIndex = Wrap(avatar.HairStyleIndex + direction, hairs.Length);
            avatar.HairMaterialIndex = 0;
            avatar.UpdateCustomization();
            SaveAppearance();
        }

        private void ChangeHairColor()
        {
            var hairs = avatar.AvatarReferences.HairItems;
            if (hairs == null || hairs.Length == 0) return;
            int index = Mathf.Clamp(avatar.HairStyleIndex, 0, hairs.Length - 1);
            var hair = hairs[index];
            if (hair == null || hair.Variations == null || hair.Variations.Length == 0) return;
            avatar.HairMaterialIndex = Wrap(avatar.HairMaterialIndex + 1, hair.Variations.Length);
            avatar.UpdateCustomization();
            SaveAppearance();
        }

        private void ChangeSkin()
        {
            var references = avatar.AvatarReferences;
            var materials = avatar.CurrentGender == AvatarCustomization.AvatarGender.Male
                ? references.MaleSkinMaterials : references.FemaleSkinMaterials;
            int count = materials != null ? materials.Length : 0;
            if (count == 0) return;
            avatar.SkinMaterialIndex = Wrap(avatar.SkinMaterialIndex + 1, count);
            avatar.UpdateCustomization();
            SaveAppearance();
        }

        private void ChangeClothing(SlotType slot, int direction)
        {
            var options = GetClothes(slot, avatar.CurrentGender);
            if (options.Count == 0) return;
            var current = avatar.GetClothingItemFromSlot(slot);
            int index = options.IndexOf(current);
            int next = index < 0 ? 0 : Wrap(index + direction, options.Count);
            avatar.AttachClothingItem(options[next], 0);
            SaveAppearance();
        }

        private void ChangeClothingColor(SlotType slot)
        {
            var item = avatar.GetClothingItemFromSlot(slot);
            if (item == null || item.Variations == null || item.Variations.Length == 0) return;
            int current = avatar.GetClothingItemVariationIndex(slot);
            int next = Wrap(current + 1, item.Variations.Length);
            avatar.SetClothingItemVariation(slot, next);
            SaveAppearance();
        }

        private void ClothingRow(string title, SlotType slot)
        {
            var item = avatar.GetClothingItemFromSlot(slot);
            GUILayout.Label(title + ": " + (item != null ? item.Name : "없음"));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("이전")) ChangeClothing(slot, -1);
            if (GUILayout.Button("다음")) ChangeClothing(slot, 1);
            if (GUILayout.Button("색상")) ChangeClothingColor(slot);
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
        }

        private void DrawFirstSetup()
        {
            GUILayout.Label("로비 입장을 환영합니다!");
            GUILayout.Label("몸체·피부·머리를 정한 뒤 '설정 완료'를 눌러 주세요.");
            GUILayout.Space(10);
            GUILayout.Label("몸체 선택");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("남성", GUILayout.Height(36)))
                FirstSetupEdit(() => ChangeGender(AvatarCustomization.AvatarGender.Male));
            if (GUILayout.Button("여성", GUILayout.Height(36)))
                FirstSetupEdit(() => ChangeGender(AvatarCustomization.AvatarGender.Female));
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            if (GUILayout.Button("피부색 변경", GUILayout.Height(34)))
                FirstSetupEdit(ChangeSkin);
            GUILayout.Space(10);
            GUILayout.Label("머리 선택");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("이전 헤어", GUILayout.Height(34)))
                FirstSetupEdit(() => ChangeHair(-1));
            if (GUILayout.Button("다음 헤어", GUILayout.Height(34)))
                FirstSetupEdit(() => ChangeHair(1));
            GUILayout.EndHorizontal();
            if (GUILayout.Button("머리색 변경", GUILayout.Height(34)))
                FirstSetupEdit(ChangeHairColor);
            GUILayout.Space(14);
            GUILayout.Label("기본 의상은 고정됩니다. 완료 후 C키로 다시 변경할 수 있습니다.");
            if (GUILayout.Button("설정 완료 · 로비 시작", GUILayout.Height(42)))
                FinishFirstSetup();
        }

        private void DrawExistingEditor()
        {
            if (GUILayout.Button("닫기")) Close();
            if (appearanceSession?.AvatarSaveFailed == true)
            {
                if (GUILayout.Button("외형 저장 다시 시도"))
                    _ = appearanceSession.FlushAvatarAppearanceAsync();
            }
            else if (appearanceSession?.AvatarSavePending == true)
                GUILayout.Label("외형 저장 중…");

            GUILayout.Label("몸체 선택");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("남성")) ChangeGender(AvatarCustomization.AvatarGender.Male);
            if (GUILayout.Button("여성")) ChangeGender(AvatarCustomization.AvatarGender.Female);
            GUILayout.EndHorizontal();
            if (GUILayout.Button("피부색 변경")) ChangeSkin();
            GUILayout.Space(10);
            GUILayout.Label("헤어스타일");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("이전 헤어")) ChangeHair(-1);
            if (GUILayout.Button("다음 헤어")) ChangeHair(1);
            GUILayout.EndHorizontal();
            if (GUILayout.Button("머리색 변경")) ChangeHairColor();
            GUILayout.Space(10);
            GUILayout.Label("의상");
            ClothingRow("상의", SlotType.Top);
            ClothingRow("하의", SlotType.Bottom);
            ClothingRow("신발", SlotType.Shoes);
            ClothingRow("안경", SlotType.Glasses);
            ClothingRow("모자", SlotType.Hat);
        }

        private void OnGUI()
        {
            if (!IsOpen || avatar == null || avatar.AvatarReferences == null)
                return;
            float width = Mathf.Min(firstSetupRequired ? 410f : 360f, Screen.width - 20f);
            float top = firstSetupRequired && Screen.height >= 580 ? 166f : 35f;
            Rect panel = new Rect(Mathf.Max(10f, Screen.width - width - 10f),
                top, width, Mathf.Max(160f, Screen.height - top - 15f));
            GUI.Box(panel, firstSetupRequired ? "최초 캐릭터 설정" : "캐릭터 커스터마이징");
            GUILayout.BeginArea(new Rect(panel.x + 10f, panel.y + 28f,
                panel.width - 20f, panel.height - 38f));
            scroll = GUILayout.BeginScrollView(scroll);
            if (firstSetupRequired) DrawFirstSetup();
            else DrawExistingEditor();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
#else
using UnityEngine;
namespace CampusCommons.GrandLibrary
{
    public class LibraryAvatarCustomizerUI : MonoBehaviour
    {
        public bool IsOpen => false;
        public void Initialize(GameObject avatar) { }
        public void Toggle() { }
        public void Close() { }
    }
}
#endif
