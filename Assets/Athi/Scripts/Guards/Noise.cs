using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Things that draw guards: a vending machine going off, a can landing. Every guard within its hearing
    /// range goes to look (walls don't matter); guards further away still come if they can see the spot.
    /// Only the machine that simulates the guards (the human's) acts on it.
    /// </summary>
    public static class Noise
    {
        public static void Emit(Vector3 position)
        {
            if (Game.I != null && !Game.I.HumanAuthority) return;
            foreach (var g in Guard.All) g.Hear(position);
        }
    }
}
