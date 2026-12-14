using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CampusCommons.GrandLibrary;
using CampusCommons.Multiplayer;
using CampusCommons.TeamShop;
using CampusCommons.Webcam;
using UnityEngine;
namespace CampusCommons.Account
{
 [DefaultExecutionOrder(-100)]
 public sealed partial class AccountView : MonoBehaviour
 {
  enum LobbyPanel { None, Menu, My }

  AccountGate gate;
  AccountSession observed;
  AccountGate.Screen last;
  string email = "", password = "", confirm = "", code = "", nicknameEdit = "";
  GUIStyle heading, label, field, button, notice, panel;
  GUIStyle nameplateName, nameplateLevel, studyBadge, myButton;
  readonly GUIContent studyBadgeText = new GUIContent();
  readonly List<Rect> studyBadges = new List<Rect>(8);
  Player localPlayer;
  LibraryLobby libraryLobby;
  LiarGame.LiarGameMafiaRoom liarRoom;
  LobbyPanel lobbyPanel;
  bool editingNickname;

  bool IsInLobby => localPlayer && localPlayer.isActiveAndEnabled && localPlayer.currentSpace == Portal.Space.Library;
  internal bool LobbyOverlayOpen => lobbyPanel != LobbyPanel.None && gate.Ready && IsInLobby;

  void Awake() { gate = GetComponent<AccountGate>(); }
  void Styles()
  {
   if(heading!=null)return;
   var font=Resources.Load<Font>("KIT/NotoSansKR");
   heading=new GUIStyle(GUI.skin.label){font=font,fontSize=28,fontStyle=FontStyle.Bold,wordWrap=true};
   label=new GUIStyle(GUI.skin.label){font=font,fontSize=17,wordWrap=true};notice=new GUIStyle(label){normal={textColor=new Color(.95f,.79f,.46f)}};
   field=new GUIStyle(GUI.skin.textField){font=font,fontSize=18,fixedHeight=36,padding=new RectOffset(10,10,7,7)};
   button=new GUIStyle(GUI.skin.button){font=font,fontSize=17,fixedHeight=38};
   panel=new GUIStyle(GUI.skin.box){padding=new RectOffset(24,24,24,24)};
   nameplateName = new GUIStyle
   {
    font = font, fontSize = 17, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter,
    clipping = TextClipping.Overflow, normal = { textColor = Color.white }
   };
   nameplateLevel = new GUIStyle(nameplateName) { fontSize = 15 };
   studyBadge = new GUIStyle(nameplateName);
   myButton = new GUIStyle(button) { fontStyle = FontStyle.Bold, fontSize = 17, fixedHeight = 0 };
  }

  void Update()
  {
   if (gate.Session != observed)
   {
    if (observed != null) observed.Changed -= ClearWhenSignedOut;
    observed = gate.Session;
    if (observed != null) observed.Changed += ClearWhenSignedOut;
   }
   if (last != gate.Page)
   {
    password = confirm = code = "";
    last = gate.Page;
   }

   if (gate.Ready && !localPlayer) localPlayer = FindAnyObjectByType<Player>();
   if (gate.Ready && !libraryLobby) libraryLobby = FindAnyObjectByType<LibraryLobby>();
   if (!gate.Ready || !IsInLobby) CloseLobbyPanel();
   if (UnityEngine.Input.GetKeyDown(KeyCode.Escape)) HandleLobbyEscape();
   else if (gate.Ready && UnityEngine.Input.GetKeyDown(KeyCode.F9))
   {
    if (IsInLobby) ToggleMy();
    else if (StudyRecordService.Instance) StudyRecordService.Instance.ToggleHistory();
   }
   if (LobbyOverlayOpen) ShowPointer();
  }

  bool PlayerOverlayOpen()
  {
   if (!localPlayer) return false;
   return (StyleShopRuntime.Instance && StyleShopRuntime.Instance.IsOpen) ||
       (localPlayer.TryGetComponent(out LibraryInventoryUI inventory) && inventory.OwnsInput) ||
       (localPlayer.TryGetComponent(out LibraryAvatarCustomizerUI avatar) && avatar.IsOpen);
  }

