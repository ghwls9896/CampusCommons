using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CampusCommons.Account;
using CampusCommons.GrandLibrary;
using UnityEngine;
#if CAMPUS_SUNBOX_AVATAR
using Sunbox.Avatars;
#endif

namespace CampusCommons.TeamShop
{
    [DefaultExecutionOrder(150)]
    public sealed class StyleShopRuntime : MonoBehaviour
    {
        [Serializable]
        private sealed class LocalSave
        {
            public string[] baseClothes = new string[5];
            public string[] equippedFx; // Read once for paid accounts that used the old device save.
        }

        internal int FinaleEffects => visualEffects?.EquippedMask ?? 0;

        public static StyleShopRuntime Instance { get; private set; }
        private const string KeyPrefix = "CampusCommons.StyleShop.Outfit.v2.";
        private AccountSession account;
        private int generation;
        private bool busy, refreshFailed;
        private float retryAt;
        private ShopWallet Wallet => IsSignedIn ? account.Shop : null;
        private string[] legacyEffects;
        private readonly string[] baseClothes = new string[5];
#if CAMPUS_SUNBOX_AVATAR
        // Pinned for this player model so the Starter slot cannot change to
        // Tracksuit Pants as the player swaps bottoms during this session.
        private readonly string[] starterNamesForModel = new string[5];
#endif
        private readonly List<StyleShopItem> catalog = new List<StyleShopItem>(24);
        private readonly HashSet<string> hiddenDuplicateIds =
            new HashSet<string>(StringComparer.Ordinal);

        private string currentUser;
        private Player player;
        private Transform model;
        private StyleShopNpc nearestNpc;
        // Resolved from the permanent lobby SHOP anchor in every newly loaded
        // scene. No Editor-only binder or manual prefab edit is required.
        private StyleShopNpc autoBoundShopNpc;
        private const string LobbyShopAnchorName =
            "Shop interaction anchor - connect catalogue here";
        private const string LobbyShopLabelName = "Shop label";
        private StyleShopEffects visualEffects;
        private float nextFind;
        private float nextNpcFind;
        private float nextFxUpdate;
        private bool isOpen;
        private bool speedFrozen;
        private float originalWalkSpeed, originalRunSpeed;
        private StyleShopCategory selectedCategory = StyleShopCategory.Top;
        private GUIStyle nameStyle, detailStyle, buttonStyle;
        private Vector2 scrollPosition;
        private string feedback = "";

        public bool IsOpen => isOpen;
        public int OwnedCount
        {
            get
            {
                if (Wallet == null) return 0;
                int count = 0;
                foreach (string id in Wallet.owned)
                    if (!IsHiddenShopId(id)) count++;
                return count;
            }
        }
        public string Feedback => feedback;
        public IReadOnlyList<StyleShopItem> Catalog => catalog;
        public bool IsSignedIn => account != null && account.IsAuthenticated &&
            account.SessionGeneration == generation && AccountGate.Instance != null &&
            AccountGate.Instance.Ready && AccountGate.Instance.Session == account;
        public string BalanceLabel => busy ? "코인 확인 중…" : refreshFailed ? "코인 조회 실패"
            : Wallet == null ? "코인 조회 대기" : $"보유 코인 {Wallet.coins:N0}";
        public string PriceLabel(string id)
        {
            if (TryStarterCategory(id, out _)) return "기본 지급";
            int price = Wallet?.PriceOf(id) ?? 0;
            return price > 0 ? $"{price:N0} 코인" : "가격 확인 필요";
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Instance = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Instance != null) return;
            new GameObject("CC Style SHOP").AddComponent<StyleShopRuntime>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
        }

        private void Update()
        {
            SyncSession();
            if (!IsSignedIn) return;
            if (refreshFailed && !busy && Time.unscaledTime >= retryAt) RefreshWallet();

            if (Time.unscaledTime >= nextFind)
            {
                nextFind = Time.unscaledTime + 0.25f;
                FindPlayer();
            }
            if (!player || !model || player.currentSpace != Portal.Space.Library)
            {
                SetOpen(false);
                return;
            }
            UpdateEffects();
            if (Time.unscaledTime >= nextNpcFind)
            {
                nextNpcFind = Time.unscaledTime + 0.25f;
                FindNearestNpc();
            }

            var avatarUi = player.GetComponent<LibraryAvatarCustomizerUI>();
            bool anotherUi = AccountGate.LobbyOverlayOwnsInput ||
                (avatarUi != null && avatarUi.IsOpen) || player.IsExitConfirmOpen;
            var inventory = player.GetComponent<LibraryInventoryUI>();
            if (isOpen && (anotherUi || !IsNear(nearestNpc)))
                SetOpen(false);

            if (Input.GetKeyDown(KeyCode.F) && !anotherUi &&
                (inventory == null || !inventory.IsOpen) && IsNear(nearestNpc))
                SetOpen(!isOpen);
            else if (isOpen && Input.GetKeyDown(KeyCode.Escape))
                SetOpen(false);
        }

