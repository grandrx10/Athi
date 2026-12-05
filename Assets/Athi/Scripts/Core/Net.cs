using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Multiplayer;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Two-player sessions over Unity Relay, found by a short join code.
    /// Host: creates a private 2-player session and shows its code. Join: types the code.
    /// Gameplay sync uses Netcode named messages only (no spawned NetworkObjects), so nothing
    /// has to be registered as a network prefab.
    /// </summary>
    public static class Net
    {
        public const int MaxPlayers = 2;

        public static ISession Session { get; private set; }
        public static bool Busy { get; private set; }
        public static string Code => Session?.Code ?? "";

        /// <summary>Menu status line.</summary>
        public static event Action<string> Status;
        /// <summary>The other player connected (host side) / we connected to the host (client side).</summary>
        public static event Action PeerJoined;
        /// <summary>The session ended or the other player left.</summary>
        public static event Action<string> Ended;

        static bool _servicesReady;
        static readonly Dictionary<string, Action<FastBufferReader>> Handlers = new();

        public static NetworkManager NM => NetworkManager.Singleton;
        public static bool Online => NM != null && NM.IsListening && Session != null;
        public static bool IsHost => NM != null && NM.IsServer;

        public static bool PeerConnected
        {
            get
            {
                var nm = NM;
                if (nm == null || !nm.IsListening) return false;
                if (nm.IsServer) return nm.ConnectedClientsIds.Count >= 2;
                return nm.IsConnectedClient;
            }
        }

        // ------------------------------------------------------------------ setup

        /// <summary>Creates the NetworkManager at runtime (called once by Game).</summary>
        public static void CreateNetworkManager()
        {
            if (NetworkManager.Singleton != null) return;
            var go = new GameObject("NetworkManager");
            // must be a root object (Netcode keeps it alive across scene loads)
            go.SetActive(false); // configure before OnEnable registers the singleton
            var utp = go.AddComponent<UnityTransport>();
            var nm = go.AddComponent<NetworkManager>();
            nm.NetworkConfig = new NetworkConfig
            {
                NetworkTransport = utp,
                EnableSceneManagement = false, // both players already have the same scene
                TickRate = 60,
                ConnectionApproval = false,
            };
            go.SetActive(true);

            nm.OnClientStarted += RegisterHandlers;
            nm.OnServerStarted += RegisterHandlers;
            nm.OnClientConnectedCallback += OnClientConnected;
            nm.OnClientDisconnectCallback += OnClientDisconnected;
            nm.OnClientStopped += OnStopped;
        }

        static async Task EnsureServices()
        {
            if (_servicesReady) return;
            if (UnityServices.State != ServicesInitializationState.Initialized)
            {
                var options = new InitializationOptions();
                // unique profile per launch so two editor / build instances sign in as different players
                options.SetProfile("p" + Guid.NewGuid().ToString("N").Substring(0, 12));
                await UnityServices.InitializeAsync(options);
            }
            if (!AuthenticationService.Instance.IsSignedIn)
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
            _servicesReady = true;
        }

        // ------------------------------------------------------------------ host / join / leave

        public static async Task<bool> Host()
        {
            if (Busy || Session != null) return false;
            Busy = true;
            try
            {
                Status?.Invoke("Connecting...");
                await EnsureServices();
                ResetNetworkManager();
                Status?.Invoke("Creating lobby...");
                var options = new SessionOptions { MaxPlayers = MaxPlayers, IsPrivate = true, Name = "Athi" }.WithRelayNetwork();
                Session = await MultiplayerService.Instance.CreateSessionAsync(options);
                Hook(Session);
                Status?.Invoke("");
                return true;
            }
            catch (Exception e)
            {
                Fail(e);
                return false;
            }
            finally { Busy = false; }
        }

        public static async Task<bool> Join(string code)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            if (Busy || Session != null) return false;
            if (code.Length < 4) { Status?.Invoke("Enter the lobby code"); return false; }
            Busy = true;
            try
            {
                Status?.Invoke("Connecting...");
                await EnsureServices();
                ResetNetworkManager();
                Status?.Invoke("Joining " + code + "...");
                Session = await MultiplayerService.Instance.JoinSessionByCodeAsync(code, new JoinSessionOptions());
                Hook(Session);
                Status?.Invoke("");
                return true;
            }
            catch (Exception e)
            {
                Fail(e);
                return false;
            }
            finally { Busy = false; }
        }

        static void Hook(ISession s)
        {
            s.RemovedFromSession += OnSessionGone;
            s.Deleted += OnSessionGone;
        }

        static void Fail(Exception e)
        {
            Session = null;
            ResetNetworkManager();
            string m = e.ToString().ToLowerInvariant();
            if (m.Contains("full") || m.Contains("16004")) Status?.Invoke("That lobby is full");
            else if (m.Contains("not found") || m.Contains("16001") || m.Contains("invalid") && m.Contains("code")) Status?.Invoke("No lobby with that code");
            else if (m.Contains("project") && m.Contains("link")) Status?.Invoke("Link Unity Gaming Services (Project Settings > Services)");
            else Status?.Invoke("Couldn't connect: " + Short(e));
            Debug.LogWarning("[Athi] " + e);
        }

        public static async void Leave() => await LeaveInternal("");

        static bool _leaving;
        static async Task LeaveInternal(string reason)
        {
            if (_leaving) return;
            _leaving = true;
            var s = Session;
            Session = null;
            try
            {
                if (s != null)
                {
                    s.RemovedFromSession -= OnSessionGone;
                    s.Deleted -= OnSessionGone;
                    try
                    {
                        if (s.IsHost) await s.AsHost().DeleteAsync();
                        else await s.LeaveAsync();
                    }
                    catch (Exception) { /* already gone */ }
                }
                ResetNetworkManager();
                Ended?.Invoke(reason);
            }
            finally { _leaving = false; }
        }

        static void OnSessionGone()
        {
            if (Session != null) _ = LeaveInternal("The lobby closed");
        }

        static void OnClientConnected(ulong id)
        {
            var nm = NM;
            if (nm.IsServer && id == NetworkManager.ServerClientId) return; // the host itself
            if (nm.IsServer && nm.ConnectedClientsIds.Count > MaxPlayers)
            {
                nm.DisconnectClient(id); // relay allocation should prevent this, but be safe
                return;
            }
            PeerJoined?.Invoke();
        }

        static void OnClientDisconnected(ulong id)
        {
            var nm = NM;
            if (nm != null && nm.IsServer && id != NetworkManager.ServerClientId && Session != null)
                _ = LeaveInternal("Your partner left");
        }

        static void OnStopped(bool wasHost)
        {
            if (Session != null) _ = LeaveInternal(wasHost ? "" : "The host left");
        }

        static void ResetNetworkManager()
        {
            var nm = NM;
            if (nm != null && (nm.IsListening || nm.ShutdownInProgress)) nm.Shutdown(true);
        }

        static string Short(Exception e)
        {
            var m = e.InnerException?.Message ?? e.Message;
            return m.Length > 80 ? m.Substring(0, 80) + "..." : m;
        }

        // ------------------------------------------------------------------ messages

        /// <summary>Registers a handler for a named message (works before or after connecting).</summary>
        public static void On(string name, Action<FastBufferReader> handler)
        {
            Handlers[name] = handler;
            var cmm = NM != null && NM.IsListening ? NM.CustomMessagingManager : null;
            if (cmm != null) cmm.RegisterNamedMessageHandler(name, (_, r) => handler(r));
        }

        static void RegisterHandlers()
        {
            var cmm = NM.CustomMessagingManager;
            if (cmm == null) return;
            foreach (var kv in Handlers)
            {
                var h = kv.Value;
                cmm.RegisterNamedMessageHandler(kv.Key, (_, r) => h(r));
            }
        }

        static ulong OtherId()
        {
            var nm = NM;
            if (!nm.IsServer) return NetworkManager.ServerClientId;
            foreach (var id in nm.ConnectedClientsIds)
                if (id != NetworkManager.ServerClientId) return id;
            return ulong.MaxValue;
        }

        /// <summary>Sends a message to the other player. Build it with Writer().</summary>
        public static void Send(string name, FastBufferWriter w, bool reliable = true)
        {
            if (!PeerConnected) return;
            ulong to = OtherId();
            if (to == ulong.MaxValue) return;
            NM.CustomMessagingManager.SendNamedMessage(name, to, w,
                reliable ? NetworkDelivery.ReliableSequenced : NetworkDelivery.UnreliableSequenced);
        }

        public static FastBufferWriter Writer(int size = 128) => new(size, Allocator.Temp, 1200);
    }
}
