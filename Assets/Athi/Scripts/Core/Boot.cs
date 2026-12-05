using UnityEngine;

namespace Athi
{
    /// <summary>Creates the Game object when Play starts, so no scene setup is required.</summary>
    public static class Boot
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        {
            if (Object.FindAnyObjectByType<Game>() != null) return;
            new GameObject("Athi").AddComponent<Game>();
        }
    }
}
