using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using CampusCommons.Account;
using UnityEngine;

namespace CampusCommons.Quiz
{
    [Serializable] public sealed class QuizSeatAdmission
    {
        public string ticket;
        public long account_expires_at;
        public QuizDuelState state;
    }

    [Serializable] public sealed class QuizDuelState
    {
        public string phase, round_id, message, difficulty_mode;
        public int self_slot, target_level, remaining_ms, results_elapsed_ms;
        public bool can_upload;
        public QuizDuelPlayer[] players;
        public QuizDuelQuestion question;
        public QuizDuelResult[] results;
        public QuizDuelReview[] review;

        public string DifficultyLabel
        {
            get
            {
                switch (difficulty_mode)
                {
                    case "account": return "공통 난이도 Lv." + target_level;
                    case "standard": return "기본 3단계 난이도";
                    default: return "객관식 · 단답형 · 서술형";
                }
            }
        }

        public QuizDuelPlayer Self => Array.Find(players, p => p != null && p.slot == self_slot);
    }

    [Serializable] public sealed class QuizFinaleLook
    {
        public int version, rewards, shop_effects;
        public CampusCommons.Multiplayer.LobbyAppearance outfit;

        internal static QuizFinaleLook Capture(Transform avatar)
        {
            var outfit = new CampusCommons.Multiplayer.LobbyAvatarStyle(avatar).Capture();
            if (outfit == null)
                outfit = new CampusCommons.Multiplayer.LobbyAppearance {
                    items = new[] {"","","","",""}, colors = new int[5]
                };
            return new QuizFinaleLook {
                version = 1, outfit = outfit,
                rewards = CampusCommons.TeamProgression.CosmeticEquipmentState.Instance?.FinaleRewards ?? 0,
                shop_effects = CampusCommons.TeamShop.StyleShopRuntime.Instance?.FinaleEffects ?? 0
            };
        }
    }

    [Serializable] public sealed class QuizDuelPlayer
    {
        public int slot, level;
        public string nickname;
        public bool ready, finished;
        public QuizFinaleLook look;
    }

    [Serializable] public sealed class QuizDuelQuestion
    {
        public int level;
        public string answer_type, prompt;
        public string[] options;
    }

    [Serializable] public sealed class QuizDuelResult
    {
        public int slot, score, correct, elapsed_ms, max_points, xp, account_xp;
        public string nickname, reward_status;
        public float accuracy, accuracy_percent, earned_points;
        public QuizDuelStage[] stages;
    }

    [Serializable] public class QuizDuelStage
    {
        public int level, score, elapsed_ms, max_points, xp;
        public float accuracy_percent, earned_points;
    }

    [Serializable] public sealed class QuizDuelReview : QuizDuelStage
    {
        public int source_page;
        public string prompt, answer, model_answer, explanation, feedback;
    }

    [Serializable] internal sealed class QuizDuelAnswer
    {
        public string round_id, text;
        public int level, choice;
    }

    internal static class QuizDuelApi
    {
        static readonly HttpClient Client = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false
        }) { Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = 256 * 1024 };

        internal static async Task<QuizDuelState> Request(string ticket, HttpMethod method, string path,
            byte[] body, string contentType, CancellationToken token, QuizFinaleLook look = null)
        {
            using (var request = new HttpRequestMessage(method, AccountSession.QuizDuelBaseUrl + "/v1/duel/" + path))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);
                if (look != null)
                    request.Headers.Add("X-Quiz-Look", Convert.ToBase64String(
                        System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(look))));
                if (body != null)
                {
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
                }
                using (var reply = await Client.SendAsync(request, token))
                {
                    string json = await reply.Content.ReadAsStringAsync();
                    token.ThrowIfCancellationRequested();
                    if (!reply.IsSuccessStatusCode)
                    {
                        QuizErrorEnvelope envelope = null;
                        try { envelope = JsonUtility.FromJson<QuizErrorEnvelope>(json); }
                        catch (ArgumentException) { }
                        throw new QuizDuelFailure((int)reply.StatusCode,
                            envelope?.error?.message ?? "퀴즈 서버에 연결할 수 없습니다.");
                    }
                    if (method == HttpMethod.Delete) return null;
                    var state = JsonUtility.FromJson<QuizDuelState>(json);
                    if (state == null || string.IsNullOrEmpty(state.phase) || state.players == null ||
                        state.self_slot < 0 || state.self_slot > 1 || state.Self == null)
                        throw new QuizDuelFailure(502, "퀴즈 상태를 다시 확인하고 있습니다.");
                    return state;
                }
            }
        }
    }

    internal sealed class QuizDuelFailure : Exception
    {
        public readonly int Status;
        public QuizDuelFailure(int status, string message) : base(message) { Status = status; }
    }
}
