using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using CampusCommons.Multiplayer;

namespace CampusCommons.LiarGame
{
    /// <summary>
    /// FastAPI client for the current Python PDF liar game.
    /// Keeps the Python backend as the source of truth for all game state.
    /// </summary>
    public sealed class LiarGameBackend : MonoBehaviour
    {
        [SerializeField, Range(15, 300)] private int timeoutSeconds = 240;
        public string BaseUrl => Account.AccountSession.QuizDuelBaseUrl + "/v1/liar";
        public string Code { get; private set; }
        public bool Guest { get; private set; }
        public string SessionId { get; private set; }
        private string roundId;
        public bool HasSession => !string.IsNullOrEmpty(SessionId);

        [Serializable]
        public class UploadResponse
        {
            public string session_id;
            public string filename, code;
            public int pages;
            public string[] concepts;
            public string excerpt;
        }

        [Serializable]
        public class StartResponse : NextResponse
        {
            public string[] names;
            public string code, session_id;
            public bool guest, waiting;
            public string round_id;
            public NpcMessage[] previous_lines;
            public int total_turns;
        }

        [Serializable]
        public class NpcMessage
        {
            public int speaker;
            public int round;
            public string text;
        }

        [Serializable]
        public class NextResponse
        {
            public bool done, preparing;
            public string chat, extra;
            public int progress, turn, remaining_ms, chat_revision;
            public NpcMessage[] lines;
            public VoteResponse result;
        }

        [Serializable]
        public class VoteResponse
        {
            public bool correct, timed_out;
            public int chosen, account_xp;
            public string reward_status;
            public string chosen_name;
            public int liar;
            public string liar_name;
            public string concept;
            public string liar_concept;
            public string common_explanation;
            public string liar_explanation;
            public string difference;
        }

        [Serializable]
        private class StartBody
        {
            public string session_id;
            public string first_concept;
            public string second_concept;
        }
        [Serializable] private class TurnBody { public string session_id; public string round_id; public int progress, turn; }
        [Serializable] private class VoteBody { public string session_id; public string round_id; public int candidate, turn; }
        [Serializable] private class ErrorBody { public string detail; }

        public void UploadPdf(string filePath, Action<UploadResponse> onSuccess, Action<string> onError, int first = 0, int last = 0)
        {
            StartCoroutine(UploadPdfRoutine(filePath, onSuccess, onError, first, last));
        }

        public void StartGame(string firstConcept, string secondConcept, Action<StartResponse> onSuccess, Action<string> onError)
        {
            if (!EnsureSession(onError)) return;
            StartCoroutine(PostJson("/api/start", JsonUtility.ToJson(new StartBody
            {
                session_id = SessionId, first_concept = firstConcept, second_concept = secondConcept
            }), json => Accept(json, onSuccess, onError), onError));
        }

        public void StartGame(Action<StartResponse> onSuccess, Action<string> onError)
        {
            if (!EnsureSession(onError)) return;
            var json = JsonUtility.ToJson(new SessionRequest { session_id = SessionId });
            StartCoroutine(PostJson("/api/start", json, value => Accept(value, onSuccess, onError), onError, 300));
        }

        [Serializable] private class SessionRequest { public string session_id; }

        internal int Turn { get; set; } = 1;
        internal LobbyAvatarStyle LocalStyle { get; set; }
        internal int PhysicalSeat { get; set; }
        private string SeatQuery => PhysicalSeat >= 7 && PhysicalSeat <= 10 ? "?seat=" + PhysicalSeat : "";

        public void OpenRoom(Action<StartResponse> success, Action<string> failure)
        {
            StartCoroutine(PostJson("/api/team-room" + SeatQuery, "{}", json => {
                var room = JsonUtility.FromJson<StartResponse>(json);
                if (string.IsNullOrEmpty(room?.session_id) || string.IsNullOrEmpty(room.code))
                {
                    failure("방 코드를 받지 못했습니다. 다시 시도해 주세요.");
                    return;
                }
                nextSeatRead = 0;
                SessionId = room.session_id;
                Code = room.code;
                Guest = false;
                roundId = null;
                success(room);
            }, failure));
        }

