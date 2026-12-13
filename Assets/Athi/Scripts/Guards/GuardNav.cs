using System.Collections.Generic;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace Athi
{
    /// <summary>
    /// The NavMesh guards and stones walk on, built when a match starts from every collider on world layers, so
    /// nothing has to be baked by hand. If the scene already has a NavMesh baked in the editor, that one is used instead
    /// (and doesn't follow moved objects).
    ///
    /// Things that move (pushable blocks, bridge pads) are kept separate from the rest of the level: when one has moved
    /// and come to rest (or once a second while it keeps moving), only the NavMesh tiles around it are rebuilt, on a
    /// worker thread, and everyone walking re-plans their path. The forklift and doors are left out and handled with
    /// carving (see Forklift, Door).
    /// </summary>
    public static class GuardNav
    {
        // small tiles: a moved block only rebuilds the few tiles (~11 m square) it touches
        const int TileSize = 64;
        const float MovedDist = 0.05f, MovedAngle = 2f;
        const float SettleTime = 0.15f, MaxInterval = 1f;

        static NavMeshData _data;
        static NavMeshDataInstance _instance;
        static NavMeshBuildSettings _settings;
        static Bounds _bounds;
        static AsyncOperation _op;

        static readonly List<NavMeshBuildSource> _static = new(), _sources = new(), _tmp = new();
        static readonly List<NavMeshBuildMarkup> _markups = new(), _none = new();
        static readonly List<Transform> _dynamic = new();
        static readonly List<Pose> _bakedPose = new(), _lastPose = new();
        static float _still, _since;

        static bool Needed => Guard.All.Count > 0 || Stone.All.Count > 0;

        public static void Build()
        {
            _op = null;
            if (_instance.valid) _instance.Remove();
            _data = null;
            if (!Needed) return;
            // a NavMesh baked in the editor wins
            if (NavMesh.CalculateTriangulation().vertices.Length > 0) return;

            Physics.SyncTransforms();
            _settings = NavMesh.GetSettingsByID(0);
            _settings.overrideTileSize = true;
            _settings.tileSize = TileSize;

            // the things that move
            _dynamic.Clear();
            foreach (var p in Pushable.All) if (p != null) _dynamic.Add(p.transform);
            foreach (var h in Hackable.All) if (h is BridgePad) _dynamic.Add(h.transform);

            // everything else, once: left out what NavMeshModifiers say, and the moving things (added separately)
            _markups.Clear();
            foreach (var m in Object.FindObjectsByType<NavMeshModifier>(FindObjectsSortMode.None))
            {
                if (!m.isActiveAndEnabled || !m.AffectsAgentType(_settings.agentTypeID)) continue;
                _markups.Add(new NavMeshBuildMarkup
                {
                    root = m.transform,
                    ignoreFromBuild = m.ignoreFromBuild,
                    overrideArea = m.overrideArea,
                    area = m.area,
                    applyToChildren = m.applyToChildren,
                });
            }
            foreach (var t in _dynamic) _markups.Add(new NavMeshBuildMarkup { root = t, ignoreFromBuild = true, applyToChildren = true });
            _static.Clear();
            NavMeshBuilder.CollectSources(null, Layers.World, NavMeshCollectGeometry.PhysicsColliders, 0, _markups, _static);
            Filter(_static);

            // the whole level, with room for blocks to be pushed a long way
            bool any = false;
            _bounds = default;
            foreach (var s in _static)
            {
                if (s.component is not Collider c) continue;
                if (!any) { _bounds = c.bounds; any = true; }
                else _bounds.Encapsulate(c.bounds);
            }
            if (!any) _bounds = new Bounds(Vector3.zero, Vector3.one * 100f);
            _bounds.Expand(new Vector3(40f, 20f, 40f));

            CollectDynamic();
            _data = NavMeshBuilder.BuildNavMeshData(_settings, _sources, _bounds, Vector3.zero, Quaternion.identity);
            _instance = NavMesh.AddNavMeshData(_data);
            _still = _since = 0f;
        }

        /// <summary>Like NavMeshSurface: agents and obstacles are never walked on.</summary>
        static void Filter(List<NavMeshBuildSource> list)
        {
            list.RemoveAll(s => s.component != null &&
                (s.component.GetComponent<NavMeshAgent>() != null || s.component.GetComponent<NavMeshObstacle>() != null));
        }

        /// <summary>The level plus the moving things where they are now (and remembers where that is).</summary>
        static void CollectDynamic()
        {
            _sources.Clear();
            _sources.AddRange(_static);
            _bakedPose.Clear();
            _lastPose.Clear();
            foreach (var t in _dynamic)
            {
                var pose = t != null ? new Pose(t.position, t.rotation) : default;
                _bakedPose.Add(pose);
                _lastPose.Add(pose);
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                _tmp.Clear();
                NavMeshBuilder.CollectSources(t, Layers.World, NavMeshCollectGeometry.PhysicsColliders, 0, _none, _tmp);
                Filter(_tmp);
                _sources.AddRange(_tmp);
            }
        }

        static bool Differs(Pose a, Transform t) =>
            (a.position - t.position).sqrMagnitude > MovedDist * MovedDist || Quaternion.Angle(a.rotation, t.rotation) > MovedAngle;

        /// <summary>Called every frame by Game on the human's machine: re-bakes around things that moved.</summary>
        public static void Tick(float dt)
        {
            if (_data == null) return;
            if (_op != null)
            {
                if (!_op.isDone) return;
                _op = null;
                Guard.RepathAll();
                Stone.RepathAll();
            }

            bool moved = false, moving = false;
            for (int i = 0; i < _dynamic.Count; i++)
            {
                var t = _dynamic[i];
                if (t == null) continue;
                if (Differs(_bakedPose[i], t)) moved = true;
                if (Differs(_lastPose[i], t)) { moving = true; _lastPose[i] = new Pose(t.position, t.rotation); }
            }
            if (!moved) { _since = 0f; _still = 0f; return; }
            _since += dt;
            _still = moving ? 0f : _still + dt;
            if (_still < SettleTime && _since < MaxInterval) return;

            CollectDynamic();
            _op = NavMeshBuilder.UpdateNavMeshDataAsync(_data, _settings, _sources, _bounds);
            _since = _still = 0f;
        }
    }
}
