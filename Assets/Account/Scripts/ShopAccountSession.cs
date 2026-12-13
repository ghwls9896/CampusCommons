using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CampusCommons.Account
{
    [Serializable]
    public sealed class ShopProduct
    {
        public string id;
        public int price;
    }

    [Serializable]
    public sealed class ShopWallet
    {
        public string user_id;
        public long coins = -1;
        public int shop_fx_mask = -1, equipped_mask = -1;
        public long equipment_version = -1;
        public bool legacy_shop_fx_pending;
        public string[] owned;
        public ShopProduct[] products;

        public bool Owns(string id) => Array.IndexOf(owned, id) >= 0;

        public static int EffectBit(string id)
        {
            switch (id)
            {
                case "fx:cyan_orbits": return 1;
                case "fx:violet_stars": return 2;
                case "fx:golden_halo": return 4;
                case "fx:silver_sparks": return 8;
                default: return 0;
            }
        }

        public bool HasEffect(string id) => (shop_fx_mask & EffectBit(id)) != 0;

        public int PriceOf(string id)
        {
            foreach (var product in products)
                if (product.id == id) return product.price;
            return 0;
        }

        internal bool IsValidFor(string user)
        {
            if (user_id != user || coins < 0 || owned == null || products == null) return false;
            if (equipment_version < 0 || shop_fx_mask < 0 || shop_fx_mask > 15 ||
                equipped_mask < 0 || equipped_mask >= (1 << 11)) return false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var product in products)
                if (product == null || string.IsNullOrEmpty(product.id) ||
                    product.price <= 0 || !ids.Add(product.id)) return false;
            int ownedMask = 0;
            foreach (string id in owned)
            {
                if (!ids.Remove(id)) return false;
                ownedMask |= EffectBit(id);
            }
            return (shop_fx_mask & ~ownedMask) == 0;
        }
    }

    public sealed partial class AccountSession
    {
        [Serializable] sealed class BuyRequest { public string p_item_id; }

        [Serializable] sealed class EffectRequest { public string p_item_id; public bool p_equipped; }
        [Serializable] sealed class ImportRequest { public string[] p_item_ids; }

        public ShopWallet Shop { get; private set; }
        internal int SessionGeneration => generation;

        public Task<ShopWallet> ReadShopAsync() => ShopCall("shop_read", new EmptyResponse());

        public Task<ShopWallet> BuyShopItemAsync(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) throw new ArgumentException(nameof(itemId));
            return ShopCall("shop_buy", new BuyRequest { p_item_id = itemId }, itemId);
        }

        public Task<ShopWallet> SetShopEffectAsync(string itemId, bool equipped)
        {
            if (ShopWallet.EffectBit(itemId) == 0) throw new ArgumentException(nameof(itemId));
            var body = new EffectRequest { p_item_id = itemId, p_equipped = equipped };
            return ShopCall("shop_set_effect", body, itemId, equipped);
        }

        internal Task<ShopWallet> ImportShopEffectsAsync(string[] itemIds) =>
            ShopCall("shop_import_effects", new ImportRequest { p_item_ids = itemIds });

        async Task<ShopWallet> ShopCall(string path, object body, string itemId = null, bool? equipped = null)
        {
            if (!HasSession || RecoveryPending || Profile == null || Profile.user_id != UserId)
                throw new AccountException(401, "not_signed_in");

            int expected = generation;
            var ct = lifetime.Token;
            await profileCalls.WaitAsync(ct);
            try
            {
                await EnsureFreshAsync(ct);
                Current(expected, ct);
                if (!IsAuthenticated) throw new AccountException(401, "not_signed_in");
                var result = await transport.SendAsync<ShopWallet>("POST", "/rest/v1/rpc/" + path, body, access, ct);
                Current(expected, ct);
                if (result == null || !result.IsValidFor(UserId) || (itemId != null && !result.Owns(itemId)))
                    throw new AccountException(502, "invalid_shop_response");
                if (equipped.HasValue && result.HasEffect(itemId) != equipped.Value)
                    throw new AccountException(502, "invalid_shop_response");
                Shop = result;
                Profile.coins = result.coins;
                Profile.shop_fx_mask = result.shop_fx_mask;
                Profile.equipped_mask = result.equipped_mask;
                Profile.equipment_version = result.equipment_version;
                Changed?.Invoke();
                return result;
            }
            catch (AccountException error) when (expected == generation && error.Status == 401)
            {
                Clear();
                throw;
            }
            finally { profileCalls.Release(); }
        }
    }
}