        [Serializable] internal class SeatLook
        {
            public LobbyAppearance appearance;
            public int back_rewards, shop_fx_mask;
        }

        [Serializable] internal class SeatMap
        {
            public int own_seat, host_seat;
            public string[] names;
            public int[] levels;
            public SeatLook[] looks;
            public string chat;
            public int chat_revision;
        }
        [Serializable] private class AppearanceUpdate { public string session_id; public LobbyAppearance appearance; }
        [Serializable] private class SeatVisit { public string session_id, visit; }
        private readonly string visitId = Guid.NewGuid().ToString("N");
        internal event Action<SeatMap> SeatsChanged;
        internal bool PreparingChat { get; set; }
        private bool readingSeats;
        private float nextSeatRead;

        private void Update()
        {
            if (!HasSession || SeatsChanged == null || readingSeats || Time.unscaledTime < nextSeatRead) return;
            readingSeats = true;
            nextSeatRead = Time.unscaledTime + (PreparingChat ? .75f : 2f);
            string sid = SessionId;
            var look = LocalStyle?.Capture();
            var body = look == null ? JsonUtility.ToJson(new SessionRequest { session_id = sid })
                : JsonUtility.ToJson(new AppearanceUpdate { session_id = sid, appearance = look });
            StartCoroutine(PostJson("/api/seats", body, json => {
                readingSeats = false;
                var map = JsonUtility.FromJson<SeatMap>(json);
                if (sid == SessionId && map?.names?.Length == 4 && map.own_seat >= 7 && map.own_seat <= 10)
                    SeatsChanged?.Invoke(map);
            }, _ => readingSeats = false, 10));
        }

        internal void LeaveSeat()
        {
            var gate = Account.AccountGate.Instance;
            if (!Guest || !HasSession || !gate || !gate.Ready) return;
            var json = JsonUtility.ToJson(new SeatVisit { session_id = SessionId, visit = visitId });
            gate.StartCoroutine(PostJson("/api/leave-seat", json, _ => {}, _ => {}, 5, gate.destroyCancellationToken));
        }

        [Serializable] private class Invitation { public string code, visit; public bool team = true; }
        public void Join(string code, Action<StartResponse> onSuccess, Action<string> onError)
        {
            StartCoroutine(PostJson("/api/join" + SeatQuery, JsonUtility.ToJson(new Invitation { code = code.Trim(), visit = visitId }),
                json => Accept(json, onSuccess, onError), onError));
        }

        [Serializable] private class Message { public string session_id, round_id, text; public int turn; }
        public void Chat(string text, Action<NextResponse> success, Action<string> failure)
        {
            StartCoroutine(PostJson("/api/chat", JsonUtility.ToJson(new Message {
                session_id = SessionId, round_id = roundId ?? "", turn = Turn, text = text
            }), json => success(JsonUtility.FromJson<NextResponse>(json)), failure, 10));
        }

        public void Poll(Action<NextResponse> success, Action<string> failure)
        {
            StartCoroutine(PostJson("/api/state", JsonUtility.ToJson(new TurnBody {
                session_id = SessionId, round_id = roundId, turn = Turn
            }), json => success(JsonUtility.FromJson<NextResponse>(json)), failure, 10));
        }

        public void Again(Action<NextResponse> success, Action<string> failure)
        {
            if (!EnsureRound(failure) || Guest) return;
            StartCoroutine(PostJson("/api/again", JsonUtility.ToJson(new TurnBody {
                session_id = SessionId, round_id = roundId, turn = Turn
            }), json => success(JsonUtility.FromJson<NextResponse>(json)), failure, 10));
        }

