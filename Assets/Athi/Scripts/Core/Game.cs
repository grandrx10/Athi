using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

namespace Athi
{
    public enum Role : byte { None = 0, Human = 1, AI = 2 }
    public enum Phase { Menu, Lobby, Playing }

    /// <summary>
    /// Entry point and match flow. Created automatically when you press Play (see Boot), so the scene
    /// only needs a level (or nothing: then the test playground is built).
    /// Menu -> Host (shows a code) / Join (type the code) -> Lobby (pick Human or AI) -> Match.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class Game : MonoBehaviour
    {
        const string LobbyMsg = "athi.lob";   // host -> client: both roles
        const string RoleReqMsg = "athi.req"; // client -> host: "I want this role"
        const string GoMsg = "athi.go";       // host -> client: start the match

        public static Game I { get; private set; }

        public Phase Phase { get; private set; }
        public bool Solo { get; private set; }
        public bool Paused { get; private set; }
        public Role LocalRole { get; private set; }
        public Role HostRole { get; private set; } = Role.Human;
        public Role ClientRole { get; private set; } = Role.AI;

        public HumanPlayer Human { get; private set; }
        public AIController AI { get; private set; }
        public Camera Cam { get; private set; }

        MenuUI _menu;
        Hud _hud;

        public Role MyRole => Net.IsHost || !Net.Online ? HostRole : ClientRole;
        public Role PartnerRole => Net.IsHost || !Net.Online ? ClientRole : HostRole;
        public bool LobbyReady => HostRole != ClientRole && HostRole != Role.None && ClientRole != Role.None;
        /// <summary>This machine simulates the human (and the blocks they push).</summary>
        public bool HumanAuthority => Phase == Phase.Playing && (Solo || LocalRole == Role.Human);

        void Awake()
        {
            if (I != null && I != this) { Destroy(gameObject); return; }
            I = this;

            SetupWorld();
            Net.CreateNetworkManager();
            Net.On(LobbyMsg, OnLobbyMsg);
            Net.On(RoleReqMsg, OnRoleRequest);
            Net.On(GoMsg, _ => StartMatch(false));
            Net.On(HumanPlayer.Msg, r => { if (Human != null) Human.Receive(r); });
            Net.On(Pushable.Msg, Pushable.Receive);
            Net.On(AIController.Msg, AIController.Receive);
            Net.On(DataTrail.Msg, DataTrail.Receive);
            Net.On(Guard.Msg, Guard.Receive);
            Net.On(Stone.Msg, Stone.Receive);
            Net.On(Stone.SeenMsg, Stone.ReceiveSeen);
            Net.On(Tracer.Msg, Tracer.Receive);
            Net.On(ColaCan.Msg, ColaCan.Receive);
            Net.On(VendingMachine.Msg, VendingMachine.Receive);
            Net.On(Door.Msg, Door.Receive);
            Net.On(Forklift.Msg, Forklift.Receive);
            Net.On(BridgePad.Msg, BridgePad.Receive);
            Net.On(Hackable.ActivateMsg, Hackable.ReceiveActivate);
            Net.PeerJoined += OnPeerJoined;
            Net.Ended += OnSessionEnded;

            gameObject.AddComponent<ScreenFx>();
            AI = gameObject.AddComponent<AIController>();
            _menu = gameObject.AddComponent<MenuUI>();
            _menu.Build();
            _hud = gameObject.AddComponent<Hud>();
            _hud.Build();
            ScreenFx.Clear();
            Phase = Phase.Menu;
        }

        void OnDestroy()
        {
            if (I != this) return;
            Net.PeerJoined -= OnPeerJoined;
            Net.Ended -= OnSessionEnded;
            ScreenFx.Clear();
            I = null;
        }

        // ------------------------------------------------------------------ world

        void SetupWorld()
        {
            if (FindAnyObjectByType<EventSystem>() == null)
            {
                var es = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
                es.transform.SetParent(transform, false);
            }

            var level = FindAnyObjectByType<AthiLevel>();
            // no level and no spawn point in the scene: build the test playground so Play always works
            if (level == null && FindAnyObjectByType<SpawnPoint>() == null) level = TestLevel.Build().GetComponent<AthiLevel>();
            Cam = Camera.main;
            if (Cam == null)
            {
                var go = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
                go.tag = "MainCamera";
                Cam = go.GetComponent<Camera>();
            }
            Cam.nearClipPlane = 0.03f;
            Cam.farClipPlane = 600f;
            if (Cam.GetComponent<CameraDirector>() == null) Cam.gameObject.AddComponent<CameraDirector>();

            if (level == null || level.applyAthiLook) Look.Apply(Cam);
        }

        // ------------------------------------------------------------------ menu actions

        public async void HostGame()
        {
            HostRole = Role.Human;
            ClientRole = Role.AI;
            if (await Net.Host())
            {
                Phase = Phase.Lobby;
                _menu.ShowLobby();
            }
        }

        public async void JoinGame(string code)
        {
            HostRole = Role.Human;
            ClientRole = Role.AI;
            if (await Net.Join(code))
            {
                Phase = Phase.Lobby;
                _menu.ShowLobby();
            }
        }

        public void StartSolo() => StartMatch(true);

        public void LeaveSession()
        {
            if (Net.Session != null) Net.Leave();
            else _menu.ShowMain("");
        }

        public static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        // ------------------------------------------------------------------ lobby (host decides roles)

        public void RequestRole(Role role)
        {
            if (Phase != Phase.Lobby) return;
            if (Net.IsHost)
            {
                if (role == HostRole) return;
                ClientRole = HostRole; // swap
                HostRole = role;
                SendLobby();
            }
            else
            {
                using var w = Net.Writer(8);
                w.WriteValueSafe((byte)role);
                Net.Send(RoleReqMsg, w);
            }
        }

        void OnRoleRequest(FastBufferReader r)
        {
            r.ReadValueSafe(out byte b);
            var role = (Role)b;
            if (!Net.IsHost || Phase != Phase.Lobby || role == ClientRole) return;
            HostRole = ClientRole; // swap
            ClientRole = role;
            SendLobby();
        }

        void SendLobby()
        {
            if (!Net.IsHost) return;
            using var w = Net.Writer(8);
            w.WriteValueSafe((byte)HostRole);
            w.WriteValueSafe((byte)ClientRole);
            Net.Send(LobbyMsg, w);
        }

        void OnLobbyMsg(FastBufferReader r)
        {
            r.ReadValueSafe(out byte h);
            r.ReadValueSafe(out byte c);
            HostRole = (Role)h;
            ClientRole = (Role)c;
        }

        void OnPeerJoined()
        {
            if (Net.IsHost) SendLobby();
        }

        public void StartOnline()
        {
            if (!Net.IsHost || !Net.PeerConnected || !LobbyReady) return;
            using (var w = Net.Writer(4))
            {
                w.WriteValueSafe((byte)1);
                Net.Send(GoMsg, w);
            }
            StartMatch(false);
        }

        void OnSessionEnded(string reason)
        {
            if (Phase == Phase.Playing) EndMatch(reason);
            else
            {
                Phase = Phase.Menu;
                _menu.ShowMain(reason);
            }
        }

        // ------------------------------------------------------------------ match

        void StartMatch(bool solo)
        {
            Solo = solo;
            LocalRole = solo ? Role.Human : MyRole;
            Phase = Phase.Playing;
            Paused = false;

            ColaCan.ClearAll();
            Pushable.PrepareAll();
            Hackable.PrepareAll();
            if (HumanAuthority) GuardNav.Build(); // guards and stones are simulated on the human's machine
            Guard.PrepareAll(HumanAuthority);
            Stone.PrepareAll(HumanAuthority);
            if (Human != null) Destroy(Human.gameObject);
            var sp = SpawnPoint.Find();
            Human = HumanPlayer.Create(sp.position, sp.eulerAngles.y, solo || LocalRole == Role.Human);

            ApplyRole();
            _menu.Hide();
            _hud.Show();
        }

        void ApplyRole()
        {
            bool human = LocalRole == Role.Human;
            Human.SetFirstPerson(human);
            Human.InputEnabled = human;
            if (human)
            {
                // single player: the AI stays where it was (e.g. inside a camera) until you swap back
                if (Solo) AI.Suspend();
                else if (AI.Active) AI.End();
            }
            else if (AI.Suspended) AI.Resume();
            else AI.Begin(Human, Cam);
        }

        /// <summary>Single player: swap between the human and the AI (F). Each keeps its state while you're away.</summary>
        public void SwapSoloRole()
        {
            if (!Solo || Phase != Phase.Playing) return;
            LocalRole = LocalRole == Role.Human ? Role.AI : Role.Human;
            ApplyRole();
            ScreenFx.Burst(0.45f);
        }

        public void SetPaused(bool p) => Paused = p && Phase == Phase.Playing;

        public void LeaveMatch()
        {
            if (Solo || !Net.Online) EndMatch("");
            else Net.Leave(); // ends the session for both; OnSessionEnded returns us to the menu
        }

        void EndMatch(string reason)
        {
            if (AI.Active || AI.Suspended) AI.End();
            if (Human != null) Destroy(Human.gameObject);
            Human = null;
            ColaCan.ClearAll();
            Pushable.PrepareAll();
            Hackable.PrepareAll();
            Guard.PrepareAll(false);
            Stone.PrepareAll(false);
            Phase = Phase.Menu;
            Paused = false;
            Solo = false;
            ScreenFx.Clear();
            HudCursor.Set(false);
            _hud.Hide();
            _menu.ShowMain(reason);
        }

        void Update()
        {
            if (Phase == Phase.Playing)
            {
                if (Inp.DownRaw(Key.Escape)) SetPaused(!Paused);
                if (Solo && Inp.Down(Key.F)) SwapSoloRole();
                if (HumanAuthority) GuardNav.Tick(Time.deltaTime); // re-bake around blocks that were moved
                if (!HumanAuthority && Net.Online) Stone.SendSeen(Time.deltaTime);
                if (HumanAuthority && Net.Online)
                {
                    Pushable.SendUpdates(Time.deltaTime);
                    Guard.SendUpdates(Time.deltaTime);
                    Stone.SendUpdates(Time.deltaTime);
                    ColaCan.SendUpdates(Time.deltaTime);
                    Forklift.SendUpdates(Time.deltaTime);
                }
            }

            // human: locked mouse look. AI: free cursor (kept inside the window while in a device, hidden mid-zoom)
            var want = CursorLockMode.None;
            bool visible = true;
            if (Phase == Phase.Playing && !Paused)
            {
                if (LocalRole == Role.Human) { want = CursorLockMode.Locked; visible = false; }
                else if (AI.Active) { want = AI.CursorMode; visible = AI.CursorVisible; }
            }
            if (Cursor.lockState != want) Cursor.lockState = want;
            Cursor.visible = visible;
        }
    }
}