  bool HandleLobbyEscape()
  {
   if (!gate.Ready || !IsInLobby) return false;
   if (LobbyOverlayOpen)
   {
    CloseLobbyPanel();
    return true;
   }

   // Let the open inventory, character settings, or records consume Escape first.
   if (PlayerOverlayOpen() || localPlayer.IsExitConfirmOpen) return false;
   var records = StudyRecordService.Instance;
   if (records && records.CloseHistory()) return true;

   lobbyPanel = LobbyPanel.Menu;
   ShowPointer();
   return true;
  }

  bool ToggleMy()
  {
   if (!gate.Ready || !IsInLobby || lobbyPanel == LobbyPanel.Menu || PlayerOverlayOpen()) return false;
   if (lobbyPanel == LobbyPanel.My)
   {
    CloseLobbyPanel();
    return true;
   }

   lobbyPanel = LobbyPanel.My;
   StyleShopRuntime.Instance?.RefreshWallet();
   var records = StudyRecordService.Instance;
   if (records)
   {
    records.CloseHistory();
    records.RefreshHistory();
   }
   ShowPointer();
   return true;
  }

  void CloseLobbyPanel()
  {
   lobbyPanel = LobbyPanel.None;
   editingNickname = false;
   nicknameEdit = "";
  }

  static void ShowPointer()
  {
   Cursor.lockState = CursorLockMode.None;
   Cursor.visible = true;
  }

  void LogoutFromLobbyMenu()
  {
   if (!LobbyOverlayOpen || lobbyPanel != LobbyPanel.Menu || gate.Busy) return;
   CloseLobbyPanel();
   Run(gate.LogoutAsync);
  }

  void ClearWhenSignedOut()
  {
   if (!gate.Session.IsAuthenticated && !gate.Session.RecoveryPending)
   {
    password = confirm = code = "";
    CloseLobbyPanel();
   }
  }
  void OnDestroy(){if(observed!=null)observed.Changed-=ClearWhenSignedOut; ReleaseAccessArt();}
  string Input(string title,string value,bool secret=false){GUILayout.Label(title,label);return secret?GUILayout.PasswordField(value,'●',128,field):GUILayout.TextField(value,254,field);}
  bool Button(string title)=>GUILayout.Button(title,button);
  void Run(Func<Task> action){gate.Perform(action);}
  void PasswordAction(Func<string,Task> action)
  {
   string p=password;bool matches=password==confirm;
   Run(()=>{if(!matches)throw new AccountException(400,"password_mismatch");return action(p);});
  }
  void OnGUI()
  {
   Styles();
   int previousDepth = GUI.depth;
   GUI.depth = -10000;
   try
   {
    if (gate.Ready)
    {
     bool playerOverlay = PlayerOverlayOpen();
     // Keep balances visible in the margins of an open panel, beneath its controls.
     if (LobbyOverlayOpen || playerOverlay) GUI.depth = 1;
     DrawProgressHud();
     GUI.depth = -10000;
     if (LobbyOverlayOpen)
     {
      if (lobbyPanel == LobbyPanel.My) DrawMy();
      else DrawLobbyMenu();
     }
     else if (!playerOverlay)
     {
      DrawNameplates();
      if (IsInLobby) DrawMyButton();
     }
    }
    else DrawSignIn();
   }
   finally { GUI.depth = previousDepth; }
  }

  void DrawMyButton()
  {
   if (GUI.Button(new Rect(Screen.width - 82, 12, 70, 34), "MY", myButton)) ToggleMy();
  }

  void DrawNameplates()
  {
   if (Event.current.type != EventType.Repaint) return;
   Color tint = GUI.color;
   Color contentTint = GUI.contentColor;
   GUI.color = GUI.contentColor = Color.white;
   var profile = gate.Session.Profile;
   if (localPlayer && localPlayer.TryGetComponent<CampusCommons.Quiz.QuizRoom>(out var quiz) &&
       quiz.DrawFinaleNames(DrawRemoteNameplate))
   {
    GUI.color = tint;
    GUI.contentColor = contentTint;
    return;
   }
   bool roomLabels = false;
   if (localPlayer && localPlayer.currentSpace == Portal.Space.Mafia)
   {
    if (!liarRoom) liarRoom = FindAnyObjectByType<LiarGame.LiarGameMafiaRoom>();
    roomLabels = liarRoom && liarRoom.DrawNameplates(DrawRemoteNameplate);
   }
   if (!roomLabels && profile != null && localPlayer && localPlayer.TryGetNameplateScreenPoint(out Vector2 point))
   {
    var study = LobbyStudyWebcam.Instance;
    DrawPlayerNameplate(point, profile.nickname, profile.level, study ? study.StatusFor(localPlayer) : null);
   }
   studyBadges.Clear();
   if (!roomLabels && libraryLobby) libraryLobby.DrawVisibleNameplates(DrawLobbyNameplate);
   GUI.color = tint;
   GUI.contentColor = contentTint;
  }

