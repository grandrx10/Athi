using UnityEngine;
using UnityEngine.InputSystem;

namespace Athi
{
    /// <summary>Thin wrapper over the Input System devices. Gameplay input is muted while the pause overlay is open.</summary>
    public static class Inp
    {
        public const float MouseSensitivity = 0.09f; // degrees per pixel

        static Keyboard K => Keyboard.current;
        static Mouse M => Mouse.current;

        public static bool Blocked => Game.I != null && Game.I.Paused;

        public static bool Held(Key k) => !Blocked && K != null && K[k].isPressed;
        public static bool Down(Key k) => !Blocked && K != null && K[k].wasPressedThisFrame;
        /// <summary>Ignores the pause state (for Esc).</summary>
        public static bool DownRaw(Key k) => K != null && K[k].wasPressedThisFrame;

        public static Vector2 Move
        {
            get
            {
                if (Blocked || K == null) return Vector2.zero;
                var v = new Vector2((K.dKey.isPressed ? 1 : 0) - (K.aKey.isPressed ? 1 : 0),
                                    (K.wKey.isPressed ? 1 : 0) - (K.sKey.isPressed ? 1 : 0));
                return v.sqrMagnitude > 1 ? v.normalized : v;
            }
        }

        public static Vector2 LookDelta => Blocked || M == null ? Vector2.zero : M.delta.ReadValue() * MouseSensitivity;
        public static Vector2 RawMouseDelta => M == null ? Vector2.zero : M.delta.ReadValue();
        public static Vector2 MousePosition => M == null ? Vector2.zero : M.position.ReadValue();
        public static float Scroll => Blocked || M == null ? 0 : M.scroll.ReadValue().y;
        public static bool LeftDown => !Blocked && M != null && M.leftButton.wasPressedThisFrame;
        public static bool RightHeld => !Blocked && M != null && M.rightButton.isPressed;
    }
}
