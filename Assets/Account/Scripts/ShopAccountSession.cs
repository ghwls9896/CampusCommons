using System;
using System.Collections.Generic;
using System.Threading;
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
        public string[] owned;
        public ShopProduct[] products;

        public bool Owns(string id) => Array.IndexOf(owned, id) >= 0;

        public int PriceOf(string id)
        {
            foreach (var product in products)
                if (product.id == id) return product.price;
            return 0;
        }

        internal bool IsValidFor(string user)
        {
            if (user_id != user || coins < 0 || owned == null || products == null) return false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var product in products)
                if (product == null || string.IsNullOrEmpty(product.id) ||
                    product.price <= 0 || !ids.Add(product.id)) return false;
            foreach (string id in owned)
                if (!ids.Remove(id)) return false;
            return true;
        }
    }

    public sealed partial class AccountSession
    {
        [Serializable] sealed class BuyRequest { public string p_item_id; }

        readonly SemaphoreSlim shopCalls = new SemaphoreSlim(1, 1);
        public ShopWallet Shop { get; private set; }
        internal int SessionGeneration => generation;

        public Task<ShopWallet> ReadShopAsync() => ShopCall(null);

        public Task<ShopWallet> BuyShopItemAsync(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) throw new ArgumentException(nameof(itemId));
            return ShopCall(itemId);
        }

        async Task<ShopWallet> ShopCall(string itemId)
        {
            if (!HasSession || RecoveryPending || Profile == null || Profile.user_id != UserId)
                throw new AccountException(401, "not_signed_in");

            int expected = generation;
            var ct = lifetime.Token;
            await shopCalls.WaitAsync(ct);
            try
            {
                await EnsureFreshAsync(ct);
                Current(expected, ct);
                if (!IsAuthenticated) throw new AccountException(401, "not_signed_in");
                string path = itemId == null ? "shop_read" : "shop_buy";
                object body = itemId == null ? (object)new EmptyResponse() : new BuyRequest { p_item_id = itemId };
                var result = await transport.SendAsync<ShopWallet>("POST", "/rest/v1/rpc/" + path, body, access, ct);
                Current(expected, ct);
                if (result == null || !result.IsValidFor(UserId) || (itemId != null && !result.Owns(itemId)))
                    throw new AccountException(502, "invalid_shop_response");
                Shop = result;
                return result;
            }
            catch (AccountException error) when (expected == generation && error.Status == 401)
            {
                Clear();
                throw;
            }
            finally { shopCalls.Release(); }
        }
    }
}