  void DrawRemoteNameplate(Vector2 point, string nickname, int level)
  {
   DrawPlayerNameplate(point, nickname, level);
  }

  void DrawLobbyNameplate(Vector2 point, string nickname, int level, string activity)
  {
   string status = StudySession.LabelFor(activity);
   if (status == null)
   {
    DrawPlayerNameplate(point, nickname, level);
    return;
   }

   int fontSize = Mathf.Clamp(Mathf.RoundToInt(Screen.height / 36f), 24, 42);
   if (studyBadge.fontSize != fontSize) studyBadge.fontSize = fontSize;
   studyBadgeText.text = status;
   var size = studyBadge.CalcSize(studyBadgeText);
   float pad = Mathf.Ceil(fontSize * .55f);
   float dot = Mathf.Round(fontSize * .38f);
   float gap = Mathf.Round(fontSize * .32f);
   float width = Mathf.Ceil(size.x) + pad * 2 + dot + gap;
   float height = Mathf.Ceil(Mathf.Max(size.y, studyBadge.lineHeight)) + 6;
   // Keep all three lines together when the camera puts a head near the top edge.
   float lines = Mathf.Ceil(nameplateName.lineHeight) + 4;
   if (level >= 1 && level <= 15) lines += Mathf.Ceil(nameplateLevel.lineHeight) + 4;
   point.y = Mathf.Max(point.y, lines + height + 8);
   float top = DrawPlayerNameplate(point, nickname, level);
   var bounds = FitStudyBadge(new Rect(Mathf.Round(point.x - width / 2), Mathf.Round(top - height - 4),
                                      width, height), Screen.width, studyBadges);
   studyBadges.Add(bounds);
   float x = bounds.x, y = bounds.y;
   var accent = activity switch
   {
    "studying" => new Color(.38f, .96f, .73f),
    "drowsy" => new Color(.78f, .67f, 1f),
    "phone" => new Color(1f, .69f, .42f),
    "other" => new Color(.47f, .81f, 1f),
    _ => new Color(.81f, .83f, .87f)
   };
   Rounded(x, y, width, height, accent, height / 2);
   Rounded(x + 1, y + 1, width - 2, height - 2, Ink, height / 2 - 1);
   Rounded(x + pad, y + (height - dot) / 2, dot, dot, accent, dot / 2);
   var text = new Rect(x + dot + gap, y, width - dot - gap, height);
   studyBadge.Draw(text, studyBadgeText, false, false, false, false);
  }

  internal static Rect FitStudyBadge(Rect badge, float screenWidth, List<Rect> placed)
  {
   const float margin = 4;
   badge.x = Mathf.Clamp(badge.x, margin, screenWidth - badge.width - margin);
   badge.y = Mathf.Max(margin, badge.y);
   // A small sideways shift keeps adjacent desks on one line. Stack deeper rows above.
   float startX = badge.x;
   for (int i = 0; i < placed.Count; i++)
   {
    var other = placed[i];
    if (!badge.Overlaps(other)) continue;
    float side = badge.center.x < other.center.x ? other.xMin - badge.width - margin : other.xMax + margin;
    if (side >= margin && side + badge.width <= screenWidth - margin && Mathf.Abs(side - startX) <= badge.width / 3)
    {
     var shifted = new Rect(side, badge.y, badge.width, badge.height);
     bool clear = true;
     foreach (var taken in placed) if (shifted.Overlaps(taken)) { clear = false; break; }
     if (clear) return shifted;
    }
    badge.y = Mathf.Max(margin, other.yMin - badge.height - margin);
    if (badge.y == margin) break;
    i = -1; // Check the new, strictly higher row against earlier badges too.
   }
   return badge;
  }

