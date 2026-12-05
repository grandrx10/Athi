using UnityEngine;
using UnityEngine.UI;

namespace Athi
{
    /// <summary>Main menu and the 2-player lobby (the only screens with text).</summary>
    public class MenuUI : MonoBehaviour
    {
        Canvas _canvas;
        RectTransform _main, _lobby;
        Text _status, _code, _lobbyHint;
        InputField _codeField;
        Button _host, _join, _solo, _start;
        RoleCard _humanCard, _aiCard;
        string _statusText = "";

        class RoleCard
        {
            public Image bg, icon;
            public Text who;
        }

        public bool Visible => _canvas != null && _canvas.gameObject.activeSelf;

        public void Build()
        {
            _canvas = UIKit.Canvas("Menu", 10, transform);
            var root = _canvas.transform;
            var shade = UIKit.Stretch("Shade", root).gameObject.AddComponent<Image>();
            shade.color = new Color(0.05f, 0.06f, 0.12f, 0.35f);
            shade.raycastTarget = false;

            // ---------------- main ----------------
            _main = UIKit.Rect("Main", root, new Vector2(0, 0.5f), new Vector2(420, 0), new Vector2(640, 860));
            UIKit.Image(_main, "Panel", Icons.RoundRect, UIKit.Panel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(640, 860));
            UIKit.Text(_main, "Title", "ATHI", 150, UIKit.Cream, new Vector2(0.5f, 1), new Vector2(0, -130), new Vector2(600, 170));
            UIKit.Text(_main, "Tag", "one human  ·  one rogue AI", 30, UIKit.Accent, new Vector2(0.5f, 1), new Vector2(0, -225), new Vector2(600, 50));

            _host = UIKit.Button(_main, "Host", new Vector2(0.5f, 1), new Vector2(0, -330), new Vector2(520, 96), UIKit.Mint,
                () => Game.I.HostGame(), "HOST GAME", Icons.Play);
            _codeField = UIKit.Input(_main, "Code", new Vector2(0.5f, 1), new Vector2(-95, -460), new Vector2(330, 96), "LOBBY CODE");
            _join = UIKit.Button(_main, "Join", new Vector2(0.5f, 1), new Vector2(170, -460), new Vector2(180, 96), UIKit.Accent,
                () => Game.I.JoinGame(_codeField.text), "JOIN");
            _solo = UIKit.Button(_main, "Solo", new Vector2(0.5f, 1), new Vector2(0, -590), new Vector2(520, 84), UIKit.Muted,
                () => Game.I.StartSolo(), "SINGLE PLAYER  (F swaps players)", null, null, 28);
            UIKit.Button(_main, "Quit", new Vector2(0.5f, 1), new Vector2(0, -700), new Vector2(520, 84), UIKit.Muted, Game.Quit, "QUIT");
            _status = UIKit.Text(_main, "Status", "", 26, UIKit.Cream, new Vector2(0.5f, 0), new Vector2(0, 50), new Vector2(600, 60),
                TextAnchor.MiddleCenter, FontStyle.Normal);

            // ---------------- lobby ----------------
            _lobby = UIKit.Rect("Lobby", root, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(960, 760));
            UIKit.Image(_lobby, "Panel", Icons.RoundRect, UIKit.Panel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(960, 760));
            UIKit.Text(_lobby, "CodeLabel", "LOBBY CODE", 28, UIKit.Muted, new Vector2(0.5f, 1), new Vector2(0, -60), new Vector2(600, 40));
            _code = UIKit.Text(_lobby, "Code", "------", 96, UIKit.Cream, new Vector2(0.5f, 1), new Vector2(-40, -140), new Vector2(600, 110));
            UIKit.Button(_lobby, "Copy", new Vector2(0.5f, 1), new Vector2(300, -140), new Vector2(84, 84), UIKit.Cream,
                () => GUIUtility.systemCopyBuffer = Net.Code, null, Icons.Copy);

            _humanCard = Card(new Vector2(-180, -60), Icons.Human, "HUMAN", Role.Human);
            _aiCard = Card(new Vector2(180, -60), Icons.Chip, "AI", Role.AI);

            _lobbyHint = UIKit.Text(_lobby, "Hint", "", 28, UIKit.Cream, new Vector2(0.5f, 0), new Vector2(0, 190), new Vector2(900, 40),
                TextAnchor.MiddleCenter, FontStyle.Normal);
            _start = UIKit.Button(_lobby, "Start", new Vector2(0.5f, 0), new Vector2(120, 95), new Vector2(360, 96), UIKit.Mint,
                () => Game.I.StartOnline(), "START", Icons.Play);
            UIKit.Button(_lobby, "Leave", new Vector2(0.5f, 0), new Vector2(-200, 95), new Vector2(220, 96), UIKit.Muted,
                () => Game.I.LeaveSession(), "LEAVE", Icons.Close);

            Net.Status += s => _statusText = s;
            ShowMain("");
        }

