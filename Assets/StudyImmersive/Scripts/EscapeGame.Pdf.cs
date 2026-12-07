using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CampusCommons.Account;
using CampusCommons.Quiz;
using CampusCommons.LibraryCharacter;
using UnityEngine;

namespace CampusCommons.StudyImmersive
{
    public partial class EscapeGame
    {
        Mode difficulty;
        readonly QuizDocument document = new QuizDocument();
        EscapeSheets prepared;
        string owner, error, firstPage = "", lastPage = "";
        CancellationTokenSource pending;
        static int SheetCount(Mode mode) => mode == Mode.Medium || mode == Mode.Hard ? 7 : 5;
        static bool Timed(Mode mode) => mode == Mode.TimeAttack || mode == Mode.TimeAttackDark;
        static int QuestionCount(Mode mode) => Timed(mode) ? PoolSize : SheetCount(mode);
        // The deployed API's timeattack preset returns ten mixed questions.
        const string PoolPreset = "timeattack";
        const int PoolSize = 10;
        CancellationToken poolLifetime;
        int[] order;
        int[][] choices;
        int cycle = -1;
        int sourcePage;
        string answerError;
        bool rankedAtStart;
        bool Grading => prepared?.grading != null && !prepared.grading.IsCompleted;
        static readonly string[] RewardModes = { "easy", "medium", "hard", "bright", "dark" };
        AccountSession Session => AccountGate.Instance?.Session;
        bool Ready(Mode mode) => pending == null && mode == difficulty && prepared != null
            && (!prepared.finishRequested || prepared.practice) && OwnsPool && prepared.Complete(PoolPreset, PoolSize);
        bool OwnsPool => owner != null && owner == Session?.UserId && !poolLifetime.IsCancellationRequested;

        void ClearPreparation(bool keepPool = false)
        {
            pending?.Cancel();
            pending = null;
            order = null;
            choices = null;
            cycle = -1;
            if (keepPool && prepared != null && OwnsPool) return;
            prepared = null;
            document.Reset();
            error = owner = null;
            firstPage = lastPage = "";
        }

