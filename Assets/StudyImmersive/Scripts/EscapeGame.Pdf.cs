using System;
using System.IO;
using System.Threading;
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
        static int QuestionCount(Mode mode) => Timed(mode) ? 10 : SheetCount(mode);
        string Level => Timed(difficulty) ? "timeattack" : difficulty.ToString().ToLowerInvariant();
        int[] order;
        int[][] choices;
        int cycle = -1;
        int sourcePage;
        AccountSession Session => AccountGate.Instance?.Session;
        bool Ready(Mode mode) => pending == null && mode == difficulty && prepared != null
            && owner == Session?.UserId && prepared.Complete(Level, QuestionCount(mode));

        void ClearPreparation()
        {
            pending?.Cancel();
            pending = null;
            prepared = null;
            order = null;
            choices = null;
            cycle = -1;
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
                var bytes = await File.ReadAllBytesAsync(document.Path, job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (bytes.Length != document.Bytes) throw new InvalidDataException("파일이 변경됐습니다. 다시 선택해 주세요.");
                var bundle = await account.PrepareEscapeAsync(bytes, Level, range, job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (bundle == null || !bundle.Complete(Level, QuestionCount(difficulty)))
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
            Shuffle(order);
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
            int index=found;
            if (IsTimeAttack)
            {
                int count=prepared.questions.Length;
                PrepareCycle(count);
                index=order[found%count];
            }
            var q=prepared.questions[index];
            sourcePage=q.source_page;
            var options=IsTimeAttack ? Array.ConvertAll(choices[index],i=>q.options[i]) : q.options;
            int correct=IsTimeAttack ? Array.IndexOf(choices[index],q.correct_index) : q.correct_index;
            return new[] { new CodeQuestions.Question(q.prompt,options,correct) };
        }

        void DrawPreparation()
        {
            Panel(new Rect(275,44,730,632), .97f);
            GUI.Label(new Rect(310,67,660,42),L("탈출방  ·  난이도 선택","ESCAPE ROOM  ·  Difficulty"),title);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && pending == null && !exitConfirm;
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
                { if (!(Timed(difficulty) && Timed(mode))) prepared=null; difficulty=mode; error=null; }
                GUI.backgroundColor = previous;
            }
            GUI.Label(new Rect(310,243,660,30),L("최대 10 MB · 선택한 페이지를 Google Gemini 무료 서비스로 보냅니다.","Up to 10 MB · Selected pages go to Google Gemini (free tier)."),text);
            GUI.Label(new Rect(310,283,408,30),L("페이지 범위 · 비워 두면 전체 (최대 80쪽)","Pages · Leave blank for all (up to 80)"),text);
            var a = GUI.TextField(new Rect(738,279,94,32),firstPage,6);
            GUI.Label(new Rect(843,281,25,30),"–",text);
            var b = GUI.TextField(new Rect(875,279,94,32),lastPage,6);
            if (a!=firstPage || b!=lastPage) { firstPage=a; lastPage=b; prepared=null; error=null; }
            if (GUI.Button(new Rect(310,328,660,48),L("PDF 선택하고 문제 준비","Select PDF and prepare"),choice)) Prepare(true);
            if (!string.IsNullOrEmpty(document.Path))
                GUI.Label(new Rect(310,385,660,43), document.SizeLabel+"  ·  "+document.Name,text);
            bool ready = Ready(difficulty);
            string state = pending != null ? L("문제 준비 중","Preparing questions")+new string('.',1+(int)(Time.realtimeSinceStartup*2)%3)
                : error ?? (ready ? L($"전체 {prepared.total_pages}쪽 · {QuestionCount(difficulty)}문제 준비 완료","All questions ready")
                    : L("문제지 한 장에 4지선다 한 문제씩 나옵니다.","One multiple-choice question per sheet."));
            GUI.Label(new Rect(310,433,660,52),state,text);
            GUI.enabled = enabled && !exitConfirm && pending==null && document.CanInspect && !ready;
            if (GUI.Button(new Rect(310,493,248,55),L("다시 준비","Prepare again"),choice)) Prepare(false);
            GUI.enabled = enabled && !exitConfirm && ready;
            if (GUI.Button(new Rect(570,493,400,55),L("탈출 시작","Start escape"),choice)) ChooseMode(difficulty);
            if(Timed(difficulty))
                GUI.Label(new Rect(310,564,660,43),L("10문제마다 문제와 보기를 다시 섞습니다. 시간이 흐르면 이동 속도가 빨라집니다.","Questions and options reshuffle every 10 sheets. Movement speeds up over time."),text);
            GUI.enabled = enabled;
            GUI.Label(new Rect(310,612,660,50),L("첫 오답 10초 후 몬스터가 추격합니다.\nWASD 이동 · F 손전등 · 클릭/E 상호작용 · ESC 라운지","Chase begins 10 seconds after your first mistake.\nWASD move · F flashlight · Click/E interact · ESC lounge"),text);
        }
    }
}
