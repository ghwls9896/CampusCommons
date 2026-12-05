using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using CampusCommons.Quiz;
using UnityEngine;

namespace CampusCommons.Account
{
    [Serializable] public sealed class EscapeSheet
    {
        public string prompt;
        public string[] options;
        public int correct_index = -1;
        public int source_page;
        public string source_quote;
    }

    [Serializable] public sealed class EscapeSheets
    {
        public string difficulty;
        public int total_pages;
        public EscapeSheet[] questions;

        public bool Complete(string level, int count) =>
            difficulty == level && total_pages > 0 && questions?.Length == count &&
            questions.All(q => q != null && !string.IsNullOrWhiteSpace(q.prompt) &&
                !string.IsNullOrWhiteSpace(q.source_quote) && q.source_page >= 1 && q.source_page <= total_pages &&
                q.correct_index >= 0 && q.correct_index < 4 && q.options?.Length == 4 &&
                q.options.All(x => !string.IsNullOrWhiteSpace(x)) && q.options.Distinct().Count() == 4) &&
            questions.Select(q => q.prompt).Distinct().Count() == count;
    }

    public sealed partial class AccountSession
    {
        public CancellationToken EscapeSessionLifetime => lifetime.Token;

        static readonly HttpClient EscapeClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(300),
            MaxResponseContentBufferSize = 64 * 1024
        };

        public async Task<EscapeSheets> PrepareEscapeAsync(byte[] pdf, string level, string range, CancellationToken ct)
        {
            int expected = generation;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
            await EnsureFreshAsync(linked.Token);
            Current(expected, linked.Token);
            if (!IsAuthenticated) throw new AccountException(401, "not_signed_in");
            using var request = new HttpRequestMessage(HttpMethod.Post,
                QuizDuelBaseUrl + "/v1/escape/quizzes?difficulty=" + level + range);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            request.Content = new ByteArrayContent(pdf);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            using var response = await EscapeClient.SendAsync(request, linked.Token);
            string body = await response.Content.ReadAsStringAsync();
            Current(expected, linked.Token);
            if (!response.IsSuccessStatusCode)
                throw new System.IO.InvalidDataException(JsonUtility.FromJson<QuizErrorEnvelope>(body)?.error?.message
                    ?? "출제 서버에 연결할 수 없습니다.");
            return JsonUtility.FromJson<EscapeSheets>(body);
        }
    }
}
