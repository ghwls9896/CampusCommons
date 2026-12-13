using System;
using System.Linq;
using CampusCommons.Account;
using CampusCommons.Multiplayer;
using CampusCommons.GrandLibrary;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CampusCommons.LiarGame
{
    internal sealed class LiarGameMafiaRoom : MonoBehaviour
    {
        private const string LobbyScene = "Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity";
        private static bool WorldReady => AccountGate.Instance && AccountGate.Instance.Ready;

        private Seat[] chairs;
        private readonly LobbyAvatars.RemoteAvatar[] guests = new LobbyAvatars.RemoteAvatar[4];
        private string[] seatNames = new string[4];
        private Transform[] npcSeats;
        private GameObject avatarPrefab;
        private Camera roomCamera;
        private Seat occupied;
        private int hostSeat, ownSeat;
        private int[] seatLevels;
        private Player player;
        private LiarGameBackend reservation;
        private string reservedFor;
        private bool entered;
        private float reservedAt;
        private LiarGameScreen sessionPrefab;
        private LiarGameScreen session;
        internal bool IsSeated => session && session.isActiveAndEnabled;
        private Transform sessionParent;
        private CursorLockMode previousCursorLock;
        private bool previousCursorVisible;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            SceneManager.sceneLoaded -= AttachToLobby;
            SceneManager.sceneLoaded += AttachToLobby;
        }

        private static void AttachToLobby(Scene scene, LoadSceneMode mode)
        {
            if (scene.path != LobbyScene) return;
            var room = new GameObject("Mafia Room Liar Game");
            SceneManager.MoveGameObjectToScene(room, scene);
            room.AddComponent<LiarGameMafiaRoom>();
        }

        private void Awake()
        {
            chairs = FindObjectsByType<Seat>().Where(seat => seat.gameObject.scene == gameObject.scene
                && seat.name.StartsWith("Mafia Seat ", StringComparison.Ordinal))
                .OrderBy(seat => seat.name, StringComparer.Ordinal).ToArray();
            if (chairs.Length != 10 || chairs.Where((seat, i) => seat.name != $"Mafia Seat {i + 1:00}").Any())
            {
                Debug.LogError("[LiarGame] 01~10번 좌석을 찾을 수 없습니다.");
                enabled = false;
                return;
            }
            reservation = gameObject.AddComponent<LiarGameBackend>();
            npcSeats = chairs.Take(6).Select(seat => seat.transform).ToArray();
            foreach (var anchor in npcSeats) anchor.GetComponent<Seat>().enabled = false;
            avatarPrefab = Resources.Load<GameObject>("TeamAvatar/LibraryAvatar");
            sessionPrefab = Resources.Load<LiarGameScreen>("LiarGame/MafiaSession");
            if (!sessionPrefab)
            {
                Debug.LogError("[LiarGame] 착석 게임 프리팹을 찾지 못했습니다.");
                enabled = false;
                return;
            }
            var parent = new GameObject("Mafia round presentation");
            parent.transform.SetParent(transform, false);
            parent.SetActive(false);
            sessionParent = parent.transform;
        }

        private void LateUpdate()
        {
            if (session)
            {
                if (!WorldReady || !player || !occupied || occupied.occupant != player
                    || player.currentSpace != Portal.Space.Mafia || Input.GetKeyDown(KeyCode.Escape))
                    CloseGame();
                else
                    foreach (var guest in guests) guest?.Animate(1f);
                return;
            }

            if (!WorldReady) { entered = false; return; }
            if (!player) player = FindAnyObjectByType<Player>();
            if (!player || player.currentSpace != Portal.Space.Mafia) { entered = false; return; }
            if (!entered || (reservedFor != null && Time.unscaledTime - reservedAt >= 60))
            {
                entered = true;
                var user = AccountGate.Instance.Session.UserId;
                reservedFor = null;
                reservation.OpenRoom(room => {
                    reservedFor = user;
                    reservedAt = Time.unscaledTime;
                }, _ => {});
            }
            for (int i = 6; i < chairs.Length; i++)
            {
                var seat = chairs[i];
                var occupant = seat ? seat.occupant : null;
                if (!occupant || !occupant.isActiveAndEnabled || occupant.IsExitConfirmOpen
                    || occupant.currentSpace != Portal.Space.Mafia) continue;

                occupied = seat;
                player = occupant;
                previousCursorLock = Cursor.lockState;
                previousCursorVisible = Cursor.visible;
                OpenGame();
                player.enabled = false;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                return;
            }
        }

        private void OpenGame()
        {
            var center = chairs[0].transform.parent.parent.position;
            var acrossTable = (chairs[1].transform.position + chairs[4].transform.position) * .5f - center;
            var facing = Quaternion.LookRotation(Vector3.ProjectOnPlane(acrossTable, Vector3.up));
            session = Instantiate(sessionPrefab, center, facing, sessionParent);
            session.GetComponent<LiarGame3DStage>().UseRoomSeats(npcSeats);
            var backend = session.GetComponent<LiarGameBackend>();
            backend.PhysicalSeat = Array.IndexOf(chairs, occupied) + 1;
            backend.LocalStyle = new LobbyAvatarStyle(player.transform.Find("Student character"));
            backend.SeatsChanged += ApplySeating;
            sessionParent.gameObject.SetActive(true);
            roomCamera = session.GetComponentInChildren<Camera>();
            string preview = reservedFor == AccountGate.Instance.Session.UserId &&
                Time.unscaledTime - reservedAt < 60 ? reservation.Code : null;
            session.BindSeatExit(CloseGame, preview);
            reservedFor = null;
        }

        private void ApplySeating(LiarGameBackend.SeatMap map)
        {
            if (!player || !session) return;
            var own = chairs[map.own_seat - 1];
            if (own != occupied && player.MoveToAssignedSeat(own)) occupied = own;
            for (int i = 0; i < guests.Length; i++)
            {
                string name = map.names[i];
                bool remote = i + 7 != map.own_seat && !string.IsNullOrEmpty(name);
                if (guests[i] != null && (!remote || seatNames[i] != name))
                {
                    guests[i].Remove();
                    guests[i] = null;
                }
                if (!remote) continue;
                var seat = chairs[i + 6];
                Vector3 position = seat.transform.position - Vector3.up * .72f;
                var look = map.looks?.Length == 4 ? map.looks[i] : null;
                var peer = new LobbyPeer {
                    nickname = name, level = map.levels?.Length == 4 ? map.levels[i] : 0,
                    appearance = look?.appearance, back_rewards = look?.back_rewards ?? 0,
                    shop_fx_mask = look?.shop_fx_mask ?? 0,
                    pose = new LobbyMove {
                        x = position.x, y = position.y, z = position.z, yaw = seat.transform.eulerAngles.y, motion = "idle"
                    }
                };
                if (guests[i] == null)
                    guests[i] = new LobbyAvatars.RemoteAvatar(player.transform.Find("Student character"), avatarPrefab, peer, seat);
                else guests[i].SetTarget(peer, seat);
            }
            ownSeat = map.own_seat;
            seatLevels = map.levels;
            hostSeat = map.host_seat;
            seatNames = map.names;
        }

        internal bool DrawNameplates(Action<Vector2, string, int> draw)
        {
            if (!session) return false;
            // Consume the nameplate pass even when hidden, or AccountView draws the local label again.
            if (!session.ShowPlayerLabels || !player || !roomCamera) return true;
            for (int i = 0; i < seatNames.Length; i++)
            {
                if (string.IsNullOrEmpty(seatNames[i])) continue;
                Vector2 point;
                if (i + 7 == ownSeat)
                {
                    if (!player.TryGetNameplateScreenPoint(roomCamera, out point)) continue;
                }
                else
                {
                    if (guests[i] == null) continue;
                    var p = roomCamera.WorldToScreenPoint(guests[i].NameAnchor);
                    if (p.z <= roomCamera.nearClipPlane || p.x < 0 || p.x > Screen.width ||
                        p.y < 0 || p.y > Screen.height) continue;
                    point = new Vector2(p.x, Screen.height - p.y);
                }
                string label = i + 7 == hostSeat ? "방장 · " + seatNames[i] : seatNames[i];
                draw(point, label, seatLevels?.Length == 4 ? seatLevels[i] : 0);
            }
            return true;
        }

        private void OnGUI()
        {
            if (session || !WorldReady || chairs == null || chairs.Length != 10) return;
            if (!player) player = FindAnyObjectByType<Player>();
            if (!player || player.currentSpace != Portal.Space.Mafia) return;
            var cam = Camera.main;
            if (!cam) return;
            for (int i = 6; i < chairs.Length; i++)
            {
                Vector3 point = cam.WorldToScreenPoint(chairs[i].transform.position + Vector3.up * .55f);
                if (point.z > cam.nearClipPlane)
                    GUI.Box(new Rect(point.x - 65, Screen.height - point.y - 20, 130, 22), $"플레이어 좌석 {i + 1}");
            }
        }

        private void ClearGuests()
        {
            for (int i = 0; i < guests.Length; i++)
            {
                guests[i]?.Remove();
                guests[i] = null;
                seatNames[i] = "";
            }
        }

        private void OnDestroy() => ClearGuests();

        private void CloseGame()
        {
            session.GetComponent<LiarGameBackend>().LeaveSeat();
            ClearGuests();
            sessionParent.gameObject.SetActive(false);
            session.gameObject.SetActive(false);
            Destroy(session.gameObject);
            session = null;

            bool canResume = WorldReady;
            if (player && occupied && occupied.occupant == player)
            {
                player.Stand();
                if (!canResume && player.TryGetComponent<CharacterController>(out var body))
                    body.enabled = false;
            }
            if (player && canResume)
            {
                player.enabled = true;
                Cursor.lockState = previousCursorLock;
                Cursor.visible = previousCursorVisible;
            }
            occupied = null;
            player = null;
            entered = false;
        }
    }
}