        async void Prepare(bool chooseFile)
        {
            if (pending != null || exitConfirm || !selecting) return;
            using var job = new CancellationTokenSource();
            pending = job;
            try
            {
                if (chooseFile)
                {
                    var path = await QuizPdfPicker.OpenAsync("", job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(path)) return;
                    prepared = null;
                    document.Select(path, new FileInfo(path).Length);
                }
                prepared = null;
                error = null;
                if (!document.CanInspect) throw new InvalidDataException(document.Warning);
                string range = "";
                if (firstPage != "" || lastPage != "")
                {
                    if (!int.TryParse(firstPage,out int a) || !int.TryParse(lastPage,out int b)
                        || a < 1 || b < a || b - a >= 80)
                        throw new InvalidDataException("시작과 끝 페이지를 입력해 80쪽 이내로 지정해 주세요.");
                    range = $"&start_page={a}&end_page={b}";
                }
                var account = Session;
                if (account == null || !account.HasSession) throw new InvalidDataException("로그인 후 다시 시도해 주세요.");
                owner = account.UserId;
                poolLifetime = account.EscapeSessionLifetime;
                var bytes = await File.ReadAllBytesAsync(document.Path, job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (bytes.Length != document.Bytes) throw new InvalidDataException("파일이 변경됐습니다. 다시 선택해 주세요.");
                var bundle = await account.PrepareEscapeAsync(bytes, PoolPreset, range, job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (bundle == null || !bundle.Complete(PoolPreset, PoolSize))
                    throw new InvalidDataException("문제 세트가 완성되지 않았습니다. 다시 준비해 주세요.");
                prepared = bundle;
            }
            catch (Exception ex)
            {
                if (!job.IsCancellationRequested)
                    error = ex is InvalidDataException ? ex.Message : "파일, 로그인 상태와 서버 연결을 확인한 뒤 다시 시도해 주세요.";
            }
            finally { if (pending == job) pending = null; }
        }

        // Shuffle the previous permutation. Ensure a different order even on an identity draw.
        static void Shuffle(int[] values)
        {
            bool moved = false;
            for (int i = values.Length-1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0,i+1);
                if (j == i) continue;
                (values[i],values[j]) = (values[j],values[i]);
                moved = true;
            }
            if (!moved) (values[0],values[1]) = (values[1],values[0]);
        }

        void PrepareCycle(int count)
        {
            int next = found/count;
            if (cycle == next) return;
            if (order == null)
            {
                order = new int[count];
                choices = new int[count][];
                for (int i=0;i<count;i++)
                {
                    order[i]=i;
                    choices[i]=new[]{0,1,2,3};
                }
            }
            int previous = cycle < 0 ? -1 : order[count-1];
            // The gateway shuffles and commits the ranked first pass before returning the pool.
            if (!prepared.ServerGraded || cycle >= 0) Shuffle(order);
            if (order[0]==previous)
            {
                int j=UnityEngine.Random.Range(1,count-1);
                (order[0],order[j])=(order[j],order[0]);
            }
            foreach (var permutation in choices) Shuffle(permutation);
            cycle=next;
        }

        CodeQuestions.Question[] OpenPdfSheet()
        {
            PrepareCycle(PoolSize);
            int index=order[found%PoolSize];
            var q=prepared.questions[index];
            sourcePage=q.source_page;
            var options=Array.ConvertAll(choices[index],i=>q.options[i]);
            int correct=Array.IndexOf(choices[index],q.correct_index);
            return new[] { new CodeQuestions.Question(q.prompt,options,correct) };
        }

        async Task GradeSheetAsync(int answer, int index)
        {
            var pool = prepared;
            var sheet = activeSheet;
            var slot = choices[index];
            var question = quizQuestions[quizIndex];
            var account = Session;
            try
            {
                var result = await account.AnswerEscapeAsync(pool.round_id, RewardModes[(int)currentMode], index, slot[answer], poolLifetime);
                if (result == null || result.correct_index < 0 || result.correct_index > 3 || result.selected < 0 || result.selected > 3)
                    throw new InvalidDataException("채점 결과를 확인할 수 없습니다.");
                pool.questions[index].correct_index = result.correct_index;
                if (pool != prepared || !IsAnswering || activeSheet != sheet) return;
                quizQuestions[quizIndex] = new CodeQuestions.Question(question.Prompt, question.Options, Array.IndexOf(slot, result.correct_index));
                ShowAnswerFeedback(result.selected == result.correct_index);
                if (IsTimeAttack && found == PoolSize - 1) SettleEscape(false);
            }
            catch (Exception ex)
            {
                if (pool == prepared && IsAnswering && activeSheet == sheet)
                    answerError = ex is InvalidDataException ? ex.Message : L("채점 연결을 확인하고 답을 다시 제출해 주세요.", "Check your connection and submit again.");
            }
        }

        void SettleEscape(bool escaped)
        {
            var pool = prepared;
            if (pool == null || !pool.ServerGraded || !pool.attempted || !OwnsPool) return;
            if (!pool.finishRequested)
            {
                pool.finishRequested = true;
                pool.escaped = escaped;
            }
            if (pool.settling == null || pool.settling.IsCompleted)
                pool.settling = SettleEscapeAsync(pool, Session, owner, poolLifetime);
        }

        async Task SettleEscapeAsync(EscapeSheets pool, AccountSession account, string user, CancellationToken ct)
        {
            pool.rewardMessage = L("계정 XP 확인 중…", "Checking account XP…");
            try
            {
                if (pool.grading != null) await pool.grading;
                var receipt = await account.FinishEscapeAsync(pool.round_id, pool.escaped, ct);
                if (receipt?.correct_indices?.Length != pool.questions.Length)
                    throw new InvalidDataException();
                if (Array.Exists(receipt.correct_indices, key => key < 0 || key > 3))
                    throw new InvalidDataException();
                for (int i = 0; i < pool.questions.Length; i++)
                    pool.questions[i].correct_index = receipt.correct_indices[i];
                pool.practice = true;
                pool.rewardMessage = receipt.reward_status == "confirmed"
                    ? L($"계정 XP +{receipt.account_xp}", $"Account XP +{receipt.account_xp}")
                    : L("계정 XP 지급을 아직 확인하지 못했습니다.", "Account XP has not been confirmed yet.");
                if (receipt.reward_status == "confirmed")
                {
                    _ = account.RefreshRewardProfileAsync(user);
                    var coins = await account.ReadRoundCoinsAsync(user, "escape", pool.round_id);
                    if (account.UserId != user || ct.IsCancellationRequested) return;
                    pool.rewardMessage += coins.HasValue
                        ? L($" · 코인 +{coins.Value}", $" · Coins +{coins.Value}")
                        : L(" · 코인은 상점 잔액에서 확인", " · Check your shop balance for coins");
                }
            }
            catch (Exception)
            {
                pool.rewardMessage = L("계정 XP 확인 실패 · 다시 확인해 주세요.", "Could not confirm XP. Check again.");
            }
        }

        void DrawPreparation()
        {
            Panel(new Rect(275,44,730,600), .97f);
            GUI.Label(new Rect(310,67,660,42),L("탈출방  ·  난이도 선택","ESCAPE ROOM  ·  Difficulty"),title);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !exitConfirm;
            for (int i = 0; i < 5; i++)
            {
                var mode = (Mode)i;
                string label = i==0 ? L("쉬움 · 5문제","Easy · 5") : i==1 ? L("보통 · 7문제","Medium · 7") : L("어려움 · 어둠 · 7문제","Hard · Dark · 7");
                if(i==3) label=L("밝은 타임어택 · 10문제 반복","Bright time attack · 10 repeating");
                if(i==4) label=L("어두운 타임어택 · 10문제 반복","Dark time attack · 10 repeating");
                var rect=i<3 ? new Rect(310+i*223,117,212,55) : new Rect(310+(i-3)*335,181,325,45);
                var previous = GUI.backgroundColor;
                if (difficulty == mode) GUI.backgroundColor = new Color(.39f,.88f,.77f);
                if (GUI.Button(rect,label,choice) && mode != difficulty)
                    difficulty=mode;
                GUI.backgroundColor = previous;
            }
            GUI.enabled = enabled && pending == null && !exitConfirm;
            GUI.Label(new Rect(310,251,408,30),L("페이지 범위 · 비워 두면 전체 (최대 80쪽)","Pages · Leave blank for all (up to 80)"),text);
            var a = GUI.TextField(new Rect(738,247,94,32),firstPage,6);
            GUI.Label(new Rect(843,249,25,30),"–",text);
            var b = GUI.TextField(new Rect(875,247,94,32),lastPage,6);
            if (a!=firstPage || b!=lastPage) { firstPage=a; lastPage=b; prepared=null; error=null; }
            if (GUI.Button(new Rect(310,296,660,48),L("PDF 선택하고 문제 준비","Select PDF and prepare"),choice)) Prepare(true);
            if (!string.IsNullOrEmpty(document.Path))
                GUI.Label(new Rect(310,353,660,43), document.SizeLabel+"  ·  "+document.Name,text);
            bool ready = Ready(difficulty);
            string state = pending != null ? L("10문제 준비 중","Preparing questions")+new string('.',1+(int)(Time.realtimeSinceStartup*2)%3)
                : error ?? (ready ? L($"전체 {prepared.total_pages}쪽 · 10문제 준비 완료 · 이번 모드 {QuestionCount(difficulty)}문제","All questions ready")
                    : L("문제지 한 장에 4지선다 한 문제씩 나옵니다.","One multiple-choice question per sheet."));
            if (pending == null && prepared != null && prepared.finishRequested)
                state = prepared.rewardMessage + (prepared.practice ? L(" · 같은 문제는 연습용입니다.", " · Replay for practice.") : "");
            else if (ready && !prepared.ServerGraded)
                state += L(" · 연습 모드 (계정 XP 없음)", " · Practice (no account XP)");
            GUI.Label(new Rect(310,401,660,52),state,text);
            GUI.enabled = enabled && !exitConfirm && pending==null && document.CanInspect && (!ready || prepared.practice);
            if (GUI.Button(new Rect(310,461,248,55),L("다시 준비","Prepare again"),choice)) Prepare(false);
            GUI.enabled = enabled && !exitConfirm && ready;
            if (prepared != null && prepared.finishRequested && !prepared.practice)
            {
                GUI.enabled = enabled && !exitConfirm && pending == null && prepared.settling?.IsCompleted == true;
                if (GUI.Button(new Rect(570,461,400,55),L("결과 다시 확인","Check result again"),choice)) SettleEscape(prepared.escaped);
            }
            else if (GUI.Button(new Rect(570,461,400,55),L("탈출 시작","Start escape"),choice)) ChooseMode(difficulty);
            GUI.enabled = enabled;
            if (Timed(difficulty))
            {
                int points = difficulty == Mode.TimeAttackDark ? 3 : 2;
                GUI.Label(new Rect(310,522,660,52),L($"첫 10문제만 정답당 {points} XP. 이후에는 문제와 보기를 다시 섞습니다.",
                    $"Earn {points} XP per correct answer on the first 10 sheets. The questions then reshuffle."),text);
            }
            else
            {
                int points = difficulty == Mode.Hard ? 3 : 2;
                int bonus = difficulty == Mode.Easy ? 5 : difficulty == Mode.Medium ? 9 : 10;
                GUI.Label(new Rect(310,522,660,52),L($"정답당 {points} XP · 하나 이상 맞히고 탈출하면 추가 {bonus} XP",
                    $"{points} XP per correct answer. Escape with at least one correct to earn {bonus} bonus XP."),text);
            }
            GUI.Label(new Rect(310,580,660,50),L("첫 오답 10초 후 몬스터가 추격합니다.\nWASD 이동 · F 손전등 · 클릭/E 상호작용 · ESC 라운지","Chase begins 10 seconds after your first mistake.\nWASD move · F flashlight · Click/E interact · ESC lounge"),text);
        }
    }
}
