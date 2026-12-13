using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Athi
{
    /// <summary>
    /// In-game HUD — icons only, no text.
    ///   Human: a small dot; it turns into a hand over a pushable block or a can (and glows while pushing).
    ///   AI: a circle + icon on every hackable device in view (faint; solid when hovered; the ring shows cooldown).
    ///   Both: the human's health as a ring (bottom left) and a red flash when they're hit.
    ///   Corner: which role you are (person / chip). Esc: resume (▶) or leave (✕).
    /// </summary>
    public class Hud : MonoBehaviour
    {
        Canvas _canvas;
        Image _dot, _hand, _roleHuman, _roleAi, _grab;
        Image _healthBack, _health, _healthIcon, _hurt;
        RectTransform _markerRoot;
        readonly List<Marker> _markers = new();

        class Marker
        {
            public RectTransform root;
            public Image disc, ring, icon;
        }
        RectTransform _pause;
        Button _swap;

        public void Build()
        {
            _canvas = UIKit.Canvas("HUD", 5, transform);
            var root = _canvas.transform;
            var c = new Vector2(0.5f, 0.5f);
            _hurt = UIKit.Image(root, "Hurt", Icons.Vignette, new Color(1f, 0.1f, 0.12f, 0f), c, Vector2.zero, Vector2.zero);
            _hurt.rectTransform.anchorMin = Vector2.zero;
            _hurt.rectTransform.anchorMax = Vector2.one;
            _hurt.rectTransform.offsetMin = _hurt.rectTransform.offsetMax = Vector2.zero;
            _markerRoot = UIKit.Stretch("Markers", root);
            _dot = UIKit.Image(root, "Dot", Icons.Dot, new Color(1, 1, 1, 0.85f), c, Vector2.zero, new Vector2(9, 9));
            // grab marker: sits on the ledge itself (anchored bottom-left so screen pixels map directly)
            _grab = UIKit.Image(root, "Grab", Icons.Grab, UIKit.Mint, Vector2.zero, Vector2.zero, new Vector2(64, 64));
            _hand = UIKit.Image(root, "Hand", Icons.Hand, UIKit.Cream, c, Vector2.zero, new Vector2(46, 46));
            // health: a ring that empties clockwise, with a person in the middle
            var hp = new Vector2(0, 0);
            _healthBack = UIKit.Image(root, "HealthBack", Icons.ThickRing, new Color(0.05f, 0.06f, 0.1f, 0.45f), hp, new Vector2(80, 80), new Vector2(104, 104));
            _health = UIKit.Image(root, "Health", Icons.ThickRing, UIKit.Mint, hp, new Vector2(80, 80), new Vector2(104, 104));
            _health.type = Image.Type.Filled;
            _health.fillMethod = Image.FillMethod.Radial360;
            _health.fillOrigin = (int)Image.Origin360.Top;
            _health.fillClockwise = false;
            _healthIcon = UIKit.Image(root, "HealthIcon", Icons.Human, new Color(1, 1, 1, 0.8f), hp, new Vector2(80, 80), new Vector2(42, 42));
            _roleHuman = UIKit.Image(root, "RoleHuman", Icons.Human, new Color(1, 1, 1, 0.55f), new Vector2(0, 1), new Vector2(50, -50), new Vector2(44, 44));
            _roleAi = UIKit.Image(root, "RoleAI", Icons.Chip, new Color(1f, 0.35f, 0.4f, 0.75f), new Vector2(0, 1), new Vector2(50, -50), new Vector2(44, 44));

            _pause = UIKit.Stretch("Pause", root);
            var shade = _pause.gameObject.AddComponent<Image>();
            shade.color = new Color(0.04f, 0.05f, 0.1f, 0.6f);
            UIKit.Button(_pause, "Resume", c, new Vector2(-110, 0), new Vector2(170, 170), UIKit.Mint, () => Game.I.SetPaused(false), null, Icons.Play);
            UIKit.Button(_pause, "Leave", c, new Vector2(110, 0), new Vector2(170, 170), UIKit.Accent, () => Game.I.LeaveMatch(), null, Icons.Close);
            _swap = UIKit.Button(_pause, "Swap", c, new Vector2(0, -190), new Vector2(120, 120), UIKit.Cream, () => { Game.I.SwapSoloRole(); Game.I.SetPaused(false); }, null, Icons.Swap);
            Hide();
        }

        /// <summary>Pulsing "grab" icon on the ledge that Space would grab.</summary>
        void PlaceGrabMarker(bool show, HumanMotor motor)
        {
            var cam = Camera.main;
            if (show && cam != null)
            {
                Vector3 sp = cam.WorldToScreenPoint(motor.GrabPoint + Vector3.up * 0.12f);
                show = sp.z > 0f;
                if (show) _grab.rectTransform.position = new Vector3(sp.x, sp.y, 0f); // overlay canvas: position = screen pixels
            }
            _grab.enabled = show;
            if (show)
            {
                float pulse = 1f + Mathf.Sin(Time.unscaledTime * 9f) * 0.12f;
                _grab.rectTransform.localScale = Vector3.one * pulse;
            }
        }

        // ------------------------------------------------------------------ AI device markers

        Marker MakeMarker()
        {
            var m = new Marker();
            m.root = UIKit.Rect("Marker", _markerRoot, Vector2.zero, Vector2.zero, new Vector2(64, 64));
            m.disc = UIKit.Image(m.root, "Disc", Icons.Disc, new Color(0.06f, 0.07f, 0.12f, 1f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(56, 56));
            m.ring = UIKit.Image(m.root, "Ring", Icons.Ring, UIKit.Accent, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(64, 64));
            m.ring.type = Image.Type.Filled;
            m.ring.fillMethod = Image.FillMethod.Radial360;
            m.ring.fillOrigin = (int)Image.Origin360.Top;
            m.icon = UIKit.Image(m.root, "Icon", null, Color.white, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(32, 32));
            _markers.Add(m);
            return m;
        }

        void PlaceMarkers(AIController ai, bool show)
        {
            int used = 0;
            if (show)
            {
                var cam = Camera.main;
                for (int i = 0; i < ai.Markers.Count; i++)
                {
                    var h = ai.Markers[i];
                    var m = used < _markers.Count ? _markers[used] : MakeMarker();
                    used++;
                    m.root.gameObject.SetActive(true);
                    m.root.position = new Vector3(ai.MarkerScreen[i].x, ai.MarkerScreen[i].y, 0f);

                    int action = ai.MarkerAction[i];
                    bool occluded = ai.MarkerOccluded[i];
                    bool hover = h == ai.Hovered && action == ai.HoveredAction;
                    bool ready = h.ActionAvailable(action);
                    float dist = cam != null ? cam.WorldToScreenPoint(h.MarkerPoint).z : 10f;
                    float size = AIController.MarkerScale(dist) * (hover ? 1.18f : occluded ? 0.85f : 1f);
                    m.root.localScale = Vector3.one * size;

                    // faint at rest, solid when hovered, very faint behind walls; grey while it can't be hacked
                    float a = hover ? 0.95f : occluded ? 0.16f : 0.4f;
                    Color tint = ready && !occluded ? UIKit.Accent : new Color(0.6f, 0.62f, 0.68f);
                    m.ring.color = new Color(tint.r, tint.g, tint.b, a);
                    m.ring.fillAmount = 1f - h.ActionCooldown01(action);
                    m.disc.color = new Color(0.06f, 0.07f, 0.12f, a * 0.55f);
                    m.icon.sprite = h.ActionIcon(action);
                    m.icon.color = new Color(1f, 1f, 1f, ready ? a : a * 0.6f);
                }
            }
            for (int i = used; i < _markers.Count; i++)
                if (_markers[i].root.gameObject.activeSelf) _markers[i].root.gameObject.SetActive(false);
        }

        public void Show() => _canvas.enabled = true;
        public void Hide()
        {
            _canvas.enabled = false;
            _pause.gameObject.SetActive(false);
        }

        void LateUpdate()
        {
            if (!_canvas.enabled) return;
            var g = Game.I;
            bool paused = g.Paused;
            _pause.gameObject.SetActive(paused);
            _swap.gameObject.SetActive(g.Solo);

            bool human = g.LocalRole == Role.Human;
            var motor = g.Human != null ? g.Human.Motor : null;
            bool pushing = human && motor != null && motor.Mode == HumanMode.Push;
            bool canPush = human && motor != null && (motor.PushCandidate != null || motor.CanCandidate != null);
            bool hanging = human && motor != null && (motor.Mode == HumanMode.Hang || motor.Mode == HumanMode.Climb);

            var aiCtl = g.AI;
            bool aiInDevice = !human && aiCtl != null && aiCtl.Active && aiCtl.InDevice;
            // human, or the AI looking through a device: a centre dot to aim with (red on a hackable device)
            _dot.enabled = !paused && ((human && !pushing && !canPush) || aiInDevice);
            PlaceGrabMarker(human && !paused && motor != null && motor.CanGrab, motor);
            _dot.color = aiInDevice
                ? (aiCtl.HoveringDevice ? new Color(1f, 0.3f, 0.35f, 1f) : new Color(1, 1, 1, 0.85f))
                : new Color(1, 1, 1, hanging ? 0.35f : 0.85f);
            _hand.enabled = human && !paused && (pushing || canPush);
            _hand.color = pushing ? UIKit.Mint : new Color(1, 1, 1, 0.8f);
            _hand.rectTransform.localScale = Vector3.one * (pushing ? 1.15f : 1f);

            var ai = g.AI;
            PlaceMarkers(ai, !human && !paused && ai != null && ai.ShowMarkers);

            // health (the AI sees its partner's too)
            var hp = g.Human;
            bool showHp = hp != null && !paused;
            _healthBack.enabled = _health.enabled = _healthIcon.enabled = showHp;
            if (showHp)
            {
                float f = Mathf.Clamp01(hp.Health / HumanPlayer.MaxHealth);
                _health.fillAmount = Mathf.MoveTowards(_health.fillAmount, f, Time.unscaledDeltaTime * 2.5f);
                Color c = f > 0.5f ? Color.Lerp(new Color(1f, 0.8f, 0.25f), UIKit.Mint, (f - 0.5f) * 2f) : Color.Lerp(UIKit.Accent, new Color(1f, 0.8f, 0.25f), f * 2f);
                _health.color = c;
                float pulse = 1f + hp.HurtFlash * 0.15f;
                _health.rectTransform.localScale = _healthBack.rectTransform.localScale = Vector3.one * pulse;
            }
            _hurt.color = new Color(1f, 0.1f, 0.12f, hp != null && human ? hp.HurtFlash * 0.55f : 0f);

            _roleHuman.enabled = human;
            _roleAi.enabled = !human;
        }
    }
}