        RoleCard Card(Vector2 pos, Sprite icon, string label, Role role)
        {
            var card = new RoleCard();
            var b = UIKit.Button(_lobby, label, new Vector2(0.5f, 0.5f), pos, new Vector2(300, 330), UIKit.Ink, () => Game.I.RequestRole(role));
            card.bg = b.GetComponent<Image>();
            card.icon = UIKit.Image(b.transform, "Icon", icon, UIKit.Cream, new Vector2(0.5f, 0.5f), new Vector2(0, 45), new Vector2(150, 150));
            UIKit.Text(b.transform, "Label", label, 40, UIKit.Cream, new Vector2(0.5f, 0.5f), new Vector2(0, -70), new Vector2(280, 50));
            card.who = UIKit.Text(b.transform, "Who", "", 28, UIKit.Muted, new Vector2(0.5f, 0.5f), new Vector2(0, -125), new Vector2(280, 40));
            return card;
        }

        public void ShowMain(string status)
        {
            _canvas.gameObject.SetActive(true);
            _main.gameObject.SetActive(true);
            _lobby.gameObject.SetActive(false);
            _statusText = status ?? "";
        }

        public void ShowLobby()
        {
            _canvas.gameObject.SetActive(true);
            _main.gameObject.SetActive(false);
            _lobby.gameObject.SetActive(true);
        }

        public void Hide()
        {
            // drop keyboard focus first: a focused InputField under a hidden canvas throws every frame
            if (_codeField != null) _codeField.DeactivateInputField();
            var es = UnityEngine.EventSystems.EventSystem.current;
            if (es != null) es.SetSelectedGameObject(null);
            _canvas.gameObject.SetActive(false);
        }

        void Update()
        {
            if (!Visible) return;
            if (_main.gameObject.activeSelf)
            {
                bool idle = !Net.Busy;
                _host.interactable = idle;
                _join.interactable = idle;
                _solo.interactable = idle;
                _status.text = _statusText;
                if (_codeField.isFocused && UnityEngine.InputSystem.Keyboard.current != null &&
                    UnityEngine.InputSystem.Keyboard.current.enterKey.wasPressedThisFrame)
                    Game.I.JoinGame(_codeField.text);
                return;
            }

            // lobby
            var g = Game.I;
            _code.text = string.IsNullOrEmpty(Net.Code) ? "------" : Net.Code;
            bool both = Net.PeerConnected;
            PaintCard(_humanCard, Role.Human, g);
            PaintCard(_aiCard, Role.AI, g);
            _start.gameObject.SetActive(Net.IsHost);
            _start.interactable = both && g.LobbyReady;
            _lobbyHint.text = !both
                ? (Net.IsHost ? "Waiting for your partner — send them the code" : "Connecting to host...")
                : Net.IsHost ? "Pick a role (click to swap), then start" : "Pick a role — the host starts the game";
        }

        static void PaintCard(RoleCard c, Role role, Game g)
        {
            bool mine = g.MyRole == role;
            bool theirs = Net.PeerConnected && g.PartnerRole == role;
            c.bg.color = mine ? UIKit.Accent : theirs ? new Color(0.25f, 0.27f, 0.4f) : UIKit.Ink;
            c.who.text = mine ? "YOU" : theirs ? "PARTNER" : "open";
            c.who.color = mine ? UIKit.Ink : UIKit.Muted;
            c.icon.color = mine ? UIKit.Ink : UIKit.Cream;
        }
    }
}