        private void LateUpdate()
        {
            if (visualEffects != null && visualEffects.IsValid)
                visualEffects.Animate(Time.time);
            if (isOpen)
            {
                // Player.cs handles regular cursor behavior but not our modal UI.
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
        }

        private void SyncSession()
        {
            var gate = AccountGate.Instance;
            var session = gate != null ? gate.Session : null;
            string user = gate != null && gate.Ready && session != null &&
                session.IsAuthenticated && session.Profile != null &&
                session.Profile.user_id == session.UserId
                ? session.UserId : null;
            if (user == null) session = null;
            if (account == session && (session == null || generation == session.SessionGeneration)) return;

            SetOpen(false);
            account = session;
            generation = session?.SessionGeneration ?? 0;
            currentUser = user;
            busy = refreshFailed = false;
            legacyEffects = null;
            hiddenDuplicateIds.Clear();
            Array.Clear(baseClothes, 0, baseClothes.Length);
#if CAMPUS_SUNBOX_AVATAR
            Array.Clear(starterNamesForModel, 0, starterNamesForModel.Length);
#endif
            if (visualEffects != null) visualEffects.Apply(false, false, false, false);
            feedback = "";
            if (account != null)
            {
                Load();
                RefreshWallet();
            }
        }

        private void FindPlayer()
        {
            var candidate = FindAnyObjectByType<Player>();
            if (candidate == null || candidate.currentSpace != Portal.Space.Library)
            {
                if (player != candidate) BindPlayer(null, null);
                return;
            }
            var candidateModel = candidate.transform.Find("Student character");
            if (candidate != player || candidateModel != model)
                BindPlayer(candidate, candidateModel);
        }

        private void BindPlayer(Player newPlayer, Transform newModel)
        {
            SetOpen(false);
            if (visualEffects != null) visualEffects.Destroy();
            visualEffects = null;
            player = newPlayer; model = newModel;
            catalog.Clear();
            hiddenDuplicateIds.Clear();
#if CAMPUS_SUNBOX_AVATAR
            Array.Clear(starterNamesForModel, 0, starterNamesForModel.Length);
#endif
            if (model == null) return;
            catalog.AddRange(StyleShopCatalog.Build(model));
            // The original Pants product was previously retired because it
            // duplicated Starter Bottom. Keep that earlier decision stable.
            hiddenDuplicateIds.Add("clothing:Bottom:Pants");
            // TShirt is the original Starter Top, not a separate shop garment.
            // Keep historical grants on disk but do not display/sell/equip them.
            hiddenDuplicateIds.Add("clothing:Top:TShirt");
            catalog.RemoveAll(item =>
                (item.Category == StyleShopCategory.Bottom &&
                 string.Equals(item.Name, "Pants", StringComparison.OrdinalIgnoreCase)) ||
                (item.Category == StyleShopCategory.Top &&
                 string.Equals(item.Name, "TShirt", StringComparison.OrdinalIgnoreCase)));

            // If the real starter bottom is the same Sunbox ClothingItem as a
            // shop product (for example Pants), show it ONLY in Starter Bottom.
            // Do not count it again as a separate item or grant/equip it twice.
#if CAMPUS_SUNBOX_AVATAR
            StyleShopItem starterBottom = GetStarterItem(StyleShopCategory.Bottom);
            if (starterBottom != null && starterBottom.Clothing != null)
            {
                // Also suppress legacy ownership of this exact item even if it
                // was already outside the current four-item catalogue limit.
                hiddenDuplicateIds.Add("clothing:Bottom:" + starterBottom.Clothing.Name);
                for (int i = catalog.Count - 1; i >= 0; i--)
                {
                    StyleShopItem candidate = catalog[i];
                    if (candidate.Category != StyleShopCategory.Bottom ||
                        candidate.Clothing == null) continue;
                    if (!string.Equals(candidate.Clothing.Name,
                        starterBottom.Clothing.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    hiddenDuplicateIds.Add(candidate.Id);
                    catalog.RemoveAt(i);
                }
            }
#endif
            visualEffects = new StyleShopEffects(model);
            nextFxUpdate = 0;
        }

        private void UpdateEffects()
        {
            if (visualEffects == null || !visualEffects.IsValid) return;
            if (Time.unscaledTime < nextFxUpdate) return;
            nextFxUpdate = Time.unscaledTime + .2f;
            visualEffects.ApplyMask(account.Profile.shop_fx_mask);
        }

        // The cafe scene already contains a SHOP interaction anchor, but the
        // old Play-only Editor test binder never serialized StyleShopNpc.
        // Bind it automatically in normal runtime on each fresh scene load.
        // This keeps the shared lobby scene/prefab untouched and works in builds.
        private void EnsureLobbyShopNpc()
        {
            if (autoBoundShopNpc != null && autoBoundShopNpc.gameObject.activeInHierarchy)
                return;

            autoBoundShopNpc = null;
            Transform anchor = null;
            Transform sign = null;
            foreach (Transform candidate in FindObjectsByType<Transform>(FindObjectsSortMode.None))
            {
                if (!candidate || !candidate.gameObject.activeInHierarchy) continue;
                if (candidate.name == LobbyShopAnchorName)
                {
                    anchor = candidate;
                    break;
                }
                // Some cafe revisions keep the STYLE SHOP sign but have not
                // generated the original anchor. Its name is a safe fallback.
                if (candidate.name == LobbyShopLabelName &&
                    candidate.GetComponent<TextMesh>() != null)
                    sign = candidate;
            }

            Transform target = anchor != null ? anchor : sign;
            if (target == null) return;

            autoBoundShopNpc = target.GetComponent<StyleShopNpc>();
            if (autoBoundShopNpc == null)
                autoBoundShopNpc = target.gameObject.AddComponent<StyleShopNpc>();
            Debug.Log("[Style SHOP] Lobby interaction linked automatically: " +
                target.name + " (F key; no Editor test menu).");
        }

        private void FindNearestNpc()
        {
            EnsureLobbyShopNpc();
            nearestNpc = null;
            if (!player) return;
            float best = float.MaxValue;
            foreach (var npc in FindObjectsByType<StyleShopNpc>(FindObjectsSortMode.None))
            {
                if (!npc || !npc.isActiveAndEnabled || !npc.gameObject.activeInHierarchy) continue;
                Vector3 delta = npc.Position - player.transform.position;
                float distance = new Vector2(delta.x, delta.z).magnitude;
                if (Mathf.Abs(delta.y) > 3.5f || distance > npc.interactionRadius || distance >= best)
                    continue;
                nearestNpc = npc; best = distance;
            }
        }
        private bool IsNear(StyleShopNpc npc)
        {
            if (!npc || !player) return false;
            Vector3 delta = npc.Position - player.transform.position;
            return Mathf.Abs(delta.y) <= 3.5f &&
                new Vector2(delta.x, delta.z).magnitude <= npc.interactionRadius + (isOpen ? 0.35f : 0f);
        }

        private void SetOpen(bool value)
        {
            if (isOpen == value) return;
            isOpen = value;
            if (isOpen && player)
            {
                RefreshWallet();
                var inventory = player.GetComponent<LibraryInventoryUI>();
                if (inventory != null) inventory.SetOpen(false);
                if (!speedFrozen)
                {
                    originalWalkSpeed = player.walkSpeed;
                    originalRunSpeed = player.runSpeed;
                    player.walkSpeed = 0f; player.runSpeed = 0f;
                    speedFrozen = true;
                }
                Cursor.visible = true; Cursor.lockState = CursorLockMode.None;
            }
            else if (speedFrozen)
            {
                if (player)
                { player.walkSpeed = originalWalkSpeed; player.runSpeed = originalRunSpeed; }
                speedFrozen = false;
            }
        }

        // Hide these formerly granted catalogue IDs without editing/deleting the
        // account's older PlayerPrefs purchase/test-grant record.
        private bool IsHiddenShopId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (hiddenDuplicateIds.Contains(id)) return true;
            return string.Equals(id, "clothing:Top:TShirt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(id, "clothing:Bottom:Cargo Shorts", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(id, "clothing:Bottom:Pants", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(id, "clothing:Shoes:Basketball Shoes", StringComparison.OrdinalIgnoreCase);
        }

        public StyleShopItem FindItem(string id)
        {
            if (string.IsNullOrEmpty(id) || IsHiddenShopId(id)) return null;
            return catalog.Find(x => x.Id == id);
        }
        public bool Owns(string id) => Wallet?.Owns(id) == true;

        // Returns only the visible grants, preserving their original ordering.
        // Removed items never reappear as "missing product" placeholders.
        public StyleShopItem OwnedAt(int index)
        {
            if (Wallet == null || index < 0) return null;
            foreach (string id in Wallet.owned)
            {
                if (IsHiddenShopId(id)) continue;
                if (index-- != 0) continue;
                StyleShopItem item = FindItem(id);
                if (item != null) return item;

                // Preserve warning behavior for OTHER unavailable Sunbox grants.
                StyleShopCategory missingCategory = StyleShopCategory.Top;
                if (id.StartsWith("fx:", StringComparison.Ordinal))
                    missingCategory = StyleShopCategory.Effect;
                else if (id.StartsWith("clothing:", StringComparison.Ordinal))
                {
                    string[] parts = id.Split(':');
                    if (parts.Length > 1)
                    {
                        StyleShopCategory parsed;
                        if (Enum.TryParse(parts[1], true, out parsed))
                            missingCategory = parsed;
                    }
                }
                return new StyleShopItem(id, "Unavailable Item", missingCategory, false);
            }
            return null;
        }
        public void RefreshWallet()
        {
            if (IsSignedIn && !busy) _ = UpdateWalletAsync(null);
        }

        public Task BuyAsync(string id)
        {
            var item = FindItem(id);
            int price = Wallet?.PriceOf(id) ?? 0;
            if (!isOpen || busy || refreshFailed || item == null || !item.Available ||
                price == 0 || Wallet.Owns(id)) return Task.CompletedTask;
            if (Wallet.coins < price)
            {
                feedback = "구매에 필요한 코인이 부족합니다.";
                return Task.CompletedTask;
            }
            return UpdateWalletAsync(item);
        }

        private async Task UpdateWalletAsync(StyleShopItem item, bool? equipped = null)
        {
            var session = account;
            int expected = generation;
            bool Current() => this && IsSignedIn && account == session && generation == expected;
            busy = true;
            feedback = item == null ? "잔액과 보유 상품을 확인하고 있습니다."
                : equipped.HasValue ? "이펙트 장착 상태를 저장하고 있습니다." : "구매를 확인하고 있습니다.";
            try
            {
                if (item == null)
                {
                    var wallet = await session.ReadShopAsync();
                    if (!Current()) return;
                    if (wallet.legacy_shop_fx_pending && legacyEffects != null)
                        await session.ImportShopEffectsAsync(legacyEffects);
                    if (!Current()) return;
                    legacyEffects = null;
                    feedback = "인벤토리에서 아이템을 우클릭하면 장착할 수 있습니다.";
                }
                else
                {
                    try
                    {
                        if (equipped.HasValue) await session.SetShopEffectAsync(item.Id, equipped.Value);
                        else await session.BuyShopItemAsync(item.Id);
                    }
                    catch (AccountException error) when (Current())
                    {
                        // A response can be lost after commit. Read the authoritative result before a retry.
                        var verified = await session.ReadShopAsync();
                        if (!Current()) return;
                        if (!verified.Owns(item.Id) || (equipped.HasValue && verified.HasEffect(item.Id) != equipped.Value))
                        {
                            feedback = equipped.HasValue ? "이펙트 장착 상태를 저장하지 못했습니다."
                                : error.Code == "insufficient_coins" ? "구매에 필요한 코인이 부족합니다."
                                : "구매되지 않았습니다. 가격과 잔액을 확인한 뒤 다시 시도해 주세요.";
                            refreshFailed = false;
                            return;
                        }
                    }
                    if (!Current()) return;
                    feedback = item.Name + (equipped == true ? " 장착" : equipped == false ? " 장착 해제"
                        : " 구매 완료 · 인벤토리에서 장착하세요.");
                }
                nextFxUpdate = 0;
                refreshFailed = false;
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (Current())
                {
                    refreshFailed = true;
                    retryAt = Time.unscaledTime + 15f;
                    feedback = item == null ? "잔액 조회 실패 · 잠시 후 다시 시도해 주세요."
                        : equipped.HasValue ? "이펙트 장착 상태를 다시 확인해 주세요."
                        : "구매 결과를 확인하지 못했습니다. 잔액과 보유 상품을 다시 조회해 주세요.";
                }
            }
            finally { if (account == session && generation == expected) busy = false; }
        }

        // Starter garments are free and independent of the account's paid inventory.
        public StyleShopItem GetStarterItem(StyleShopCategory category)
        {
            if (!IsSignedIn || model == null ||
                (category != StyleShopCategory.Top &&
                 category != StyleShopCategory.Bottom &&
                 category != StyleShopCategory.Shoes)) return null;

            string label = category == StyleShopCategory.Top ? "Starter Top" :
                category == StyleShopCategory.Bottom ? "Starter Bottom" : "Starter Shoes";
            string id = "starter:" + category;
#if CAMPUS_SUNBOX_AVATAR
            AvatarCustomization avatar = model.GetComponentInChildren<AvatarCustomization>(true);
            if (avatar == null) return null;
            ClothingItem cloth = ResolveStarterClothing(avatar, ToSlot(category),
                (int)category);
            if (cloth == null) return null;
            if (starterNamesForModel[(int)category] == null)
                starterNamesForModel[(int)category] = cloth.Name;
            return new StyleShopItem(id, label, category, cloth);
#else
            return new StyleShopItem(id, label, category, false);
#endif
        }

        private static bool TryStarterCategory(string id, out StyleShopCategory category)
        {
            category = StyleShopCategory.Top;
            if (id == "starter:Top") return true;
            if (id == "starter:Bottom")
            { category = StyleShopCategory.Bottom; return true; }
            if (id == "starter:Shoes")
            { category = StyleShopCategory.Shoes; return true; }
            return false;
        }

        public bool IsEquipped(StyleShopItem item)
        {
            if (item == null) return false;
            StyleShopCategory starterCategory;
            if (TryStarterCategory(item.Id, out starterCategory))
            {
#if CAMPUS_SUNBOX_AVATAR
                if (!model || item.Clothing == null) return false;
                AvatarCustomization starterAvatar = model.GetComponentInChildren<AvatarCustomization>(true);
                ClothingItem current = starterAvatar != null
                    ? starterAvatar.GetClothingItemFromSlot(ToSlot(starterCategory)) : null;
                return current != null &&
                    string.Equals(current.Name, item.Clothing.Name,
                        StringComparison.Ordinal) &&
                    // A shop entry and Starter must never both be "equipped".
                    !IsListedShopClothing(ToSlot(starterCategory), item.Clothing);
#else
                return false;
#endif
            }
            if (!Owns(item.Id)) return false;
            if (item.Category == StyleShopCategory.Effect)
                return Wallet.HasEffect(item.Id);
#if CAMPUS_SUNBOX_AVATAR
            if (!model || item.Clothing == null) return false;
            var avatar = model.GetComponentInChildren<AvatarCustomization>(true);
            if (!avatar) return false;
            ClothingItem currentClothing = avatar.GetClothingItemFromSlot(ToSlot(item.Category));
            return currentClothing != null && string.Equals(currentClothing.Name,
                item.Clothing.Name, StringComparison.Ordinal);
#else
            return false;
#endif
        }

        public bool ToggleEquip(string id)
        {
            StyleShopCategory starterCategory;
            if (TryStarterCategory(id, out starterCategory))
                return EquipStarter(starterCategory);
            if (IsHiddenShopId(id))
            {
                feedback = "기본 의상과 중복되는 상품입니다. Starter 슬롯을 사용해 주세요.";
                return false;
            }

            var item = FindItem(id);
            if (!Owns(id) || item == null)
            { feedback = "소유하지 않은 아이템입니다."; return false; }
            if (item.Category == StyleShopCategory.Effect)
            {
                if (busy || refreshFailed || ShopWallet.EffectBit(id) == 0) return false;
                _ = UpdateWalletAsync(item, !Wallet.HasEffect(id));
                return true;
            }
#if CAMPUS_SUNBOX_AVATAR
            if (model == null || item.Clothing == null) return false;
            var avatar = model.GetComponentInChildren<AvatarCustomization>(true);
            var customizer = player ? player.GetComponent<LibraryAvatarCustomizerUI>() : null;
            if (!avatar || !customizer)
            { feedback = "아바타 준비 후 장착할 수 있습니다."; return false; }
            var slot = ToSlot(item.Category);
            var selected = item.Clothing;
            bool female = avatar.CurrentGender == AvatarCustomization.AvatarGender.Female;
            if (female ? selected.FemaleMesh == null : selected.MaleMesh == null)
            { feedback = "현재 성별과 호환되지 않는 의상입니다."; return false; }
            ClothingItem oldItem = avatar.GetClothingItemFromSlot(slot);
            int oldVariation = avatar.GetClothingItemVariationIndex(slot);

            // Hats and glasses have no mandatory starter garment. When the
            // currently equipped accessory is clicked again, remove it rather
            // than searching for a replacement base item.
            if (slot == SlotType.Hat || slot == SlotType.Glasses)
            {
                bool removeAccessory = oldItem != null &&
                    string.Equals(oldItem.Name, selected.Name, StringComparison.Ordinal);
                try
                {
                    ApplyClothing(avatar, slot, removeAccessory ? null : selected, 0);
                    if (!customizer.TrySaveShopAppearance())
                    {
                        ApplyClothing(avatar, slot, oldItem, oldVariation);
                        feedback = "계정 외형 저장을 준비하지 못했습니다. 다시 시도하세요.";
                        return false;
                    }
                    feedback = item.Name + (removeAccessory ? " 장착 해제" : " 장착 완료") +
                        " (외형 저장 요청)";
                    return true;
                }
                catch (Exception e)
                {
                    try { ApplyClothing(avatar, slot, oldItem, oldVariation); }
                    catch (Exception) { /* Keep the original error. */ }
                    Debug.LogException(e);
                    feedback = "액세서리 적용 실패. Console을 확인하세요.";
                    return false;
                }
            }

            int index = (int)item.Category;
            if (index < 0 || index >= baseClothes.Length) return false;

            // Never capture the currently equipped shop pants as "Starter Bottom".
            // Select a stable original from the preset / previous baseline.
            ClothingItem originalStarter = ResolveStarterClothing(avatar, slot, index);
            string baseline = baseClothes[index];
            bool captureBaseline = baseline == null ||
                (originalStarter != null && !string.Equals(baseline,
                    originalStarter.Name, StringComparison.Ordinal));
            if (originalStarter != null) baseline = originalStarter.Name;
            else if (captureBaseline) baseline = oldItem != null ? oldItem.Name : "";
            bool unEquip = oldItem != null &&
                string.Equals(oldItem.Name, selected.Name, StringComparison.Ordinal);
            if (captureBaseline && unEquip && originalStarter == null)
            {
                // Cannot safely infer a starter from a currently worn shop item.
                // Keep this outfit unchanged until the original is available.
                feedback = "기본 의상 확인이 필요합니다. 현재 장착은 유지합니다.";
                return false;
            }
            ClothingItem target = unEquip
                ? (originalStarter ?? FindUsableClothing(avatar, slot, baseline))
                : selected;
            if (unEquip && IsListedShopClothing(slot, target)) target = null;
            if (unEquip && target == null &&
                (slot == SlotType.Top || slot == SlotType.Bottom || slot == SlotType.Shoes))
                target = FirstUsableClothing(avatar, slot);
            // If both entries reference the same real garment, switching cannot
            // produce two distinct outfits. Avoid falsely claiming to switch.
            if (unEquip && (target == null || string.Equals(target.Name,
                selected.Name, StringComparison.Ordinal)))
            {
                feedback = "다른 기본 의상을 찾지 못했습니다. 기본 의상 데이터를 확인해 주세요.";
                return false;
            }
            try
            {
                ApplyClothing(avatar, slot, target, 0);
                if (!customizer.TrySaveShopAppearance())
                {
                    ApplyClothing(avatar, slot, oldItem, oldVariation);
                    feedback = "계정 외형 저장을 준비하지 못했습니다. 다시 시도하세요.";
                    return false;
                }
                if (captureBaseline) baseClothes[index] = baseline;
                Save();
                feedback = item.Name + (unEquip ? " 장착 해제" : " 장착 완료") + " (외형 저장 요청)";
                return true;
            }
            catch (Exception e)
            {
                try { ApplyClothing(avatar, slot, oldItem, oldVariation); }
                catch (Exception) { /* original error is retained */ }
                Debug.LogException(e);
                feedback = "의상 적용 실패. Console을 확인하세요.";
                return false;
            }
#else
            feedback = "Sunbox 미설치: 의상은 장착할 수 없고 특별 이펙트만 사용 가능합니다.";
            return false;
#endif
        }

        /// <summary>Right-click starter slot to restore this exact starter outfit.</summary>
        private bool EquipStarter(StyleShopCategory category)
        {
            StyleShopItem starter = GetStarterItem(category);
            if (starter == null || !starter.Available)
            {
                feedback = "기본 의상 데이터를 찾지 못했습니다.";
                return false;
            }
#if CAMPUS_SUNBOX_AVATAR
            AvatarCustomization avatar = model.GetComponentInChildren<AvatarCustomization>(true);
            LibraryAvatarCustomizerUI customizer = player != null
                ? player.GetComponent<LibraryAvatarCustomizerUI>() : null;
            if (!avatar || !customizer || starter.Clothing == null)
            {
                feedback = "아바타가 준비되지 않았습니다.";
                return false;
            }
            SlotType slot = ToSlot(category);
            ClothingItem current = avatar.GetClothingItemFromSlot(slot);
            if (current != null &&
                string.Equals(current.Name, starter.Clothing.Name, StringComparison.Ordinal))
            {
                feedback = starter.Name + " 이미 착용 중입니다.";
                return true;
            }
            int oldVariation = avatar.GetClothingItemVariationIndex(slot);
            try
            {
                ApplyClothing(avatar, slot, starter.Clothing, 0);
                if (!customizer.TrySaveShopAppearance())
                {
                    ApplyClothing(avatar, slot, current, oldVariation);
                    feedback = "계정 외형 저장 준비 중입니다. 다시 시도하세요.";
                    return false;
                }
                int index = (int)category;
                if (baseClothes[index] == null)
                    baseClothes[index] = starter.Clothing.Name;
                Save();
                feedback = starter.Name + " 장착 완료 (외형 저장 요청)";
                return true;
            }
            catch (Exception e)
            {
                try { ApplyClothing(avatar, slot, current, oldVariation); }
                catch (Exception) { }
                Debug.LogException(e);
                feedback = "기본 의상 장착 실패. Console 확인";
                return false;
            }
#else
            feedback = "Sunbox 미설치: 기본 의상을 장착할 수 없습니다.";
            return false;
#endif
        }

#if CAMPUS_SUNBOX_AVATAR
        // A starter item must be stable. It must not turn into whatever shop
        // garment happens to be worn when the inventory is reopened.
        // Previous patches could accidentally store a purchased garment in
        // baseClothes; prefer the pristine prefab or the two known retired
        // starter garments before falling back to such an entry.
        private bool IsListedShopClothing(SlotType slot, ClothingItem item)
        {
            if (item == null) return false;
            foreach (StyleShopItem shopItem in catalog)
            {
                if (shopItem.Clothing == null ||
                    ToSlot(shopItem.Category) != slot ||
                    shopItem.Category == StyleShopCategory.Effect) continue;
                if (string.Equals(shopItem.Clothing.Name, item.Name,
                    StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private ClothingItem ResolveStarterClothing(AvatarCustomization avatar,
            SlotType slot, int index)
        {
            if (avatar == null) return null;
            string pinned = index >= 0 && index < starterNamesForModel.Length
                ? starterNamesForModel[index] : null;
            ClothingItem pinnedItem = FindUsableClothing(avatar, slot, pinned);
            if (pinnedItem != null && !IsListedShopClothing(slot, pinnedItem)) return pinnedItem;

            string saved = index >= 0 && index < baseClothes.Length
                ? baseClothes[index] : null;
            ClothingItem savedItem = FindUsableClothing(avatar, slot, saved);
            GameObject prefab = Resources.Load<GameObject>("TeamAvatar/LibraryAvatar");
            AvatarCustomization preset = prefab != null
                ? prefab.GetComponentInChildren<AvatarCustomization>(true) : null;
            ClothingItem prefabItem = null;
            if (preset != null)
            {
                ClothingItem original = preset.GetClothingItemFromSlot(slot);
                prefabItem = FindUsableClothing(avatar, slot,
                    original != null ? original.Name : null);
            }

            if (slot == SlotType.Top)
            {
                // A newly created account can start with a completely empty
                // Top slot in its saved appearance and on the prefab. The
                // retired shop TShirt is the real free Starter Top garment:
                // resolve it by stable Sunbox name, not the current slot.
                if (prefabItem != null && !IsListedShopClothing(slot, prefabItem))
                    return prefabItem;
                if (savedItem != null && !IsListedShopClothing(slot, savedItem))
                    return savedItem;
                ClothingItem originalTop = FindUsableClothing(avatar, slot, "TShirt");
                if (originalTop != null) return originalTop;
            }
            else if (slot == SlotType.Bottom)
            {
                // An old shop patch may have captured Tracksuit Pants as the
                // starter simply because that is what was worn at the time.
                // For the original bottom, use a real prefab/default garment.
                if (prefabItem != null && !IsListedShopClothing(slot, prefabItem))
                    return prefabItem;
                if (savedItem != null && !IsListedShopClothing(slot, savedItem))
                    return savedItem;
                ClothingItem originalPants = FindUsableClothing(avatar, slot, "Pants");
                if (originalPants != null) return originalPants;
                ClothingItem originalShorts = FindUsableClothing(avatar, slot, "Cargo Shorts");
                if (originalShorts != null) return originalShorts;
            }
            else
            {
                // Keep other categories' existing starter behavior stable.
                if (savedItem != null && !IsListedShopClothing(slot, savedItem))
                    return savedItem;
                if (prefabItem != null && !IsListedShopClothing(slot, prefabItem))
                    return prefabItem;
            }
            if (slot == SlotType.Shoes)
                return FindUsableClothing(avatar, slot, "Basketball Shoes");

            // Do not call a currently worn shop garment a starter.
            ClothingItem current = avatar.GetClothingItemFromSlot(slot);
            bool female = avatar.CurrentGender == AvatarCustomization.AvatarGender.Female;
            if (Usable(current, slot, female) &&
                !IsListedShopClothing(slot, current)) return current;
            return null;
        }

        private static SlotType ToSlot(StyleShopCategory category)
        {
            switch (category)
            {
                case StyleShopCategory.Top: return SlotType.Top;
                case StyleShopCategory.Bottom: return SlotType.Bottom;
                case StyleShopCategory.Hat: return SlotType.Hat;
                case StyleShopCategory.Glasses: return SlotType.Glasses;
                default: return SlotType.Shoes;
            }
        }
        private static bool Usable(ClothingItem item, SlotType slot, bool female) =>
            item != null && !item.IsEmpty && item.SlotType == slot &&
            (female ? item.FemaleMesh != null : item.MaleMesh != null);
        private static ClothingItem FindUsableClothing(AvatarCustomization avatar, SlotType slot, string name)
        {
            if (string.IsNullOrEmpty(name) || avatar.AvatarReferences == null ||
                avatar.AvatarReferences.AvailableClothingItems == null) return null;
            bool female = avatar.CurrentGender == AvatarCustomization.AvatarGender.Female;
            foreach (var candidate in avatar.AvatarReferences.AvailableClothingItems)
                if (Usable(candidate, slot, female) &&
                    string.Equals(candidate.Name, name, StringComparison.Ordinal)) return candidate;
            return null;
        }
        private ClothingItem FirstUsableClothing(AvatarCustomization avatar, SlotType slot)
        {
            if (avatar.AvatarReferences == null ||
                avatar.AvatarReferences.AvailableClothingItems == null) return null;
            bool female = avatar.CurrentGender == AvatarCustomization.AvatarGender.Female;
            foreach (var candidate in avatar.AvatarReferences.AvailableClothingItems)
                if (Usable(candidate, slot, female) && !IsListedShopClothing(slot, candidate)) return candidate;
            return null;
        }
        private static void ApplyClothing(AvatarCustomization avatar, SlotType slot, ClothingItem item, int variation)
        {
            if (item != null)
            {
                avatar.AttachClothingItem(item, Mathf.Clamp(variation, 0,
                    Mathf.Max(0, (item.Variations != null ? item.Variations.Length : 0) - 1)));
                return;
            }
            // A null Hat or Glasses removes the accessory; do not leave the body naked.
            if (slot == SlotType.Hat) avatar.ClothingItemHat = null;
            else if (slot == SlotType.Glasses) avatar.ClothingItemGlasses = null;
            else if (slot == SlotType.Top) avatar.ClothingItemTop = null;
            else if (slot == SlotType.Bottom) avatar.ClothingItemBottom = null;
            else if (slot == SlotType.Shoes) avatar.ClothingItemShoes = null;
            avatar.UpdateClothing();
        }
#endif

        private void Save()
        {
            if (!IsSignedIn) return;
            var data = new LocalSave
            {
                equippedFx = legacyEffects,
                baseClothes = (string[])baseClothes.Clone()
            };
            PlayerPrefs.SetString(KeyPrefix + currentUser, JsonUtility.ToJson(data));
            PlayerPrefs.Save();
        }
        private void Load()
        {
            if (string.IsNullOrEmpty(currentUser)) return;
            string json = PlayerPrefs.GetString(KeyPrefix + currentUser, "");
            if (string.IsNullOrEmpty(json)) return;
            try
            {
                LocalSave saved = JsonUtility.FromJson<LocalSave>(json);
                if (saved == null) return;
                if (saved.equippedFx != null)
                {
                    var selected = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string id in saved.equippedFx)
                        if (ShopWallet.EffectBit(id) != 0) selected.Add(id);
                    legacyEffects = new List<string>(selected).ToArray();
                }
                if (saved.baseClothes != null)
                    Array.Copy(saved.baseClothes, baseClothes,
                        Mathf.Min(saved.baseClothes.Length, baseClothes.Length));
            }
            catch (ArgumentException e)
            {
                Debug.LogWarning("[Style SHOP] Ignoring invalid local outfit settings: " + e.Message);
            }
        }

        private void EnsureStyles()
        {
            if (nameStyle != null) return;
            nameStyle = new GUIStyle(GUI.skin.label)
            { fontSize = 15, fontStyle = FontStyle.Bold, wordWrap = true };
            nameStyle.normal.textColor = Color.white;
            detailStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
            detailStyle.normal.textColor = new Color(.85f, .89f, .96f);
            buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 13 };
        }
        private void OnGUI()
        {
            if (!IsSignedIn || !player || player.currentSpace != Portal.Space.Library) return;
            EnsureStyles();
            if (!isOpen)
            {
                if (!IsNear(nearestNpc) || AccountGate.LobbyOverlayOwnsInput ||
                    player.GetComponent<LibraryInventoryUI>()?.IsOpen == true ||
                    player.GetComponent<LibraryAvatarCustomizerUI>()?.IsOpen == true)
                    return;
                GUI.Box(new Rect(Mathf.Max(10, Screen.width * .5f - 145),
                    Mathf.Max(0, Screen.height - 76), 290, 48),
                    "F  스타일 SHOP NPC와 대화");
                return;
            }

            float width = Mathf.Min(640f, Screen.width - 24f);
            float height = Mathf.Min(650f, Screen.height - 24f);
            Rect panel = new Rect((Screen.width - width) * .5f,
                (Screen.height - height) * .5f, width, height);
            GUI.Box(panel, "STYLE SHOP  |  F / ESC 닫기");
            if (GUI.Button(new Rect(panel.xMax - 49, panel.y + 7, 35, 27), "X"))
                SetOpen(false);
            GUI.Label(new Rect(panel.x + 18, panel.y + 35, panel.width - 36, 23),
                "코인으로 구매한 상품은 계정의 인벤토리에 저장됩니다.", detailStyle);
            GUI.Label(new Rect(panel.x + 18, panel.y + 60, panel.width - 36, 23),
                BalanceLabel + "   ·   보유 상품 " + OwnedCount, detailStyle);
            using (new GuiEnabledScope(!busy))
                if (GUI.Button(new Rect(panel.xMax - 110f, panel.y + 57f, 90f, 28f), "새로고침"))
                    RefreshWallet();

            StyleShopCategory[] categories =
            {
                StyleShopCategory.Top, StyleShopCategory.Bottom, StyleShopCategory.Hat,
                StyleShopCategory.Glasses, StyleShopCategory.Shoes, StyleShopCategory.Effect
            };
            string[] titles = { "상의", "하의", "모자", "안경", "신발", "특수효과" };
            float buttonWidth = (panel.width - 42f) / 3f;
            for (int i = 0; i < categories.Length; i++)
            {
                float x = panel.x + 15f + (i % 3) * (buttonWidth + 6f);
                float y = panel.y + 96f + (i / 3) * 39f;
                Color old = GUI.backgroundColor;
                if (selectedCategory == categories[i]) GUI.backgroundColor = new Color(.48f, .8f, 1f);
                int categoryCount = 0;
                foreach (StyleShopItem availableItem in catalog)
                    if (availableItem.Category == categories[i]) categoryCount++;
                if (GUI.Button(new Rect(x, y, buttonWidth, 32f),
                    titles[i] + " (" + categoryCount + ")", buttonStyle))
                {
                    selectedCategory = categories[i];
                    scrollPosition = Vector2.zero;
                }
                GUI.backgroundColor = old;
            }

            int matches = 0;
            foreach (StyleShopItem item in catalog)
                if (item.Category == selectedCategory) matches++;
            // Keep the footer visible on shorter Editor Game views and use a
            // scrollable list instead of clipping or overlapping row four.
            Rect viewport = new Rect(panel.x + 14f, panel.y + 191f,
                panel.width - 28f, Mathf.Max(110f, panel.height - 286f));
            float contentHeight = Mathf.Max(viewport.height - 2f, matches * 74f + 4f);
            scrollPosition = GUI.BeginScrollView(viewport, scrollPosition,
                new Rect(0, 0, viewport.width - 18f, contentHeight));
            int shown = 0;
            foreach (StyleShopItem item in catalog)
            {
                if (item.Category != selectedCategory) continue;
                if (shown >= StyleShopCatalog.MaxPerCategory) break;
                float y = shown * 74f + 3f;
                shown++;
                Rect row = new Rect(0f, y, viewport.width - 24f, 66f);
                GUI.Box(row, "");
                // Only real per-item previews / individual effect icons are shown.
                // No generic clothing silhouette and no empty icon frame.
                bool hasIcon = StyleShopIcons.Get(item) != null;
                if (hasIcon)
                {
                    Rect icon = new Rect(row.x + 7f, row.y + 5f, 56f, 56f);
                    GUI.Box(icon, "");
                    StyleShopIcons.Draw(new Rect(icon.x + 2f, icon.y + 2f,
                        icon.width - 4f, icon.height - 4f), item);
                }
                float nameX = hasIcon ? 71f : 12f;
                float textWidth = Mathf.Max(48f, row.width - (hasIcon ? 204f : 145f));
                GUI.Label(new Rect(row.x + nameX, row.y + 6f,
                    textWidth, 28f), item.Name, nameStyle);
                GUI.Label(new Rect(row.x + nameX, row.y + 36f,
                    textWidth, 24f), PriceLabel(item.Id), detailStyle);
                Rect button = new Rect(row.xMax - 124f, row.y + 15f, 111f, 35f);
                bool already = Owns(item.Id);
                int price = Wallet?.PriceOf(item.Id) ?? 0;
                bool affordable = price > 0 && Wallet.coins >= price;
                string action = already ? "보유 중" : busy ? "확인 중…" : refreshFailed || price == 0
                    ? "조회 필요" : !affordable ? "코인 부족" : "구매";
                using (new GuiEnabledScope(item.Available && !already && !busy && !refreshFailed && affordable))
                    if (GUI.Button(button, action, buttonStyle))
                        _ = BuyAsync(item.Id);
            }
            if (shown == 0)
                GUI.Label(new Rect(12f, 20f, viewport.width - 30f, 48f),
                    "선택한 분류에 사용할 수 있는 Sunbox 아이템이 없습니다.", detailStyle);
            GUI.EndScrollView();
            GUI.Label(new Rect(panel.x + 18, panel.yMax - 80f,
                panel.width - 36, 43f), feedback, detailStyle);
            GUI.Label(new Rect(panel.x + 18, panel.yMax - 33f,
                panel.width - 36, 22f), "I키 → 해당 상품 분류 → 우클릭 장착", detailStyle);
        }
        private readonly struct GuiEnabledScope : IDisposable
        {
            readonly bool oldEnabled;
            public GuiEnabledScope(bool enabled) { oldEnabled = GUI.enabled; GUI.enabled = enabled; }
            public void Dispose() { GUI.enabled = oldEnabled; }
        }
        private void OnDestroy()
        {
            SetOpen(false);
            if (visualEffects != null) visualEffects.Destroy();
            if (Instance == this) Instance = null;
        }
    }
}