        private void Accept(string json, Action<StartResponse> onSuccess, Action<string> onError)
        {
                var response = JsonUtility.FromJson<StartResponse>(json);
                if (response != null && response.waiting && !string.IsNullOrEmpty(response.session_id)
                    && !string.IsNullOrEmpty(response.code))
                {
                    if (SessionId != response.session_id) nextSeatRead = 0;
                    SessionId = response.session_id;
                    Code = response.code;
                    Guest = response.guest;
                    roundId = null;
                    onSuccess(response);
                    return;
                }
                if (response == null || string.IsNullOrEmpty(response.round_id) || response.progress < 1 || response.progress > 7
                    || response.names?.Length != 6 || response.lines?.Length != 6 || response.total_turns != 6)
                {
                    onError?.Invoke("검증된 참가자 발언 여섯 개를 받지 못했습니다.");
                    return;
                }
                for (int index = 0; index < response.lines.Length; index++)
                {
                    var line = response.lines[index];
                    if (line == null || line.speaker != index || line.round != response.turn
                        || string.IsNullOrWhiteSpace(line.text) || string.IsNullOrWhiteSpace(response.names[index]))
                    {
                        onError?.Invoke("참가자 또는 발언 순서가 올바르지 않습니다.");
                        return;
                    }
                }
                if (!string.IsNullOrEmpty(response.session_id) && SessionId != response.session_id)
                {
                    nextSeatRead = 0;
                    SessionId = response.session_id;
                }
                Code = response.code;
                Guest = response.guest;
                roundId = response.round_id;
                onSuccess?.Invoke(response);
        }

        public void AcknowledgeTurn(int progress, Action<NextResponse> onSuccess, Action<string> onError)
        {
            if (!EnsureRound(onError)) return;
            StartCoroutine(PostJson("/api/next", JsonUtility.ToJson(new TurnBody
            {
                session_id = SessionId, round_id = roundId, turn = Turn, progress = progress
            }), json =>
            {
                var response = JsonUtility.FromJson<NextResponse>(json);
                if (response == null || response.progress != progress || response.done != (progress == 7))
                {
                    onError?.Invoke("서버에서 발언 순서를 확인하지 못했습니다.");
                    return;
                }
                onSuccess?.Invoke(response);
            }, onError, 10));
        }

        public void Vote(int candidate, Action<VoteResponse> onSuccess, Action<string> onError)
        {
            if (!EnsureRound(onError)) return;
            StartCoroutine(PostJson("/api/vote", JsonUtility.ToJson(new VoteBody
            {
                session_id = SessionId, round_id = roundId, turn = Turn, candidate = candidate
            }), json =>
            {
                var response = JsonUtility.FromJson<VoteResponse>(json);
                if (response == null || (!response.timed_out && response.chosen < 0) || response.chosen >= 6 || response.liar < 0 || response.liar >= 6
                    || string.IsNullOrWhiteSpace(response.liar_name) || string.IsNullOrWhiteSpace(response.chosen_name)
                    || string.IsNullOrWhiteSpace(response.concept) || string.IsNullOrWhiteSpace(response.liar_concept)
                    || string.IsNullOrWhiteSpace(response.common_explanation)
                    || string.IsNullOrWhiteSpace(response.liar_explanation) || string.IsNullOrWhiteSpace(response.difference))
                {
                    onError?.Invoke("투표 결과 응답을 해석하지 못했습니다.");
                    return;
                }
                onSuccess?.Invoke(response);
            }, onError));
        }

        private bool EnsureRound(Action<string> onError)
        {
            if (HasSession && !string.IsNullOrEmpty(roundId)) return true;
            onError?.Invoke("먼저 게임을 시작해야 합니다.");
            return false;
        }

        private bool EnsureSession(Action<string> onError)
        {
            if (HasSession) return true;
            onError?.Invoke("먼저 PDF 또는 예제를 불러와야 합니다.");
            return false;
        }

