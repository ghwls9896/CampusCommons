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
    static void Tick()
    {
        if(!EditorApplication.isPlaying || Time.timeSinceLevelLoad<after) return;
        try
        {
            if(login==null)
            {
                AccountGate.Instance.Configure(new FixtureAccount());
                login=AccountGate.Instance.LoginAsync("quiz@example.test","fixture");
                return;
            }
            if(!login.IsCompleted)return;
            login.GetAwaiter().GetResult();
            if (!Camera.main && Time.timeSinceLevelLoad < 20) return;
            var game = UnityEngine.Object.FindAnyObjectByType<EscapeGame>();
            var player = UnityEngine.Object.FindAnyObjectByType<Player>();
            var mode = (EscapeGame.Mode)stage;
            int count = stage==0 ? 5 : 7;
            Check(game.BeginSelection(player), $"Entry {AccountGate.Instance.Ready} {AccountGate.Instance.Message} {player.enabled} {player.currentSpace} {Camera.main} {game.notebookPositions?.Length} {game.notebookPrefab}");
            Check(!game.ChooseMode(mode), "Premature start");
            var bundle = new EscapeSheets { difficulty=mode.ToString().ToLowerInvariant(), total_pages=1, questions=new EscapeSheet[count] };
            Field("difficulty").SetValue(game, mode);
            Field("owner").SetValue(game, AccountGate.Instance?.Session?.UserId);
            Field("prepared").SetValue(game,bundle);
            Check(!game.ChooseMode(mode), "Incomplete bundle");
            for(int i=0;i<count;i++)
                bundle.questions[i]=new EscapeSheet { prompt="질문 "+i, options=new[]{"가","나","다","라"}, correct_index=i%4, source_page=1, source_quote="근거" };
            Check(!game.ChooseMode((EscapeGame.Mode)((stage+1)%3)), "Wrong mode");
            Check(game.ChooseMode(mode),"Start");
            var items = (List<GameObject>)Field("notebooks").GetValue(game);
            Check(items.Count==count,"Sheet count");
            for(int i=0;i<count;i++)
            {
                Check(game.OpenSheet(items[count-i-1]) && game.CurrentCorrectAnswer==i%4,"Sheet");
                Check(game.SubmitAnswer(i%4) && game.ContinueQuestion() && !game.IsAnswering && game.Found==i+1,"Collect");
            }
            Check(game.ReadyToExit, "Finish");
            game.ExitToLobby();
            Check(Field("prepared").GetValue(game)==null,"Reset");
            Debug.Log($"Escape PDF PASS {mode} {count}");
            after = Time.timeSinceLevelLoad+3;
            if(++stage<3) return;
            Finish(0);
        }
        catch(Exception e){Debug.LogException(e);Finish(1);}
    }
    static void Finish(int code){SessionState.SetBool(Pending,false);EditorApplication.update-=Tick;EditorApplication.Exit(code);}
}
