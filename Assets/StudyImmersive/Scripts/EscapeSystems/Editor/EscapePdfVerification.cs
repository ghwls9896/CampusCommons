using System.Threading;
using System.Threading.Tasks;
using CampusCommons.LibraryCharacter;
using System;
using System.Collections.Generic;
using System.Reflection;
using CampusCommons.Account;
using CampusCommons.GrandLibrary;
using CampusCommons.StudyImmersive;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class EscapePdfVerification
{
    const string Pending = "EscapePdfVerification";
        sealed class FixtureAccount : IAccountTransport
        {
            public Task<T> SendAsync<T>(string method, string path, object body, string token, CancellationToken ct) where T : class
            {
                object value = null;
                if (typeof(T) == typeof(AuthResponse))
                    value = new AuthResponse { access_token = "fixture", refresh_token = "fixture", expires_at = 4000000000,
                        user = new AuthUser { id = "quiz-test", email_confirmed_at = "date" } };
                if (typeof(T) == typeof(AccountProfile))
                    value = new AccountProfile { user_id = "quiz-test", nickname = "퀴즈검사", level = 2 };
                return Task.FromResult((T)value);
            }
        }

    static Task login;
    static int stage;
    static float after = 2;
    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity");
        SessionState.SetBool(Pending,true);
        EditorApplication.EnterPlaymode();
    }
    [InitializeOnLoadMethod] static void Resume()
    {
        EditorApplication.delayCall += () => { if(SessionState.GetBool(Pending,false)) EditorApplication.update+=Tick; };
    }
    static FieldInfo Field(string name) => typeof(EscapeGame).GetField(name, BindingFlags.NonPublic|BindingFlags.Instance);
    static void Check(bool ok, string step) { if(!ok) throw new Exception(step); }
    internal static Task LoginFixtureAsync()
    {
        AccountGate.Instance.Configure(new FixtureAccount());
        return AccountGate.Instance.LoginAsync("quiz@example.test","fixture");
    }

    // Both Play Mode checks exercise the normal account, session and question-pool guards.
    internal static EscapeSheets PrepareFixture(EscapeGame game, EscapeGame.Mode mode)
    {
        var bundle = new EscapeSheets { difficulty="timeattack", total_pages=1, questions=new EscapeSheet[10] };
        var session = AccountGate.Instance.Session;
        Field("difficulty").SetValue(game,mode);
        Field("owner").SetValue(game,session.UserId);
        Field("poolLifetime").SetValue(game,session.EscapeSessionLifetime);
        Field("prepared").SetValue(game,bundle);
        for(int i=0;i<bundle.questions.Length;i++)
        {
            Check(!game.ChooseMode(mode), "Incomplete bundle");
            bundle.questions[i]=new EscapeSheet { prompt="질문 "+i, options=new[]{"가","나","다","라"}, correct_index=i%4, source_page=1, source_quote="근거" };
        }
        return bundle;
    }

    static void Tick()
    {
        if(!EditorApplication.isPlaying || Time.timeSinceLevelLoad<after) return;
        try
        {
            if(login==null)
            {
                login=LoginFixtureAsync();
                return;
            }
            if(!login.IsCompleted)return;
            login.GetAwaiter().GetResult();
            if (!Camera.main && Time.timeSinceLevelLoad < 20) return;
            var game = UnityEngine.Object.FindAnyObjectByType<EscapeGame>();
            var player = UnityEngine.Object.FindAnyObjectByType<Player>();
            var mode = (EscapeGame.Mode)stage;
            bool timed = stage >= 3;
            int count = timed ? 10 : stage==0 ? 5 : 7;
            Check(game.BeginSelection(player), $"Entry {AccountGate.Instance.Ready} {AccountGate.Instance.Message} {player.enabled} {player.currentSpace} {Camera.main} {game.notebookPositions?.Length} {game.notebookPrefab}");
            Field("difficulty").SetValue(game, mode);
            var bundle = (EscapeSheets)Field("prepared").GetValue(game);
            if(stage==0)
            {
                Check(!game.ChooseMode(mode), "Premature start");
                bundle = PrepareFixture(game,mode);
                Field("poolLifetime").SetValue(game,new CancellationToken(true));
                Check(!game.ChooseMode(mode),"Expired session");
                Field("poolLifetime").SetValue(game,AccountGate.Instance.Session.EscapeSessionLifetime);
            }
            Check(bundle!=null,"Pool lost on re-entry");
            Check(!game.ChooseMode((EscapeGame.Mode)((stage+1)%3)), "Wrong mode");
            Check(game.ChooseMode(mode),"Start");
            var items = (List<GameObject>)Field("notebooks").GetValue(game);
            Check(items.Count==(timed?5:count),"Sheet count");
            var options = new Dictionary<string,string>();
            string last=null;
            try
            {
                for(int cycle=0;cycle<(timed?3:1);cycle++)
                {
                    var seen = new HashSet<string>();
                    for(int i=0;i<count;i++)
                    {
                        Check(game.OpenSheet(items[items.Count-1-i%items.Count]),"Sheet");
                        var quiz=(CodeQuestions.Question[])Field("quizQuestions").GetValue(game);
                        Check(quiz.Length==1,"One question");
                        var q=quiz[0];
                        Check(q.Prompt!=last && seen.Add(q.Prompt),"Duplicate");
                        last=q.Prompt;
                        var original=Array.Find(bundle.questions,x=>x.prompt==q.Prompt);
                        Check(q.Options[q.Correct]==original.options[original.correct_index],"Answer mapping");
                        var sequence=string.Join("|",q.Options);
                        Check(!options.TryGetValue(last,out var old) || old!=sequence,"Options unchanged");
                        options[last]=sequence;
                        Check(game.SubmitAnswer(q.Correct) && game.ContinueQuestion() && !game.IsAnswering
                            && game.Found==cycle*count+i+1,"Collect");
                    }
                }
                Check(game.ReadyToExit==!timed, "Finish");
            }
            finally
            {
                // Never persist synthetic scores as a player's personal best.
                if(timed) Field("found").SetValue(game,0);
            }
            game.ExitToLobby();
            Check(ReferenceEquals(Field("prepared").GetValue(game),bundle),"Lost prepared questions");
            Debug.Log($"Escape PDF PASS {mode} {count}");
            after = Time.timeSinceLevelLoad+3;
            if(++stage<5) return;
            Finish(0);
        }
        catch(Exception e){Debug.LogException(e);Finish(1);}
    }
    static void Finish(int code){SessionState.SetBool(Pending,false);EditorApplication.update-=Tick;EditorApplication.Exit(code);}
}