        private IEnumerator UploadPdfRoutine(string filePath, Action<UploadResponse> onSuccess, Action<string> onError, int first, int last)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                onError?.Invoke("PDF 경로를 확인하세요. 파일이 존재하지 않습니다.");
                yield break;
            }
            if (!filePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                onError?.Invoke("PDF 파일만 업로드할 수 있습니다.");
                yield break;
            }
            var info = new FileInfo(filePath);
            if (info.Length > Quiz.QuizDocument.MaxBytes)
            {
                onError?.Invoke("PDF 용량은 10MB 이하여야 합니다.");
                yield break;
            }

            byte[] bytes;
            try { bytes = File.ReadAllBytes(filePath); }
            catch (Exception e)
            {
                onError?.Invoke("파일을 읽을 수 없습니다: " + e.Message);
                yield break;
            }

            var query = new System.Collections.Generic.List<string> { "model_select=true" };
            if (first > 0) query.Add($"start_page={first}&end_page={last}");
            if (HasSession && !Guest && string.IsNullOrEmpty(roundId))
                query.Add("session_id=" + UnityWebRequest.EscapeURL(SessionId));
            string url = BaseUrl + "/api/upload" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(bytes);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/pdf");
                request.timeout = timeoutSeconds;
                var gate = Account.AccountGate.Instance;
                if (!gate || !gate.Ready) { onError?.Invoke("먼저 로그인해 주세요."); yield break; }
                var authorization = gate.Session.AuthorizeLiarAsync(request, destroyCancellationToken);
                while (!authorization.IsCompleted) yield return null;
                if (!authorization.IsCompletedSuccessfully) { onError?.Invoke("로그인을 확인해 주세요."); yield break; }
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke(ReadError(request));
                    yield break;
                }
                UploadResponse response;
                try { response = JsonUtility.FromJson<UploadResponse>(request.downloadHandler.text); }
                catch (Exception e) { onError?.Invoke("업로드 응답 파싱 실패: " + e.Message); yield break; }
                if (response == null || string.IsNullOrWhiteSpace(response.session_id))
                {
                    onError?.Invoke("서버가 session_id를 반환하지 않았습니다.");
                    yield break;
                }
                SessionId = response.session_id;
                Code = response.code;
                Guest = false;
                roundId = null;
                onSuccess?.Invoke(response);
            }
        }

        private IEnumerator PostJson(string path, string json, Action<string> onSuccess, Action<string> onError, int requestTimeout = 0, System.Threading.CancellationToken? lifetime = null)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            using (var request = new UnityWebRequest(BaseUrl + path, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
                request.timeout = requestTimeout > 0 ? requestTimeout : timeoutSeconds;
                var gate = Account.AccountGate.Instance;
                if (!gate || !gate.Ready) { onError?.Invoke("먼저 로그인해 주세요."); yield break; }
                var authorization = gate.Session.AuthorizeLiarAsync(request, lifetime ?? destroyCancellationToken);
                while (!authorization.IsCompleted) yield return null;
                if (!authorization.IsCompletedSuccessfully) { onError?.Invoke("로그인을 확인해 주세요."); yield break; }
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke(ReadError(request));
                    yield break;
                }
                try { onSuccess?.Invoke(request.downloadHandler.text); }
                catch (Exception e) { onError?.Invoke("응답 처리 실패: " + e.Message); }
            }
        }

        private static string ReadError(UnityWebRequest request)
        {
            var raw = request.downloadHandler != null ? request.downloadHandler.text : "";
            string detail = raw;
            try
            {
                var parsed = JsonUtility.FromJson<ErrorBody>(raw);
                if (parsed != null && !string.IsNullOrEmpty(parsed.detail)) detail = parsed.detail;
            }
            catch { /* FastAPI validation errors can contain arrays; keep the raw response. */ }
            if (string.IsNullOrWhiteSpace(detail)) detail = request.error;
            return detail;
        }
    }
}
