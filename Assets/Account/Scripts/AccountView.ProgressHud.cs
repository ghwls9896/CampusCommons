using CampusCommons.GrandLibrary;
using CampusCommons.Webcam;
using UnityEngine;

namespace CampusCommons.Account
{
    public sealed partial class AccountView
    {
        // Cumulative XP at entry to each level, from private.xp_thresholds().
        static readonly int[] LevelStartXp = { 0, 45, 105, 190, 300, 450, 650, 900, 1180, 1500, 1900, 2350, 2850, 3450, 4200 };
        const float HudWidth = 232, HudHeight = 66;
        GUIStyle hudLevel, hudXp, hudWallet;
        int hudLastLevel;
        long hudLastCoins = -1, hudLastXp = -1, hudLastGoal = -1;
        readonly GUIContent hudLevelText = new GUIContent(), hudXpText = new GUIContent(), hudWalletText = new GUIContent();
        float hudFill, coinTextWidth;

        bool SeatedInLiarRoom()
        {
            if (!localPlayer || localPlayer.currentSpace != Portal.Space.Mafia) return false;
            if (!liarRoom) liarRoom = FindAnyObjectByType<LiarGame.LiarGameMafiaRoom>();
            return liarRoom && liarRoom.IsSeated;
        }

        void DrawProgressHud()
        {
            var session = gate.Session;
            var profile = session?.Profile;
            if (Event.current.type != EventType.Repaint || !gate.Ready || session == null ||
                !session.IsAuthenticated || profile == null || profile.user_id != session.UserId) return;

            if (SeatedInLiarRoom()) return;

            if (hudLevel == null)
            {
                hudLevel = Face(label.font, 18, Cream, FontStyle.Bold);
                hudWallet = Face(label.font, 13, Gold, FontStyle.Bold);
                hudXp = Face(label.font, 12, Muted);
            }
            UpdateProgressText(profile);
            var seat = LobbyStudyWebcam.Instance;
            var rect = ProgressBounds(Screen.width, Screen.height, Screen.safeArea, seat && seat.ShowsSeatHud,
                localPlayer && localPlayer.currentSpace == Portal.Space.Escape);
            if (localPlayer && localPlayer.TryGetComponent(out LibraryInventoryUI inventory) &&
                inventory.OwnsInput && rect.Overlaps(LibraryInventoryUI.PanelBounds(Screen.width, Screen.height, out _, out _)))
                return;
            float scale = rect.width / HudWidth;
            var matrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3(rect.x, rect.y, 0), Quaternion.identity, Vector3.one * scale);
            try
            {
                Rounded(0, 0, HudWidth, HudHeight, new Color(.39f, .48f, .43f, .92f), 9);
                Rounded(1, 1, HudWidth - 2, HudHeight - 2, new Color(.047f, .11f, .11f, .98f), 8);
                GUI.Label(new Rect(13, 4, 72, 28), hudLevelText, hudLevel);

                float coinX = HudWidth - 14 - coinTextWidth - 20;
                Rounded(coinX, 12, 14, 14, Gold, 7);
                Rounded(coinX + 2, 14, 10, 10, new Color(.57f, .37f, .14f), 5);
                Rounded(coinX + 6, 16, 2, 6, Cream, 1);
                GUI.Label(new Rect(coinX + 20, 5, coinTextWidth + 2, 26), hudWalletText, hudWallet);

                GUI.Label(new Rect(14, 30, HudWidth - 28, 20), hudXpText, hudXp);
                const float trackWidth = HudWidth - 28;
                Rounded(14, 52, trackWidth, 5, new Color(.21f, .30f, .29f), 2.5f);
                if (hudFill > 0)
                    Rounded(14, 52, trackWidth * hudFill, 5, new Color(.46f, .85f, .72f), 2.5f);
            }
            finally { GUI.matrix = matrix; }
        }

        void UpdateProgressText(AccountProfile profile)
        {
            if (hudLastLevel != profile.level || hudLastXp != profile.total_xp || hudLastGoal != profile.next_level_total_xp)
            {
                hudLastLevel = profile.level;
                hudLastXp = profile.total_xp;
                hudLastGoal = profile.next_level_total_xp;
                hudLevelText.text = $"Lv. {profile.level}";
                if (profile.level == LevelStartXp.Length)
                {
                    hudXpText.text = $"{profile.total_xp:N0} XP   ·   MAX";
                    hudFill = 1;
                }
                else
                {
                    int start = LevelStartXp[profile.level - 1];
                    long earned = profile.total_xp - start;
                    long goal = profile.next_level_total_xp > start ? profile.next_level_total_xp : LevelStartXp[profile.level];
                    long span = goal - start;
                    hudXpText.text = $"{earned:N0} / {span:N0} XP";
                    hudFill = span > 0 ? Mathf.Clamp01((float)earned / span) : 0;
                }
            }

            if (hudLastCoins == profile.coins) return;
            hudLastCoins = profile.coins;
            hudWalletText.text = $"{profile.coins:N0} 코인";
            hudWallet.fontSize = 13;
            coinTextWidth = hudWallet.CalcSize(hudWalletText).x;
            // Keep the full bigint amount readable alongside the level.
            if (coinTextWidth > 135)
            {
                hudWallet.fontSize = Mathf.FloorToInt(13 * 135 / coinTextWidth);
                coinTextWidth = hudWallet.CalcSize(hudWalletText).x;
            }
        }

        static Rect ProgressBounds(float width, float height, Rect safe, bool studySeat, bool escape)
        {
            if (safe.width <= 0 || safe.height <= 0) safe = new Rect(0, 0, width, height);
            float scale = Mathf.Clamp(Mathf.Min(width / 1100f, height / 700f), .85f, 1.4f);
            scale = Mathf.Min(scale, safe.width / (HudWidth + 28), safe.height / (HudHeight + 28));
            float gap = 14 * scale;
            float x = safe.xMin + gap;
            float bottom = height - safe.yMin - gap;
            if (studySeat)
            {
                // The seat preview and its two buttons occupy the lower right.
                float previewWidth = Mathf.Min(288, width - 24);
                if (x + HudWidth * scale + gap > width - 12 - previewWidth)
                    bottom = Mathf.Min(bottom, height - 56 - Mathf.Min(previewWidth * 9 / 16, height * .35f) - gap);
            }
            if (escape)
            {
                // The stamina panel starts at y=645 in EscapeGame's 1280x720 viewport.
                float roomScale = Mathf.Min(width / 1280, height / 720);
                float staminaTop = (height - 720 * roomScale) * .5f + 645 * roomScale;
                bottom = Mathf.Min(bottom, staminaTop - gap);
            }
            float top = Mathf.Max(height - safe.yMax + gap, bottom - HudHeight * scale);
            return new Rect(x, top, HudWidth * scale, HudHeight * scale);
        }

        static void Rounded(float x, float y, float width, float height, Color color, float radius)
        {
            GUI.DrawTexture(new Rect(x, y, width, height), Texture2D.whiteTexture, ScaleMode.StretchToFill,
                true, 0, color, 0, radius);
        }
    }
}
