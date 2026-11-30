#if UNITY_EDITOR
using System;
using System.Reflection;
using System.Text;
using CampusCommons.GrandLibrary;
using CampusCommons.Multiplayer;
using UnityEditor;
using UnityEngine;
#if CAMPUS_SUNBOX_AVATAR
using Sunbox.Avatars;
#endif

/// <summary>
/// Editor-only, read-only diagnostic for PR #33. Does not touch shared lobby files,
/// account data, network messages, PlayerPrefs, or avatar state.
/// </summary>
public static class CC33LobbyAppearanceProbe
{
    private static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static object ReadField(object target, string field)
    {
        if (target == null) return null;
        return target.GetType().GetField(field, Flags)?.GetValue(target);
    }

    [MenuItem("CampusCommons/Diagnostics/Check Avatar Sync (CC33)")]
    public static void Check()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning("[CC-33/SYNC] Run both Unity Editors in Play mode and log in first.");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine("[CC-33/SYNC] Read-only lobby avatar sync diagnosis");
        var lobby = UnityEngine.Object.FindAnyObjectByType<LibraryLobby>();
        if (!lobby)
        {
            Debug.LogWarning("[CC-33/SYNC] LibraryLobby component not found.");
            return;
        }
        var channel = ReadField(lobby, "connection");
        if (channel == null)
        {
            sb.AppendLine("channel=DISCONNECTED (log in and wait for lobby connection)");
        }
        else
        {
            var prop = channel.GetType().GetProperty("SupportsAppearance", Flags);
            sb.AppendLine("server_supports_appearance=" + (prop != null ? prop.GetValue(channel, null).ToString() : "UNKNOWN"));
            var sent = ReadField(channel, "lastAppearance") as LobbyAppearance;
            sb.AppendLine("last_sent_appearance=" + (sent == null ? "NONE" : "present"));
            if (sent != null) PrintAppearance(sb, "last_sent", sent);
        }

        var peers = ReadField(lobby, "roster") as Array;
        sb.AppendLine("server_roster=" + (peers == null ? "NONE" : peers.Length.ToString()));
        if (peers != null)
        {
            int n = 0;
            foreach (var peer in peers)
            {
                if (peer == null) continue;
                var appearance = ReadField(peer, "appearance") as LobbyAppearance;
                sb.AppendLine("peer[" + n + "].appearance=" + (appearance == null ? "NONE" : "present"));
                if (appearance != null) PrintAppearance(sb, "peer[" + n + "]", appearance);
                n++;
            }
        }

#if CAMPUS_SUNBOX_AVATAR
        var player = UnityEngine.Object.FindAnyObjectByType<Player>();
        var avatar = player ? player.GetComponentInChildren<AvatarCustomization>(true) : null;
        if (avatar == null)
        {
            sb.AppendLine("local_sunbox=NOT_FOUND");
        }
        else
        {
            sb.AppendLine("local_sunbox=FOUND");
            sb.AppendLine("local_top=" + ItemName(avatar, SlotType.Top));
            sb.AppendLine("local_bottom=" + ItemName(avatar, SlotType.Bottom));
            sb.AppendLine("local_shoes=" + ItemName(avatar, SlotType.Shoes));
        }
#else
        sb.AppendLine("sunbox_define=OFF (CAMPUS_SUNBOX_AVATAR not defined)");
#endif
        sb.AppendLine("No accounts, tokens or remote peer identifiers were printed.");
        Debug.Log(sb.ToString());
    }

#if CAMPUS_SUNBOX_AVATAR
    private static string ItemName(AvatarCustomization avatar, SlotType slot)
    {
        var item = avatar.GetClothingItemFromSlot(slot);
        return item != null && !item.IsEmpty ? item.Name : "NONE";
    }
#endif

    private static void PrintAppearance(StringBuilder sb, string label, LobbyAppearance look)
    {
        int itemCount = look.items == null ? -1 : look.items.Length;
        int colorCount = look.colors == null ? -1 : look.colors.Length;
        sb.AppendLine(label + ".body=" + look.body + ", items_length=" + itemCount + ", colors_length=" + colorCount);
        if (look.items != null)
        {
            string[] slots = { "top", "bottom", "shoes", "glasses", "hat" };
            for (int i = 0; i < look.items.Length && i < slots.Length; i++)
                sb.AppendLine(label + "." + slots[i] + "=" + (string.IsNullOrEmpty(look.items[i]) ? "EMPTY" : look.items[i]));
        }
    }
}
#endif
