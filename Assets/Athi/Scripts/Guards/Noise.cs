using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Things that draw guards: a vending machine going off, a can landing, the human's steps. Device noises are
    /// heard through walls within a guard's hearing range (guards further away still come if they can see the spot);
    /// the human's steps only within their own radius, and only with nothing solid in between.
    /// Only the machine that simulates the guards (the human's) acts on it.
    /// </summary>
    public static class Noise
    {
        public static void Emit(Vector3 position)
        {
            if (Game.I != null && !Game.I.HumanAuthority) return;
            foreach (var g in Guard.All) g.Hear(position);
        }

        /// <summary>The human's own sounds (steps, landing): only guards within <paramref name="radius"/> hear them.</summary>
        public static void EmitPlayer(Vector3 position, float radius)
        {
            if (Game.I != null && !Game.I.HumanAuthority) return;
            foreach (var g in Guard.All) g.Hear(position, radius);
        }

        // how far the human's sounds carry
        public const float CrouchRadius = 3f, WalkRadius = 6f, RunRadius = 10f, LandRadius = 6f;
    }
}