  float DrawPlayerNameplate(Vector2 point, string nickname, int level, string studyStatus = null)
  {
   float bottom = DrawNameplateLine(nickname, nameplateName, point.x, point.y);
   // Older lobby servers send only the nickname.
   if (level >= 1 && level <= 15) bottom = DrawNameplateLine($"Lv.{level}", nameplateLevel, point.x, bottom);
   return studyStatus == null ? bottom : DrawNameplateLine(studyStatus, nameplateLevel, point.x, bottom);
  }

  static float DrawNameplateLine(string value, GUIStyle style, float center, float bottom)
  {
   var content = new GUIContent(value);
   var size = style.CalcSize(content);
   float width = Mathf.Ceil(size.x) + 8;
   float height = Mathf.Ceil(Mathf.Max(size.y, style.lineHeight)) + 4;
   float top = bottom - height;
   style.Draw(new Rect(center - width / 2, top, width, height), content, false, false, false, false);
   return top;
  }

  void DimWorld()
  {
   var color = GUI.color;
   GUI.color = new Color(0.035f, 0.045f, 0.055f, 0.6f);
   GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
   GUI.color = color;
  }

  void DrawMy()
  {
   var profile = gate.Session.Profile;
   if (profile == null) return;
   DimWorld();
   float width = Mathf.Min(560, Screen.width - 32);
   float height = Mathf.Min(540, Screen.height - 32);
   GUILayout.BeginArea(new Rect((Screen.width - width) / 2, (Screen.height - height) / 2, width, height), panel);
   GUILayout.BeginHorizontal();
   GUILayout.Label("MY", heading);
   GUILayout.FlexibleSpace();
   if (GUILayout.Button("닫기", button, GUILayout.Width(76))) CloseLobbyPanel();
   GUILayout.EndHorizontal();

   GUILayout.Space(10);
   var xp = $"누적 {profile.total_xp:N0} XP";
   if (profile.level < 15 && profile.next_level_total_xp > profile.total_xp)
    xp += $"   ·   다음 레벨까지 {profile.next_level_total_xp - profile.total_xp:N0} XP";
   GUILayout.Label($"Lv.{profile.level}/15   ·   {xp}", label);
   GUILayout.Label($"보유 코인  {profile.coins:N0}", label);
   GUILayout.BeginHorizontal();
   GUILayout.Label("닉네임  " + profile.nickname, label);
   if (!editingNickname && GUILayout.Button("닉네임 수정", button, GUILayout.Width(128)))
   {
    nicknameEdit = profile.nickname;
    editingNickname = true;
   }
   GUILayout.EndHorizontal();

   if (editingNickname) DrawNicknameEditor();
   if (!string.IsNullOrEmpty(gate.Message)) GUILayout.Label(gate.Message, notice);

   GUILayout.Space(14);
   var records = StudyRecordService.Instance;
   if (records) records.DrawHistoryContents();
   else GUILayout.Label("공부 기록을 불러오는 중입니다.", label);
   GUILayout.EndArea();
  }

  void DrawNicknameEditor()
  {
   bool enabled = GUI.enabled;
   GUI.enabled = enabled && !gate.Busy;
   nicknameEdit = Input("새 닉네임 · 2~12자", nicknameEdit);
   GUILayout.BeginHorizontal();
   if (Button("저장"))
   {
    string nickname = nicknameEdit;
    Run(async () =>
    {
     await gate.ChangeNicknameAsync(nickname);
     editingNickname = false;
    });
   }
   if (Button("취소")) editingNickname = false;
   GUILayout.EndHorizontal();
   GUI.enabled = enabled;
  }

  void DrawLobbyMenu()
  {
   DimWorld();

   bool hasNotice = !string.IsNullOrEmpty(gate.Message);
   float width = Mathf.Min(348, Screen.width - 32);
   float height = hasNotice ? 246 : 196;
   GUILayout.BeginArea(new Rect((Screen.width - width) / 2, (Screen.height - height) / 2, width, height), panel);
   GUILayout.Label("로비 메뉴", heading);
   if (hasNotice) GUILayout.Label(gate.Message, notice);
   GUILayout.Space(12);
   if (Button("계속하기")) CloseLobbyPanel();
   bool enabled = GUI.enabled;
   GUI.enabled = enabled && !gate.Busy;
   if (Button("로그아웃")) LogoutFromLobbyMenu();
   GUI.enabled = enabled;
   GUILayout.EndArea();
  }
 }
}
