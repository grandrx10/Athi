using System.Collections.Generic;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace Athi
{
    /// <summary>
    /// A sliding door the AI can hack from wherever it can see it. It has two hacks, each with its own marker:
    ///   Open / close: slides the panels apart or back. Not while locked.
    ///   Lock / unlock: locks it as it is (shut or open). A locked door can't be opened or closed, by anyone.
    /// The light on it is green while open, red while shut and dark while locked.
    ///
    /// Guards walk through it: one whose path goes through opens it, and it shuts behind them once they're through
    /// (unless it's locked). A door locked shut is a wall to them: they path around it. Hacking a door open draws the
    /// nearest guard that hears it, who walks to it and through to the other side; hacking it shut draws one to it.
    ///
    /// Put it on the root of the door (Athi > Make Selected Door). Panels: children with "door" in their name
    /// (LeftDoor, RightDoor); light: a child with "glow" in its name. Each panel slides away from the middle by its
    /// own width. Doors called "Door" with such children are set up by themselves at Play.
    /// </summary>
    public class Door : Hackable
    {
        public const string Msg = "athi.dor";

        [Header("Parts (found by name if empty)")]
        public Transform[] panels;
        public Renderer glowLight;

        [Header("State")]
        public bool startOpen;
        public bool startLocked;

        [Header("Motion")]
        [Tooltip("How far each panel slides. 0 = its own width.")]
        public float slideDistance = 0f;
        public float openTime = 0.4f;
        [Tooltip("Seconds between hacks.")]
        public float hackCooldown = 0.6f;

        [Header("Guards")]
        [Tooltip("A guard whose path goes through the door within this many metres opens it.")]
        public float guardOpenDistance = 2.8f;

        bool _open, _locked;
        float _t, _cd;
        Vector3[] _closedPos, _openPos;
        bool _ready;

        // doorway, in world space (the door doesn't move)
        Vector3 _center, _n, _right;
        float _halfWidth, _height;

        // guards going through
        bool _inUse;
        float _clearFor;

        NavMeshObstacle _block;
        Material _lightMat;
        Color _lightColor;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        static readonly Color Green = new(0.2f, 1f, 0.35f), Red = new(1f, 0.12f, 0.1f), Dark = new(0.03f, 0.03f, 0.035f);

        public bool IsOpen => _open;
        public bool Locked => _locked;

        public override Transform ViewPoint => transform;
        public override bool Possessable => false;
        public override Sprite Icon => Icons.DoorClosed;
        public override Vector3 MarkerPoint => glowLight != null ? glowLight.bounds.center : _center + Vector3.up * (_height * 0.8f);
        public override int ActionCount => 2;
        public override Sprite ActionIcon(int action) => action == 0 ? (_open ? Icons.DoorOpen : Icons.DoorClosed) : (_locked ? Icons.Lock : Icons.Unlock);
        public override bool ActionAvailable(int action) => _cd <= 0f && (action != 0 || !_locked);
        public override float ActionCooldown01(int action) => Mathf.Clamp01(_cd / Mathf.Max(0.01f, hackCooldown));
        public override bool Available => _cd <= 0f;

        /// <summary>Where the door's noise comes from: the middle of the doorway, at floor level.</summary>
        public Vector3 NoisePoint => _center;

        static bool Authority => Game.I == null || Game.I.HumanAuthority;

        // ------------------------------------------------------------------ setup

        void Awake() => Setup();

        void Setup()
        {
            if (_ready) return;
            _ready = true;
            FindParts();

            // the doorway: the panels' box, in the door's own space
            var b = LocalBounds(panels);
            bool alongX = b.size.x >= b.size.z;
            Vector3 axisL = alongX ? Vector3.right : Vector3.forward;
            _right = Flat(transform.TransformDirection(axisL));
            _n = Flat(transform.TransformDirection(alongX ? Vector3.forward : Vector3.right));
            Vector3 c = transform.TransformPoint(b.center);
            Vector3 lossy = transform.lossyScale;
            _halfWidth = (alongX ? b.extents.x * lossy.x : b.extents.z * lossy.z);
            _height = b.size.y * lossy.y;
            _center = new Vector3(c.x, c.y - _height * 0.5f, c.z);

            _closedPos = new Vector3[panels.Length];
            _openPos = new Vector3[panels.Length];
            for (int i = 0; i < panels.Length; i++)
            {
                var p = panels[i];
                var pb = LocalBounds(new[] { p });
                float side = Mathf.Sign(Vector3.Dot(pb.center - b.center, axisL));
                if (side == 0f) side = 1f;
                float dist = slideDistance > 0f ? slideDistance : (alongX ? pb.size.x : pb.size.z) * 0.95f;
                Vector3 slide = transform.TransformVector(axisL * (side * dist));
                _closedPos[i] = p.localPosition;
                _openPos[i] = p.localPosition + (p.parent != null ? p.parent.InverseTransformVector(slide) : slide);

                // moving colliders, left out of the guards' NavMesh (they walk through; locked, the blocker stops them)
                if (p.GetComponent<Rigidbody>() == null)
                {
                    var rb = p.gameObject.AddComponent<Rigidbody>();
                    rb.isKinematic = true;
                }
                var mod = p.GetComponent<NavMeshModifier>();
                if (mod == null) mod = p.gameObject.AddComponent<NavMeshModifier>();
                mod.ignoreFromBuild = true;
            }

            // carved out of the NavMesh while the door is locked shut
            var go = new GameObject("NavBlock");
            go.transform.SetParent(transform, false);
            go.transform.position = c;
            go.transform.rotation = Quaternion.LookRotation(_n, Vector3.up);
            _block = go.AddComponent<NavMeshObstacle>();
            _block.shape = NavMeshObstacleShape.Box;
            Vector3 s = new(_halfWidth * 2f + 0.3f, _height, 0.5f);
            _block.size = new Vector3(s.x / Mathf.Max(0.01f, go.transform.lossyScale.x), s.y / Mathf.Max(0.01f, go.transform.lossyScale.y), s.z / Mathf.Max(0.01f, go.transform.lossyScale.z));
            _block.carving = true;
            _block.enabled = false;

            // our own glowing material on the light (whatever it was modelled with, e.g. ProBuilder's default,
            // may have no colour / emission to drive)
            if (glowLight != null)
            {
                _lightMat = new Material(Palette.Toon(Red, Red)) { name = "Door Light" };
                var mats = glowLight.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = _lightMat;
                glowLight.sharedMaterials = mats;
            }
            SetState(startOpen, startLocked, snap: true);
        }

        void FindParts()
        {
            if (panels == null || panels.Length == 0)
            {
                var list = new List<Transform>();
                foreach (var t in GetComponentsInChildren<Transform>(true))
                    if (t != transform && t.name.ToLowerInvariant().Contains("door") && t.GetComponent<Renderer>() != null) list.Add(t);
                panels = list.ToArray();
            }
            if (glowLight == null)
                foreach (var r in GetComponentsInChildren<Renderer>(true))
                    if (r.name.ToLowerInvariant().Contains("glow")) { glowLight = r; break; }
        }

        /// <summary>Bounds of these parts' renderers, in the door's own space.</summary>
        Bounds LocalBounds(Transform[] parts)
        {
            bool any = false;
            var b = new Bounds();
            foreach (var part in parts)
            {
                if (part == null) continue;
                foreach (var r in part.GetComponentsInChildren<Renderer>(true))
                {
                    var lb = r.localBounds;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 corner = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        Vector3 p = transform.InverseTransformPoint(r.transform.TransformPoint(corner));
                        if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                        else b.Encapsulate(p);
                    }
                }
            }
            if (!any) b = new Bounds(Vector3.zero, new Vector3(2f, 2.5f, 0.2f));
            return b;
        }

        public override void ResetDevice()
        {
            base.ResetDevice();
            Setup();
            _cd = 0f;
            _inUse = false;
            _clearFor = 0f;
            SetState(startOpen, startLocked, snap: true);
        }

        // ------------------------------------------------------------------ state

        void SetState(bool open, bool locked, bool snap = false)
        {
            _open = open;
            _locked = locked;
            if (snap)
            {
                _t = open ? 1f : 0f;
                PlacePanels();
                _lightColor = TargetLight();
            }
            if (_block != null) _block.enabled = _locked && !_open;
        }

        Color TargetLight() => _locked ? Dark : _open ? Green : Red;

        /// <summary>Authority: change state and tell the other machine.</summary>
        void Change(bool open, bool locked)
        {
            if (open == _open && locked == _locked) return;
            SetState(open, locked);
            if (!open) { _inUse = false; _clearFor = 0f; }
            SendState();
        }

        // ------------------------------------------------------------------ hacking (human's machine)

        public override void Activate(int action)
        {
            if (!ActionAvailable(action)) return;
            _cd = hackCooldown;
            Flash();
            if (action == 0)
            {
                bool open = !_open;
                Change(open, _locked);
                Noise.EmitDoor(this, through: open); // opened: a guard comes through; shut: one comes to look
            }
            else Change(_open, !_locked);
        }

        public override void Activate() => Activate(0);

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            float dt = Time.deltaTime;
            if (_cd > 0f) _cd = Mathf.Max(0f, _cd - dt);

            float target = _open ? 1f : 0f;
            if (!Mathf.Approximately(_t, target))
            {
                _t = Mathf.MoveTowards(_t, target, dt / Mathf.Max(0.05f, openTime));
                PlacePanels();
            }

            if (_lightMat != null)
            {
                _lightColor = Color.Lerp(_lightColor, TargetLight(), 1f - Mathf.Exp(-12f * dt));
                float glow = _locked ? 0f : 1.8f;
                _lightMat.SetColor(BaseColorId, _lightColor * (_locked ? 1f : 1.6f));
                _lightMat.SetColor(EmissionId, _lightColor * glow);
            }

            var g = Game.I;
            if (Authority && g != null && g.Phase == Phase.Playing && !_locked) GuardTraffic(dt, g.Human);
        }

        void PlacePanels()
        {
            if (panels == null || _closedPos == null) return;
            float s = _t * _t * (3f - 2f * _t);
            for (int i = 0; i < panels.Length; i++)
                if (panels[i] != null) panels[i].localPosition = Vector3.Lerp(_closedPos[i], _openPos[i], s);
        }

        /// <summary>Opens for guards walking through it, and shuts behind them once they (and the human) are clear.</summary>
        void GuardTraffic(float dt, HumanPlayer human)
        {
            bool want = false, occupied = false;
            foreach (var guard in Guard.All)
            {
                if (guard.Dead) continue;
                Vector3 rel = guard.Feet - _center;
                if (Mathf.Abs(rel.y) > 2.5f) continue; // another floor
                float along = Vector3.Dot(rel, _n), lat = Vector3.Dot(rel, _right);
                if (Mathf.Abs(lat) > _halfWidth + guardOpenDistance || Mathf.Abs(along) > guardOpenDistance + 1f) continue;
                if (Mathf.Abs(along) < 1.3f && Mathf.Abs(lat) < _halfWidth + 0.6f) occupied = true;
                if (!_open && guard.PathCrosses(_center, _n, _right, _halfWidth + 0.2f, guardOpenDistance)) want = true;
            }

            if (want && !_open) Change(true, false);
            if (!_open) return;

            if (occupied) { _inUse = true; _clearFor = 0f; return; }
            if (!_inUse) return; // opened by the AI and no guard has used it yet: stays open

            // a guard went through and everyone is clear: shut it behind them
            if (human != null)
            {
                Vector3 rel = human.transform.position + Vector3.down * 0.9f - _center;
                if (Mathf.Abs(Vector3.Dot(rel, _n)) < 0.9f && Mathf.Abs(Vector3.Dot(rel, _right)) < _halfWidth + 0.5f && Mathf.Abs(rel.y) < 2.5f) { _clearFor = 0f; return; }
            }
            foreach (var p in Pushable.All)
            {
                Vector3 rel = p.Center - _center;
                if (Mathf.Abs(Vector3.Dot(rel, _n)) < 0.6f && Mathf.Abs(Vector3.Dot(rel, _right)) < _halfWidth + 0.5f) { _clearFor = 0f; return; }
            }
            _clearFor += dt;
            if (_clearFor > 0.6f) Change(false, false);
        }

        // ------------------------------------------------------------------ guards

        /// <summary>A walkable spot about 1.6 m from the doorway, on the side 'from' is on (or the far side).</summary>
        public Vector3 SideSpot(Vector3 from, bool far)
        {
            float side = Mathf.Sign(Vector3.Dot(from - _center, _n));
            if (side == 0f) side = 1f;
            if (far) side = -side;
            return _center + _n * (side * 1.6f);
        }

        // ------------------------------------------------------------------ network

        void SendState()
        {
            if (!Net.Online) return;
            using var w = Net.Writer(8);
            w.WriteValueSafe(Id);
            w.WriteValueSafe(_open);
            w.WriteValueSafe(_locked);
            Net.Send(Msg, w);
        }

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out int id);
            r.ReadValueSafe(out bool open);
            r.ReadValueSafe(out bool locked);
            if (Authority) return;
            if (Find(id) is Door d) d.SetState(open, locked);
        }

        // ------------------------------------------------------------------ helpers

        static Vector3 Flat(Vector3 v)
        {
            v.y = 0;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        void OnDrawGizmosSelected()
        {
            if (!Application.isPlaying) return;
            Gizmos.color = _locked ? Color.gray : _open ? Color.green : Color.red;
            Gizmos.DrawLine(_center - _right * _halfWidth, _center + _right * _halfWidth);
            Gizmos.DrawRay(_center, _n * 1.6f);
            Gizmos.DrawRay(_center, -_n * 1.6f);
        }
    }
}
