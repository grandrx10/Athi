using UnityEngine;

namespace Athi
{
    /// <summary>Where the human starts. Place it about 1 m above the floor (the player's root is at the hips).</summary>
    public class SpawnPoint : MonoBehaviour
    {
        public static Transform Find()
        {
            var sp = Object.FindAnyObjectByType<SpawnPoint>();
            if (sp != null) return sp.transform;
            var go = new GameObject("SpawnPoint (default)");
            go.transform.position = new Vector3(0, 1f, 0);
            go.AddComponent<SpawnPoint>();
            return go.transform;
        }

        void OnDrawGizmos()
        {
            Gizmos.color = new Color(0.3f, 0.9f, 1f, 0.8f);
            Gizmos.DrawWireCube(transform.position + Vector3.up * 0.03f, new Vector3(0.7f, 1.95f, 0.7f));
            Gizmos.DrawRay(transform.position + Vector3.up * 0.75f, transform.forward * 0.8f);
        }
    }
}
