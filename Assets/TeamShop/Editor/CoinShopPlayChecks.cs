using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CampusCommons.Account;
using CampusCommons.GrandLibrary;
using CampusCommons.Multiplayer;
using CampusCommons.Webcam;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
#if CAMPUS_SUNBOX_AVATAR
using Sunbox.Avatars;
#endif

namespace CampusCommons.TeamShop.Editor
{
    // Runs the normal authenticated client and lobby components against a deterministic RPC fixture.
    public static class CoinShopPlayChecks
    {
        const string RunKey = "CC.CoinShopPlayChecks";
        const string First = "00000000-0000-4000-8000-000000000075";
        const string Second = "00000000-0000-4000-8000-000000000076";
        const string Fx = "fx:cyan_orbits";
        const string Shirt = "clothing:Top:Shirt";
        const string OldPrefs = "CampusCommons.StyleShop.TestGrant.v1.";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        internal sealed class Fixture : IAccountTransport
        {
            readonly HashSet<string> purchased = new HashSet<string>();
            readonly Dictionary<string, AvatarUserMetadata> looks = new Dictionary<string, AvatarUserMetadata>();
            public int balance = 145, debits, buys, effectMask, version, effectWrites, imports;
            public bool loseReceipt, rejectRead, unauthorized, wrongUser, importPending;
            public TaskCompletionSource<bool> hold;

            public async Task<T> SendAsync<T>(string method, string path, object body, string bearer, CancellationToken ct)
                where T : class
            {
                object reply = null;
                if (typeof(T) == typeof(AuthResponse))
                {
                    string user = ((Credentials)body).email.StartsWith("first") ? First : Second;
                    if (!looks.TryGetValue(user, out var metadata)) metadata = new AvatarUserMetadata {
                        campus_avatar_v1 = new LobbyAppearance {
                            items = new[] { "Shirt", "Pants", "Basketball Shoes", "", "" }, colors = new int[5]
                        }
                    };
                    reply = new AuthResponse { access_token = user, refresh_token = user, expires_at = 4000000000,
                        user = new AuthUser { id = user, email_confirmed_at = "date", user_metadata = metadata } };
                }
                else if (typeof(T) == typeof(AccountProfile))
                    reply = new AccountProfile { user_id = bearer, nickname = "상점 검사", level = 1,
                        coins = bearer == First ? balance : 0, shop_fx_mask = bearer == First ? effectMask : 0,
                        equipment_version = bearer == First ? version : 0 };
                else if (typeof(T) == typeof(StudyReply))
                    reply = new StudyReply { user_id = bearer, day_ms = StudyTime.DayStart(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) };
                else if (path == "/auth/v1/user" && method == "PUT")
                {
                    var data = JsonUtility.FromJson<AvatarEnvelope>(JsonUtility.ToJson(body)).data;
                    looks[bearer] = data;
                    reply = new AuthUser { id = bearer, user_metadata = data };
                }
                else if (typeof(T) == typeof(ShopWallet))
                {
                    Check(method == "POST" && (bearer == First || bearer == Second), "shop requires player bearer");
                    bool buying = path == "/rest/v1/rpc/shop_buy";
                    bool setting = path == "/rest/v1/rpc/shop_set_effect";
                    bool importing = path == "/rest/v1/rpc/shop_import_effects";
                    Check(buying || setting || importing || path == "/rest/v1/rpc/shop_read", "unexpected shop route");
                    if (unauthorized) throw new AccountException(401, "invalid_token");
                    if (path == "/rest/v1/rpc/shop_read" && rejectRead) throw new AccountException(503, "connection_failed");
                    var pending = hold;
                    hold = null;
                    if (pending != null) await pending.Task;
                    if (buying)
                    {
                        buys++;
                        string json = JsonUtility.ToJson(body);
                        string id = JsonUtility.FromJson<Buy>(json).p_item_id;
                        Check(json == "{\"p_item_id\":\"" + id + "\"}" && (id == Fx || id == Shirt), "buy body");
                        int price = id == Fx ? 100 : 45;
                        Check(bearer == First, "wrong purchasing account");
                        if (!purchased.Contains(id))
                        {
                            if (balance < price) throw new AccountException(400, "insufficient_coins");
                            balance -= price;
                            purchased.Add(id);
                            debits++;
                        }
                        if (loseReceipt) { loseReceipt = false; throw new AccountException(503, "connection_failed"); }
                    }
                    if (setting)
                    {
                        var intent = JsonUtility.FromJson<Effect>(JsonUtility.ToJson(body));
                        Check(bearer == First && intent.p_item_id == Fx && purchased.Contains(Fx), "effect intent");
                        int next = intent.p_equipped ? 1 : 0;
                        if (next != effectMask) version++;
                        effectMask = next;
                        effectWrites++;
                        importPending = false;
                        if (loseReceipt) { loseReceipt = false; throw new AccountException(503, "connection_failed"); }
                    }
                    if (importing)
                    {
                        var ids = JsonUtility.FromJson<Import>(JsonUtility.ToJson(body)).p_item_ids;
                        Check(bearer == First && importPending && purchased.Contains(Fx) &&
                            Array.IndexOf(ids, Fx) >= 0, "legacy import");
                        effectMask = 1;
                        version++;
                        imports++;
                        importPending = false;
                    }
                    reply = new ShopWallet {
                        equipped_mask = 0, equipment_version = bearer == First ? version : 0, shop_fx_mask = bearer == First ? effectMask : 0,
                        legacy_shop_fx_pending = bearer == First && importPending,
                        user_id = wrongUser ? "wrong" : bearer, coins = bearer == First ? balance : 0,
                        owned = bearer == First ? new List<string>(purchased).ToArray() : Array.Empty<string>(),
                        products = new[] { new ShopProduct { id = Fx, price = 100 }, new ShopProduct { id = Shirt, price = 45 } }
                    };
                }
                return (T)reply;
            }
        }

