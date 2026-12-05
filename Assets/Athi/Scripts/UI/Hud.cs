using UnityEngine;
using UnityEngine.UI;

namespace Athi
{
    /// <summary>
    /// In-game HUD — icons only, no text.
    ///   Human: a small dot; it turns into a hand over a pushable block (and glows while pushing).
    ///   AI in a device: red brackets when the crosshair is on another hackable device.
    ///   Corner: which role you are (person / chip). Esc: resume (▶) or leave (✕).
    /// </summary>
    public class Hud : MonoBehaviour
    {
        Canvas _canvas;
        Image _dot, _hand, _brackets, _roleHuman, _roleAi, _grab;
        RectTransform _pause;
        Button _swap;

        public void Build()
        {
            _canvas = UIKit.Canvas("HUD", 5, transform);
            var root = _canvas.transform;
            var c = new Vector2(0.5f, 0.5f);
            _dot = UIKit.Image(root, "Dot", Icons.Dot, new Color(1, 1, 1, 0.85f), c, Vector2.zero, new Vector2(9, 9));
            // grab marker: sits on the ledge itself (anchored bottom-left so screen pixels map directly)
            _grab = UIKit.Image(root, "Grab", Icons.Grab, UIKit.Mint, Vector2.zero, Vector2.zero, new Vector2(64, 64));
            _hand = UIKit.Image(root, "Hand", Icons.Hand, UIKit.Cream, c, Vector2.zero, new Vector2(46, 46));
            _brackets = UIKit.Image(root, "Brackets", Icons.Brackets, UIKit.Accent, c, Vector2.zero, new Vector2(70, 70));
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
            bool canPush = human && motor != null && motor.PushCandidate != null;
            bool hanging = human && motor != null && (motor.Mode == HumanMode.Hang || motor.Mode == HumanMode.Climb);

            _dot.enabled = human && !paused && !pushing && !canPush;
            PlaceGrabMarker(human && !paused && motor != null && motor.CanGrab, motor);
            _dot.color = new Color(1, 1, 1, hanging ? 0.35f : 0.85f);
            _hand.enabled = human && !paused && (pushing || canPush);
            _hand.color = pushing ? UIKit.Mint : new Color(1, 1, 1, 0.8f);
            _hand.rectTransform.localScale = Vector3.one * (pushing ? 1.15f : 1f);

            var ai = g.AI;
            _brackets.enabled = !human && !paused && ai != null && ai.InDevice && ai.HoveringDevice;
            if (_brackets.enabled)
                _brackets.rectTransform.localScale = Vector3.one * (1f + Mathf.Sin(Time.unscaledTime * 10f) * 0.06f);

            _roleHuman.enabled = human;
            _roleAi.enabled = !human;
        }
    }
}
