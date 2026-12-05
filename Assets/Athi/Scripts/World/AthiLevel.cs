using UnityEngine;

namespace Athi
{
    /// <summary>Marks a level root. If the scene has none, Athi builds its test playground at runtime.</summary>
    public class AthiLevel : MonoBehaviour
    {
        [Tooltip("Use Athi's cartoony sky colour, ambient light and fog when the game starts.")]
        public bool applyAthiLook = true;
    }
}
