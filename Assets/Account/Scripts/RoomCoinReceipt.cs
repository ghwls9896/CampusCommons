using System;
using System.Threading.Tasks;

namespace CampusCommons.Account
{
    public sealed partial class AccountSession
    {
        [Serializable] sealed class RoundCoinRequest { public string p_source, p_event; }
        [Serializable] internal sealed class RoundCoinReceipt { public string user_id; public int coins_awarded = -1; }

        // Reads the player's committed receipt. Rendering the result can never issue a reward.
        public async Task<int?> ReadRoundCoinsAsync(string expectedUser, string source, string roundId)
        {
            if (!IsAuthenticated || UserId != expectedUser || string.IsNullOrEmpty(roundId)) return null;
            var ct = lifetime.Token;
            int expected = generation;
            try
            {
                await EnsureFreshAsync(ct);
                Current(expected, ct);
                var request = new RoundCoinRequest {p_source = source, p_event = roundId};
                var receipt = await transport.SendAsync<RoundCoinReceipt>("POST", "/rest/v1/rpc/my_round_coins", request, access, ct);
                Current(expected, ct);
                if (receipt == null || receipt.user_id != expectedUser || receipt.coins_awarded < 0) return null;
                return receipt.coins_awarded;
            }
            catch (OperationCanceledException) { return null; }
            catch (AccountException) { return null; }
        }
    }
}
