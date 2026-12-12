using System;
using System.Threading.Tasks;
using CampusCommons.Account;
using UnityEngine;

namespace CampusCommons.TeamProgression
{
    [System.Flags]
    internal enum LevelReward
    {
        Aura = 1, Cuffs = 2, CyanDust = 4, Trail = 8, Crystals = 16, Cape = 32,
        Emblem = 64, Sigils = 128, GoldDust = 256, SmallWings = 512, FinalWings = 1024
    }

    /// <summary>
    /// Lv.5-15 cosmetics are owned according to the authenticated, server-read level.
    /// Each level grants exactly one distinct inventory entry. Nothing auto-equips.
    /// Equipment changes use the signed-in account and the server profile version.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class CosmeticEquipmentState : MonoBehaviour
    {
        public const int FirstRewardLevel = 5;
        public const int LastRewardLevel = 15;
        public const int RewardCount = LastRewardLevel - FirstRewardLevel + 1; // 11

        public static CosmeticEquipmentState Instance { get; private set; }

        private string currentUserId;
        private int accountLevel;
        private Task pendingSave;
        private int equippedMask;
        private int editorPreviewMask;
        private bool editorPreviewActive;
        private int editorPreviewLevel;

        public string Feedback { get; private set; } =
            "아이템을 마우스 오른쪽 버튼으로 클릭하면 장착/해제됩니다.";

        private static readonly string[] Names =
        {
            "푸른 마법진", "마력 팔찌", "청록 파티클", "이동 잔광",
            "부유 수정", "마스코트 망토", "문양 발광", "별빛 문양",
            "금빛 파티클", "작은 날개", "최종 날개"
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Instance == null)
            {
                new GameObject("Campus cosmetic equipment")
                    .AddComponent<CosmeticEquipmentState>();
            }
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);
        }

        private void Update()
        {
            SyncAccount();
        }

        private static bool ValidReward(int level)
        {
            return level >= FirstRewardLevel && level <= LastRewardLevel;
        }

        internal static int RewardBit(int level)
        {
            return 1 << (level - FirstRewardLevel);
        }

        public static string RewardName(int level)
        {
            return ValidReward(level) ? Names[level - FirstRewardLevel] : "";
        }

        private void ClearSession()
        {
            currentUserId = null;
            pendingSave = null;
            accountLevel = 0;
            equippedMask = 0;
            editorPreviewMask = 0;
            editorPreviewActive = false;
            editorPreviewLevel = 0;
        }

        private void SyncAccount()
        {
            AccountGate gate = AccountGate.Instance;
            AccountLevelUnlocks unlocks = AccountLevelUnlocks.Instance;

            if (gate == null || !gate.Ready || gate.Session == null ||
                !gate.Session.IsAuthenticated || unlocks == null ||
                !unlocks.IsReady || string.IsNullOrEmpty(unlocks.CurrentUserId) ||
                unlocks.CurrentUserId != gate.Session.UserId)
            {
                if (currentUserId != null)
                    ClearSession();
                return;
            }

            if (currentUserId != unlocks.CurrentUserId)
            {
                currentUserId = unlocks.CurrentUserId;
                accountLevel = 0; // Do not compare levels across different accounts.
                pendingSave = null;
                editorPreviewMask = 0;
                editorPreviewActive = false;
                Feedback = "레벨 보상을 확인한 후 우클릭하여 장착하세요.";
            }

            equippedMask = gate.Session.Profile.equipped_mask;
            int latestLevel = Mathf.Clamp(unlocks.CurrentLevel, 1, 15);
            if (accountLevel > 0 && latestLevel > accountLevel)
            {
                int oldCount = Mathf.Clamp(accountLevel - FirstRewardLevel + 1, 0, RewardCount);
                int newCount = Mathf.Clamp(latestLevel - FirstRewardLevel + 1, 0, RewardCount);
                int added = newCount - oldCount;
                if (added == 1)
                    Feedback = "새 보상: Lv." + latestLevel + " " +
                        RewardName(latestLevel) + " (우클릭하여 장착)";
                else if (added > 1)
                    Feedback = "새 레벨 보상 " + added + "개가 인벤토리에 추가되었습니다.";
            }
            accountLevel = latestLevel;

            bool wantsPreview = false;
            int requestedPreviewLevel = accountLevel;
#if UNITY_EDITOR
            LevelCosmeticVisuals visuals = LevelCosmeticVisuals.Instance;
            if (visuals != null && visuals.previewInEditor)
            {
                wantsPreview = true;
                requestedPreviewLevel = Mathf.Clamp(visuals.previewLevel, 1, 15);
            }
#endif
            if (wantsPreview && !editorPreviewActive)
            {
                editorPreviewMask = equippedMask;
                Feedback = "에디터 미리보기: 장착 상태는 계정에 저장되지 않습니다.";
            }
            else if (!wantsPreview && editorPreviewActive)
            {
                Feedback = "실제 계정의 장착 상태로 돌아왔습니다.";
            }

            editorPreviewActive = wantsPreview;
            editorPreviewLevel = requestedPreviewLevel;
        }

        public int AvailableLevel
        {
            get
            {
                SyncAccount();
                if (currentUserId == null) return 0;
                return editorPreviewActive ? editorPreviewLevel : accountLevel;
            }
        }

        internal int FinaleRewards
        {
            get
            {
                SyncAccount();
                int unlocked = (1 << Mathf.Clamp(accountLevel - 4, 0, RewardCount)) - 1;
                return currentUserId == null ? 0 : equippedMask & unlocked;
            }
        }

        internal LevelReward VisibleRewards
        {
            get
            {
                int unlocked = (1 << Mathf.Clamp(AvailableLevel - FirstRewardLevel + 1, 0, RewardCount)) - 1;
                return (LevelReward)((editorPreviewActive ? editorPreviewMask : equippedMask) & unlocked);
            }
        }

        public bool IsEditorPreview
        {
            get { SyncAccount(); return editorPreviewActive; }
        }

        public bool OwnsReward(int rewardLevel)
        {
            return ValidReward(rewardLevel) && AvailableLevel >= rewardLevel;
        }

        public int OwnedCount
        {
            get { return Mathf.Clamp(AvailableLevel - FirstRewardLevel + 1, 0, RewardCount); }
        }

        public bool Equipped(int rewardLevel)
        {
            if (!OwnsReward(rewardLevel)) return false;
            int mask = editorPreviewActive ? editorPreviewMask : equippedMask;
            return (mask & RewardBit(rewardLevel)) != 0;
        }

        public static bool IsEquipped(int rewardLevel)
        {
            return Instance != null && Instance.Equipped(rewardLevel);
        }

        public bool ToggleReward(int rewardLevel)
        {
            if (!OwnsReward(rewardLevel))
            {
                Feedback = "아직 해금되지 않은 아이템입니다.";
                return false;
            }

            int mask = editorPreviewActive ? editorPreviewMask : equippedMask;
            int bit = RewardBit(rewardLevel);
            bool willEquip = (mask & bit) == 0;

            // Lv.11 is a decoration attached to the Lv.10 cape itself.
            if (willEquip && rewardLevel == 11 && (mask & RewardBit(10)) == 0)
            {
                Feedback = "Lv.10 마스코트 망토를 먼저 장착하세요.";
                return false;
            }

            if (!editorPreviewActive)
            {
                if (pendingSave != null && !pendingSave.IsCompleted) return false;
                var session = AccountGate.Instance.Session;
                Feedback = "장착 상태 저장 중…";
                pendingSave = SaveAsync(session, rewardLevel, willEquip);
                return true;
            }

            if (willEquip)
            {
                mask |= bit;
                // Only one pair of wings should be visible at once.
                if (rewardLevel == 15) mask &= ~RewardBit(14);
                if (rewardLevel == 14) mask &= ~RewardBit(15);
            }
            else
            {
                mask &= ~bit;
                // Removing the cape also removes its glowing embroidery.
                if (rewardLevel == 10) mask &= ~RewardBit(11);
            }

            editorPreviewMask = mask;

            Feedback = "Lv." + rewardLevel + " " + RewardName(rewardLevel) +
                (willEquip ? " 장착 완료" : " 장착 해제");
            return true;
        }

        private async Task SaveAsync(AccountSession session, int level, bool equipped)
        {
            var owner = session.UserId;
            string feedback;
            try
            {
                await session.EquipRewardAsync(level, equipped, session.Profile.equipment_version);
                feedback = RewardName(level) + (equipped ? " 장착 완료" : " 장착 해제");
            }
            catch (OperationCanceledException) { return; }
            catch (AccountException)
            {
                // A concurrent edit or lost response requires a fresh version before retrying.
                if (session.UserId != owner || !session.IsAuthenticated) return;
                try
                {
                    await session.ReadProfileAsync();
                    feedback = "계정의 최신 장착 상태를 불러왔습니다. 변경하려면 다시 우클릭하세요.";
                }
                catch (OperationCanceledException) { return; }
                catch (AccountException) { feedback = "장착 상태를 확인할 수 없습니다. 연결 후 다시 시도하세요."; }
            }
            if (this && AccountGate.Instance && AccountGate.Instance.Session == session && session.UserId == owner)
            {
                SyncAccount();
                Feedback = feedback;
            }
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }
    }
}
