using UnityEngine;

namespace Athi
{
    public static class Layers
    {
        /// <summary>The human lives on "Ignore Raycast" so world queries (ledges, pushing, AI hover) never hit it,
        /// while its CharacterController still collides with everything.</summary>
        public const int Player = 2;

        /// <summary>World geometry for movement and hacking queries.</summary>
        public static int World => Physics.DefaultRaycastLayers & ~(1 << Player) & ~(1 << 5);

        public static void SetRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform c in go.transform) SetRecursive(c.gameObject, layer);
        }
    }
}
