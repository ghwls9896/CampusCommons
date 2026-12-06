using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace CampusCommons.Account
{
    public sealed partial class AccountSession
    {
        internal async Task AuthorizeLiarAsync(UnityWebRequest request, CancellationToken ct)
        {
            if (!request.url.StartsWith(QuizDuelBaseUrl + "/v1/liar/api/", StringComparison.Ordinal)
                || !HasSession || RecoveryPending || Profile == null || Profile.user_id != UserId)
                throw new AccountException(401, "not_signed_in");
            int expected = generation;
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
            await EnsureFreshAsync(scope.Token);
            Current(expected, scope.Token);
            if (!IsAuthenticated) throw new AccountException(401, "not_signed_in");
            request.redirectLimit = 0;
            request.SetRequestHeader("Authorization", "Bearer " + access);
        }
    }
}