        [Serializable] sealed class Buy { public string p_item_id; }
        [Serializable] sealed class Effect { public string p_item_id; public bool p_equipped; }
        [Serializable] sealed class Import { public string[] p_item_ids; }
        [Serializable] sealed class AvatarEnvelope { public AvatarUserMetadata data; }

        public static void Run()
        {
            EditorSceneManager.OpenScene("Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity");
            SessionState.SetBool(RunKey, true);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        static void Resume()
        {
            if (SessionState.GetBool(RunKey, false)) EditorApplication.delayCall += CheckPlay;
        }

        static async Task Until(Func<bool> condition)
        {
            double deadline = EditorApplication.timeSinceStartup + 30;
            while (!condition())
            {
                if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException("shop fixture timed out");
                await Task.Yield();
            }
        }

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        static void Clean()
        {
            foreach (string user in new[] { First, Second })
                foreach (string key in new[] { OldPrefs, "CampusCommons.StyleShop.Outfit.v2.", "CampusCommons.Avatar.Pending.v1.",
                    "CampusCommons.Avatar.FirstSetupPending.v1." })
                    PlayerPrefs.DeleteKey(key + user);
        }

        static async void CheckPlay()
        {
            int code = 1;
            try
            {
                await Until(() => EditorApplication.isPlaying && AccountGate.Instance && StyleShopRuntime.Instance);
                var gate = AccountGate.Instance;
                var shop = StyleShopRuntime.Instance;
                var fixture = new Fixture();
                Clean();
                string legacy = "{\"owned\":[\"fx:cyan_orbits\",\"clothing:Top:Shirt\"],\"equippedFx\":[\"fx:cyan_orbits\"]}";
                PlayerPrefs.SetString(OldPrefs + First, legacy);
                gate.Configure(fixture);
                await gate.LoginAsync("first@example.test", "fixture");
                await Until(() => shop.IsSignedIn && shop.FindItem(Fx) != null && gate.Session.Shop != null);
                Check(shop.BalanceLabel.Contains("145") && !shop.Owns(Fx) && !shop.ToggleEquip(Fx), "legacy entitlement leaked");
                Check(PlayerPrefs.GetString(OldPrefs + First) == legacy, "historical grants were overwritten");
#if CAMPUS_SUNBOX_AVATAR
                var avatar = UnityEngine.Object.FindAnyObjectByType<Player>().GetComponentInChildren<AvatarCustomization>(true);
                var starter = shop.GetStarterItem(StyleShopCategory.Top);
                Check(starter != null && starter.Clothing != null && starter.Clothing.Name != "Shirt", "paid starter");
                await Until(() => avatar.ClothingItemTop && avatar.ClothingItemTop.Name == starter.Clothing.Name);
                var customizer = avatar.GetComponentInParent<LibraryAvatarCustomizerUI>();
                var options = (List<ClothingItem>)typeof(LibraryAvatarCustomizerUI).GetMethod("GetClothes", Private)
                    .Invoke(customizer, new object[] { SlotType.Top, avatar.CurrentGender });
                Check(!options.Exists(x => x.Name == "Shirt"), "customizer offers unpaid garment");
#endif
                var player = UnityEngine.Object.FindAnyObjectByType<Player>();
                var inventory = player.GetComponent<LibraryInventoryUI>();
                inventory.SetOpen(true);
                Check(inventory.IsOpen && shop.BalanceLabel.Contains("145"), "inventory wallet");
                inventory.SetOpen(false);
                await Until(() => UnityEngine.Object.FindAnyObjectByType<StyleShopNpc>());
                var open = typeof(StyleShopRuntime).GetMethod("SetOpen", Private);
                player.SetFirstPerson(true);
                open.Invoke(shop, new object[] { true });
                var yaw = typeof(Player).GetField("yaw", Private);
                var pitch = typeof(Player).GetField("pitch", Private);
                var position = player.transform.position;
                float x = (float)yaw.GetValue(player), y = (float)pitch.GetValue(player);
                var input = typeof(Player).GetMethod("UpdateInput", Private);
                foreach (bool held in new[] { false, true })
                {
                    input.Invoke(player, new object[] { held, 3f, 2f });
                    Check((float)yaw.GetValue(player) == x && (float)pitch.GetValue(player) == y &&
                        position == player.transform.position && Cursor.visible && Cursor.lockState == CursorLockMode.None,
                        "Shop must block camera rotation and movement even while right-clicking");
                }
                Check(shop.IsOpen && player.IsFirstPerson && Cursor.visible && Cursor.lockState == CursorLockMode.None,
                    "First-person shop should leave the pointer available");
                player.SetFirstPerson(false);
                Check(shop.PriceLabel(Fx).Contains("100"), "server price missing");
                var hold = fixture.hold = new TaskCompletionSource<bool>();
                fixture.loseReceipt = true;
                var buy = shop.BuyAsync(Fx);
                await shop.BuyAsync(Fx);
                hold.SetResult(true);
                await buy;
                Check(fixture.buys == 1 && fixture.debits == 1 && shop.Owns(Fx) && shop.BalanceLabel.Contains("45"),
                    "double click / lost receipt did not reconcile");
                hold = fixture.hold = new TaskCompletionSource<bool>();
                fixture.loseReceipt = true;
                Check(shop.ToggleEquip(Fx) && !shop.IsEquipped(shop.FindItem(Fx)) && !shop.ToggleEquip(Fx),
                    "pending FX was displayed or duplicate click accepted");
                hold.SetResult(true);
                await Until(() => shop.IsEquipped(shop.FindItem(Fx)));
                Check(fixture.effectWrites == 1 && gate.Session.Profile.equipment_version == 1 &&
                    gate.Session.Profile.shop_fx_mask == 1 && gate.Session.Profile.coins == 45, "FX/profile receipt mismatch");
#if CAMPUS_SUNBOX_AVATAR
                fixture.balance = 0; // Another device spent the last coins after the screen was opened.
                await shop.BuyAsync(Shirt);
                Check(!shop.Owns(Shirt) && shop.Feedback.Contains("부족") && gate.Session.Shop.coins == 0, "stale balance");
                fixture.balance = 45;
                shop.RefreshWallet();
                await shop.BuyAsync(Shirt);
                Check(shop.Owns(Shirt) && shop.ToggleEquip(Shirt) && avatar.ClothingItemTop.Name == "Shirt", "paid garment");
#endif
                var lastSnapshot = gate.Session.Shop;
                fixture.wrongUser = true;
                shop.RefreshWallet();
                Check(gate.Session.Shop == lastSnapshot && shop.BalanceLabel.Contains("실패"), "cross-account payload accepted");
                fixture.wrongUser = false;
                fixture.rejectRead = true;
                shop.RefreshWallet();
                Check(shop.BalanceLabel.Contains("실패"), "failed read shown as current");
                fixture.rejectRead = false;
                hold = fixture.hold = new TaskCompletionSource<bool>();
                var stale = gate.Session.ReadShopAsync();
                await gate.LogoutAsync();
                var secondLogin = gate.LoginAsync("second@example.test", "fixture");
                hold.SetResult(true);
                try { await stale; throw new Exception("stale reply accepted"); } catch (OperationCanceledException) { }
                await secondLogin;
                await Until(() => gate.Session.Shop?.user_id == Second);
                Check(!shop.Owns(Fx) && gate.Session.Shop.coins == 0, "other user's wallet leaked");
                await gate.LogoutAsync();
                await gate.LoginAsync("first@example.test", "fixture");
                await Until(() => shop.Owns(Fx));
                Check(shop.IsEquipped(shop.FindItem(Fx)), "paid FX did not restore");
#if CAMPUS_SUNBOX_AVATAR
                await Until(() => avatar.ClothingItemTop && avatar.ClothingItemTop.Name == "Shirt");
                Check(shop.ToggleEquip("starter:Top") && avatar.ClothingItemTop == starter.Clothing, "restore free starter");
#endif
                Check(shop.ToggleEquip(Fx), "could not disable FX");
                await Until(() => !shop.IsEquipped(shop.FindItem(Fx)));
                await gate.LogoutAsync();
                // Simulate upgrading a paid account with an old, device-specific outfit.
                fixture.importPending = true;
                PlayerPrefs.SetString("CampusCommons.StyleShop.Outfit.v2." + First, legacy);
                await gate.LoginAsync("first@example.test", "fixture");
                await Until(() => fixture.imports == 1 && shop.IsEquipped(shop.FindItem(Fx)));
                Check(shop.ToggleEquip(Fx), "could not disable imported FX");
                await Until(() => !shop.IsEquipped(shop.FindItem(Fx)));
                await gate.LogoutAsync();
                await gate.LoginAsync("first@example.test", "fixture");
                await Until(() => shop.Owns(Fx));
                Check(fixture.imports == 1 && !shop.IsEquipped(shop.FindItem(Fx)), "old device save replayed");
                fixture.unauthorized = true;
                shop.RefreshWallet();
                Check(!gate.Session.IsAuthenticated && !shop.Owns(Fx), "revoked session can still equip");
                Debug.Log("COIN_SHOP_PLAY_PASS");
                code = 0;
            }
            catch (Exception error) { Debug.LogException(error); }
            finally
            {
                Clean();
                SessionState.EraseBool(RunKey);
                EditorApplication.Exit(code);
            }
        }
    }
}
