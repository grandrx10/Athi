using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace Athi
{
    /// <summary>
    /// Builds the NavMesh the guards walk on when a match starts (from every collider on world layers), so
    /// nothing has to be baked by hand. If the scene already has a baked NavMesh, that one is used instead.
    /// </summary>
    public static class GuardNav
    {
        static NavMeshSurface _surface;

        public static void Build()
        {
            if (Guard.All.Count == 0) return;
            if (_surface == null)
            {
                // a NavMesh baked in the editor wins
                if (NavMesh.CalculateTriangulation().vertices.Length > 0) return;
                var go = new GameObject("Athi NavMesh");
                _surface = go.AddComponent<NavMeshSurface>();
                _surface.collectObjects = CollectObjects.All;
                _surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
                _surface.layerMask = Layers.World; // not the player, guards or cans
            }
            // rebuilt each match: the blocks are back where they started
            _surface.RemoveData();
            _surface.BuildNavMesh();
        }
    }
}
