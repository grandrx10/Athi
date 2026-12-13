using System.Collections.Generic;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace Athi
{
    /// <summary>
    /// A forklift the AI can hack and drive. The AI's view goes third person around it (mouse orbits):
    ///   W / S: accelerate / brake and reverse.   A / D: steer.   E / Q: raise / lower the forks.   R: back to the human.
    /// It shoves blocks (Pushable) it drives into. Drive the forks under a block, raise them, and it's carried: it
    /// goes where the forklift goes until the forks set it down on something. The human can stand on it (body or
    /// forks) and rides along.
    ///
    /// Set up: put it on the root of the model (Athi > Make Selected Forklift); the model's front is its blue axis.
    /// The forks are the children called "LiftLegs" or "Fork..." (or set 'fork' by hand): they're gathered under one
    /// "Fork" pivot that slides up and down. Simulated on the human's machine; the AI's inputs are streamed to it.
    /// </summary>
    [DefaultExecutionOrder(-20)] // moves before the human's motor, which then rides along (Rideable)
    public class Forklift : Hackable
    {
        public const string Msg = "athi.frk";

        [Header("Parts (found automatically if empty)")]
        [Tooltip("The part that goes up and down. Empty: the Fork Parts are gathered under a new \"Fork\".")]
        public Transform fork;
        [Tooltip("The pieces that go up and down together (the forks). Empty: children called \"LiftLegs\" / \"Fork...\".")]
        public Transform[] forkParts;

        [Header("Driving")]
        public float maxSpeed = 4.5f;
        public float reverseSpeed = 2.5f;
        public float acceleration = 4f;
        public float braking = 10f;
        [Tooltip("Degrees per second at full lock, once it's rolling.")]
        public float turnRate = 70f;
        public float gravity = 20f;

        [Header("Forks")]
        [Tooltip("Lowest the bottom of the forks goes, above the ground under the wheels.")]
        public float forkMinHeight = 0.03f;
        [Tooltip("Highest the bottom of the forks goes, above the ground under the wheels.")]
        public float forkMaxHeight = 2.2f;
        public float liftSpeed = 0.9f;
        [Tooltip("Blocks with their bottom this far below the top of the forks (or less) count as sitting on them.")]
        public float slipUnder = 0.3f;

        [Header("Camera")]
        public float cameraDistance = 6.5f;
        public float cameraPitch = 18f;
        public float fov = 70f;

        // pose
        Vector3 _startPos;
        float _startYaw, _yaw, _speed, _fall;
        float _lift, _minLift, _maxLift; // fork offset from where it was modelled (m, up)
        Vector3 _forkBase;

        // shapes in the forklift's own space (lift 0)
        Vector3 _hullC, _hullHalf, _tineC, _tineHalf, _upperC, _upperHalf;
        bool _hasUpper;

        // input (AI)
        float _thr, _steer, _liftIn;

        // camera (AI)
        Transform _view;
        float _camYaw, _camPitch;

        // network
        Vector3 _netPos;
        float _netYaw, _netLift, _dirty;
        bool _hasNet;

        bool _ready;
        readonly List<Pushable> _carried = new();
        readonly HashSet<Pushable> _pushed = new();
        readonly Collider[] _overlaps = new Collider[32];

        const float Skin = 0.02f;
        static bool Authority => Game.I == null || Game.I.HumanAuthority;

        public override Transform ViewPoint => _view != null ? _view : transform;
        public override float ViewFov => fov;
        public override Sprite Icon => Icons.Forklift;
        public override bool HideModelWhenPossessed => false;
        public override Vector3 MarkerPoint => transform.TransformPoint(_hullC) + Vector3.up * (_hullHalf.y + 0.3f);

        // ------------------------------------------------------------------ setup

        void Awake() => Setup();

        void Setup()
        {
            if (_ready) return;
            _ready = true;
            _startPos = transform.position;
            _startYaw = _yaw = transform.eulerAngles.y;
            transform.rotation = Quaternion.Euler(0, _yaw, 0);

            GatherFork();

            // body: everything that isn't the forks
            var hull = LocalBounds(r => fork == null || !r.transform.IsChildOf(fork));
            _hullC = hull.center;
            _hullHalf = hull.extents;
            float ground = hull.min.y; // bottom of the wheels

            if (fork != null)
            {
                _forkBase = fork.localPosition;
                var fb = LocalBounds(r => r.transform.IsChildOf(fork));
                // the flat bit you lift with: the bottom slab of the forks
                float thick = Mathf.Min(fb.size.y, 0.12f);
                _tineC = new Vector3(fb.center.x, fb.min.y + thick * 0.5f, fb.center.z);
                _tineHalf = new Vector3(fb.extents.x, thick * 0.5f, fb.extents.z);
                // anything taller on the forks (a back plate): a box at the back
                _hasUpper = fb.size.y > 0.25f;
                if (_hasUpper)
                {
                    float depth = Mathf.Min(0.25f, fb.size.z);
                    _upperC = new Vector3(fb.center.x, (fb.min.y + thick + fb.max.y) * 0.5f, fb.min.z + depth * 0.5f);
                    _upperHalf = new Vector3(fb.extents.x, (fb.max.y - fb.min.y - thick) * 0.5f, depth * 0.5f);
                }
                float bottom = fb.min.y - ground;
                _minLift = forkMinHeight - bottom;
                _maxLift = Mathf.Max(_minLift, forkMaxHeight - bottom);
                if (fork.GetComponent<Rideable>() == null) fork.gameObject.AddComponent<Rideable>();
                EnsureColliders(fork);
            }

            // moving colliders; out of the guards' NavMesh (carved out where it stands instead)
            var rb = GetComponent<Rigidbody>();
            if (rb == null) rb = gameObject.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.interpolation = RigidbodyInterpolation.None;
            if (GetComponent<Rideable>() == null) gameObject.AddComponent<Rideable>();
            var mod = GetComponent<NavMeshModifier>();
            if (mod == null) mod = gameObject.AddComponent<NavMeshModifier>();
            mod.ignoreFromBuild = true;
            var obs = GetComponent<NavMeshObstacle>();
            if (obs == null) obs = gameObject.AddComponent<NavMeshObstacle>();
            obs.shape = NavMeshObstacleShape.Box;
            obs.center = _hullC;
            obs.size = _hullHalf * 2f;
            obs.carving = true;
            obs.carveOnlyStationary = true;
            EnsureColliders(transform);

            _view = new GameObject("View").transform;
            _view.SetParent(transform, false);
            _camPitch = cameraPitch;
            UpdateView();
        }

        /// <summary>Finds the forks: 'fork', else every child called LiftLegs / Fork... under one new pivot.</summary>
        void GatherFork()
        {
            if (fork != null) return;
            var parts = new List<Transform>();
            if (forkParts != null)
                foreach (var t in forkParts)
                    if (t != null && t != transform) parts.Add(t);
            bool byName = parts.Count == 0; // nothing assigned: look for them by name
            foreach (var t in GetComponentsInChildren<Transform>(true))
            {
                if (!byName) break;
                if (t == transform) continue;
                string n = t.name.ToLowerInvariant();
                if (!n.Contains("liftleg") && !n.StartsWith("fork")) continue;
                bool nested = false;
                foreach (var p in parts) if (t.IsChildOf(p)) { nested = true; break; }
                if (!nested) parts.Add(t);
            }
            if (parts.Count == 0) return;
            if (parts.Count == 1 && parts[0].parent == transform && parts[0].name.ToLowerInvariant().StartsWith("fork")) { fork = parts[0]; return; }
            fork = new GameObject("Fork").transform;
            fork.SetParent(transform, false);
            foreach (var p in parts) p.SetParent(fork, true);
        }

        /// <summary>The human stands on it and the AI hovers it through colliders: every visible part gets one.</summary>
        void EnsureColliders(Transform root)
        {
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (root == transform && fork != null && mf.transform.IsChildOf(fork)) continue;
                if (mf.GetComponent<Collider>() == null && mf.sharedMesh != null) mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
            }
        }

        /// <summary>Bounds of the renderers that pass 'filter', in the forklift's own space.</summary>
        Bounds LocalBounds(System.Func<Renderer, bool> filter)
        {
            bool any = false;
            var b = new Bounds();
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || !filter(r)) continue;
                var lb = r.localBounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = transform.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                    else b.Encapsulate(p);
                }
            }
            if (!any) b = new Bounds(Vector3.up * 0.8f, new Vector3(1.2f, 1.6f, 2.4f));
            return b;
        }

        public override void ResetDevice()
        {
            base.ResetDevice();
            Setup();
            _speed = _fall = 0f;
            _thr = _steer = _liftIn = 0f;
            _camYaw = 0f;
            _camPitch = cameraPitch;
            _carried.Clear();
            _hasNet = false;
            _dirty = 0f;
            Apply(_startPos, _startYaw, Mathf.Clamp(0f, _minLift, _maxLift));
            Physics.SyncTransforms();
            UpdateView();
        }

        // ------------------------------------------------------------------ input

        public override void Drive(Vector2 move, float lift)
        {
            _thr = Mathf.Clamp(move.y, -1f, 1f);
            _steer = Mathf.Clamp(move.x, -1f, 1f);
            _liftIn = Mathf.Clamp(lift, -1f, 1f);
        }

        public override void Control(Vector2 look)
        {
            _camYaw += look.x;
            _camPitch = Mathf.Clamp(_camPitch - look.y, -5f, 70f);
        }

        // over the network the AI's driving inputs go to the human's machine, which drives
        public override void GetControlState(out float a, out float b, out float c) { a = _thr; b = _steer; c = _liftIn; }
        public override void SetControlState(float a, float b, float c) => Drive(new Vector2(b, a), c);

        // ------------------------------------------------------------------ simulation (human's machine)

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f || !_ready) return;
            var g = Game.I;
            if (g == null || g.Phase != Phase.Playing) return;
            if (!Authority) { UpdateRemote(dt); return; }
            if (g.Paused && g.Solo) return;
            Simulate(dt);
            if (_dirty > 0f) _dirty -= dt;
        }

        void Simulate(float dt)
        {
            bool on = Possessed;
            float thr = on ? _thr : 0f, steer = on ? _steer : 0f, liftIn = on ? _liftIn : 0f;

            // speed: W forward, S brakes then reverses
            float target = thr > 0f ? thr * maxSpeed : thr * reverseSpeed;
            bool braking = Mathf.Abs(thr) < 0.01f || (Mathf.Sign(target) != Mathf.Sign(_speed) && Mathf.Abs(_speed) > 0.05f);
            _speed = Mathf.MoveTowards(_speed, target, (braking ? this.braking : acceleration) * dt);

            Vector3 pos = transform.position;
            float startYaw = _yaw;
            Vector3 startPos = pos;
            float startLift = _lift;
            FindOnForks(_carried, includeSupported: false);

            // turn (steering bites once it rolls; backwards it turns the other way, like a car)
            float turn = steer * turnRate * Mathf.Clamp01(Mathf.Abs(_speed) / 1.2f) * Mathf.Sign(_speed) * dt;
            if (Mathf.Abs(turn) > 1e-4f)
            {
                if (!Overlaps(pos, _yaw + turn, _lift)) Move(pos, _yaw + turn, _lift);
                else _speed *= 0.5f;
            }

            // drive (shoving blocks)
            if (Mathf.Abs(_speed) > 1e-3f)
            {
                Vector3 move = Quaternion.Euler(0, _yaw, 0) * Vector3.forward * (_speed * dt);
                float allowed = Sweep(move);
                if (allowed < move.magnitude - 1e-4f) _speed = 0f;
                if (allowed > 1e-5f) Move(transform.position + move.normalized * allowed, _yaw, _lift);
            }

            // stay on the ground
            Settle(dt);

            // forks
            if (Mathf.Abs(liftIn) > 0.01f) Lift(Mathf.Clamp(_lift + liftIn * liftSpeed * dt, _minLift, _maxLift));

            Physics.SyncTransforms();
            if ((transform.position - startPos).sqrMagnitude > 1e-8f || Mathf.Abs(_yaw - startYaw) > 1e-4f || Mathf.Abs(_lift - startLift) > 1e-5f) _dirty = 1f;
            if (transform.position.y < -60f) ResetDevice();
        }

        /// <summary>Puts the forklift (and whatever is on its forks) here.</summary>
        void Move(Vector3 pos, float yaw, float lift)
        {
            Matrix4x4 before = ForkFrame(transform.position, _yaw, _lift);
            Quaternion turn = Quaternion.Euler(0, yaw - _yaw, 0);
            Apply(pos, yaw, lift);
            Matrix4x4 d = ForkFrame(pos, yaw, lift) * before.inverse;
            foreach (var pb in _carried)
                if (pb != null) pb.SetCarriedPose(d.MultiplyPoint3x4(pb.transform.position), turn * pb.transform.rotation);
            Physics.SyncTransforms();
        }

        void Apply(Vector3 pos, float yaw, float lift)
        {
            _yaw = yaw;
            _lift = lift;
            transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
            if (fork != null) fork.localPosition = _forkBase + (fork.parent != null ? fork.parent.InverseTransformVector(Vector3.up * lift) : Vector3.up * lift);
        }

        static Matrix4x4 ForkFrame(Vector3 pos, float yaw, float lift) => Matrix4x4.TRS(pos + Vector3.up * lift, Quaternion.Euler(0, yaw, 0), Vector3.one);

        // ------------------------------------------------------------------ shapes

        struct OBox
        {
            public Vector3 c, h;
            public Quaternion r;
            public bool tines;
        }

        readonly List<OBox> _boxes = new();

        /// <summary>The forklift's solid boxes (and its load's) at a pose, a little smaller so resting contact doesn't count.</summary>
        List<OBox> Boxes(Vector3 pos, float yaw, float lift)
        {
            _boxes.Clear();
            Quaternion r = Quaternion.Euler(0, yaw, 0);
            Vector3 s = transform.lossyScale;
            // the hull is lifted off the floor a bit: it rolls over small bumps
            Vector3 hh = Vector3.Scale(_hullHalf, s);
            Vector3 hc = pos + r * Vector3.Scale(_hullC, s) + Vector3.up * 0.08f;
            _boxes.Add(new OBox { c = hc, h = new Vector3(hh.x - Skin, hh.y - 0.08f, hh.z - Skin), r = r });
            if (fork != null)
            {
                Vector3 up = Vector3.up * lift;
                Vector3 th = Vector3.Scale(_tineHalf, s);
                _boxes.Add(new OBox { c = pos + r * Vector3.Scale(_tineC, s) + up + Vector3.up * 0.01f, h = new Vector3(th.x - Skin, Mathf.Max(0.005f, th.y - 0.01f), th.z - Skin), r = r, tines = true });
                if (_hasUpper)
                {
                    Vector3 uh = Vector3.Scale(_upperHalf, s);
                    _boxes.Add(new OBox { c = pos + r * Vector3.Scale(_upperC, s) + up, h = new Vector3(uh.x - Skin, uh.y - Skin, uh.z - Skin), r = r });
                }
            }
            if (_carried.Count > 0)
            {
                Matrix4x4 d = ForkFrame(pos, yaw, lift) * ForkFrame(transform.position, _yaw, _lift).inverse;
                Quaternion turn = Quaternion.Euler(0, yaw - _yaw, 0);
                foreach (var pb in _carried)
                {
                    Vector3 he = pb.HalfExtents;
                    _boxes.Add(new OBox { c = d.MultiplyPoint3x4(pb.Center) + Vector3.up * 0.03f, h = new Vector3(he.x - Skin, he.y - 0.03f, he.z - Skin), r = turn * pb.transform.rotation });
                }
            }
            return _boxes;
        }

        bool Ignored(Collider c)
        {
            var t = c.transform;
            if (t.IsChildOf(transform)) return true;
            foreach (var pb in _carried) if (pb != null && t.IsChildOf(pb.transform)) return true;
            return false;
        }

        /// <summary>The forks are under this block (it sits on them, or they slid in under it): they don't bump it.</summary>
        bool Under(OBox b, Collider c, out Pushable pb)
        {
            pb = c.GetComponentInParent<Pushable>();
            if (!b.tines || pb == null) return false;
            float top = b.c.y + b.h.y + 0.01f;
            return pb.Center.y - pb.HalfExtents.y >= top - slipUnder;
        }

        bool Overlaps(Vector3 pos, float yaw, float lift)
        {
            foreach (var b in Boxes(pos, yaw, lift))
            {
                int n = Physics.OverlapBoxNonAlloc(b.c, b.h, _overlaps, b.r, Layers.World, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    var c = _overlaps[i];
                    if (Ignored(c) || Under(b, c, out _)) continue;
                    return true;
                }
            }
            return false;
        }

        /// <summary>How far it can go along 'move' this frame, shoving blocks in the way.</summary>
        float Sweep(Vector3 move)
        {
            float dist = move.magnitude;
            Vector3 dir = move / dist;
            float allowed = dist;
            _pushed.Clear();
            foreach (var b in Boxes(transform.position, _yaw, _lift))
            {
                foreach (var h in Physics.BoxCastAll(b.c, b.h, dir, b.r, dist + Skin, Layers.World, QueryTriggerInteraction.Ignore))
                {
                    if (h.distance <= 0f || Ignored(h.collider) || Under(b, h.collider, out var pb)) continue;
                    if (pb != null && !pb.Falling)
                    {
                        if (_pushed.Contains(pb)) continue;
                        if (pb.TryMove(new Vector3(move.x, 0f, move.z), transform)) { _pushed.Add(pb); continue; }
                    }
                    allowed = Mathf.Min(allowed, Mathf.Max(0f, h.distance - Skin));
                }
            }
            return allowed;
        }

        /// <summary>Keeps the wheels on the ground: falls when there's nothing under it, steps onto small bumps.</summary>
        void Settle(float dt)
        {
            Quaternion r = transform.rotation;
            Vector3 s = transform.lossyScale;
            Vector3 hh = Vector3.Scale(_hullHalf, s);
            Vector3 center = transform.position + r * Vector3.Scale(_hullC, s);
            float bottom = center.y - hh.y;
            Vector3 thin = new(hh.x * 0.8f, 0.02f, hh.z * 0.8f);
            float reach = hh.y + Mathf.Max(0.1f, (_fall + gravity * dt) * dt) + 0.05f;
            float best = float.NegativeInfinity;
            foreach (var h in Physics.BoxCastAll(center, thin, Vector3.down, r, reach, Layers.World, QueryTriggerInteraction.Ignore))
            {
                if (h.distance <= 0f || Ignored(h.collider)) continue;
                float top = center.y - h.distance - thin.y;
                if (top > bottom + 0.25f) continue; // a wall it's touching, not the floor
                best = Mathf.Max(best, top);
            }
            float dy;
            if (best > bottom - 0.02f - Mathf.Max(0.1f, _fall * dt) && !float.IsNegativeInfinity(best))
            {
                _fall = 0f;
                dy = best - bottom;
                if (Mathf.Abs(dy) < 0.002f) return;
                dy = Mathf.Clamp(dy, -0.5f, 3f * dt + 0.02f); // ease up onto bumps
            }
            else
            {
                _fall = Mathf.Min(_fall + gravity * dt, 30f);
                dy = -_fall * dt;
                if (!float.IsNegativeInfinity(best)) dy = Mathf.Max(dy, best - bottom);
            }
            Move(transform.position + Vector3.up * dy, _yaw, _lift);
        }

        /// <summary>Raises / lowers the forks (and what's on them) toward 'want', as far as nothing is in the way.</summary>
        void Lift(float want)
        {
            if (fork == null) return;
            float dl = want - _lift;
            if (Mathf.Abs(dl) < 1e-5f) return;

            if (dl > 0f)
            {
                // raising: everything on the forks comes up too, even blocks still resting on the floor
                FindOnForks(_carried, includeSupported: true);
                var boxes = Boxes(transform.position, _yaw, _lift);
                int firstLoad = _hasUpper ? 3 : 2;
                for (int i = 1; i < boxes.Count; i++) // the forks, and everything on them (not the body)
                {
                    var b = boxes[i];
                    foreach (var h in Physics.BoxCastAll(b.c, b.h, Vector3.up, b.r, dl + Skin, Layers.World, QueryTriggerInteraction.Ignore))
                    {
                        if (h.distance <= 0f || Ignored(h.collider)) continue;
                        if (b.tines || i >= firstLoad) dl = Mathf.Min(dl, Mathf.Max(0f, h.distance - Skin));
                    }
                }
                if (dl > 1e-5f) Move(transform.position, _yaw, _lift + dl);
                return;
            }

            // lowering: the forks stop on whatever is under them; a load is set down when it touches something
            var tb = Boxes(transform.position, _yaw, _lift)[1];
            float down = -dl;
            foreach (var h in Physics.BoxCastAll(tb.c, tb.h, Vector3.down, tb.r, down + Skin, Layers.World, QueryTriggerInteraction.Ignore))
            {
                if (h.distance <= 0f || Ignored(h.collider)) continue;
                down = Mathf.Min(down, Mathf.Max(0f, h.distance - Skin));
            }
            // bottom of the stack first: once a block is set down, the ones stacked on it land on it in turn
            const float Raise = 0.1f; // cast with the bottom raised a little, so a block it's resting on counts as a hit
            for (int i = 0; i < _carried.Count; i++)
            {
                var pb = _carried[i];
                Vector3 he = pb.HalfExtents;
                Vector3 c = pb.Center + Vector3.up * (Raise * 0.5f);
                Vector3 castHe = new(he.x - Skin, he.y - Raise * 0.5f, he.z - Skin);
                float land = float.MaxValue;
                foreach (var h in Physics.BoxCastAll(c, castHe, Vector3.down, pb.transform.rotation, down + Raise + Skin, Layers.World, QueryTriggerInteraction.Ignore))
                {
                    if (h.distance <= 0f || Ignored(h.collider)) continue;
                    land = Mathf.Min(land, h.distance);
                }
                if (land == float.MaxValue) continue;
                // touches down: set it there and let go
                float drop = Mathf.Clamp(land - Raise, 0f, down);
                pb.SetCarriedPose(pb.transform.position + Vector3.down * drop, pb.transform.rotation);
                _carried.RemoveAt(i--);
                pb.Release();
            }
            if (down > 1e-5f) Move(transform.position, _yaw, _lift - down);
        }

        /// <summary>Blocks sitting on the forks (resting only on them, unless includeSupported).</summary>
        void FindOnForks(List<Pushable> list, bool includeSupported)
        {
            list.Clear();
            if (fork == null) return;
            Vector3 s = transform.lossyScale;
            float top = transform.position.y + (_tineC.y + _tineHalf.y) * s.y + _lift;
            foreach (var pb in Pushable.All)
            {
                if (pb == null || pb.Falling || !pb.isActiveAndEnabled) continue;
                Vector3 lp = transform.InverseTransformPoint(pb.Center);
                if (Mathf.Abs(lp.x - _tineC.x) > _tineHalf.x + 0.15f || Mathf.Abs(lp.z - _tineC.z) > _tineHalf.z + 0.15f) continue;
                float bottom = pb.Center.y - pb.HalfExtents.y;
                if (bottom < top - slipUnder || bottom > top + 0.08f) continue;
                if (!includeSupported && pb.SupportedIgnoring(transform)) continue;
                list.Add(pb);
            }

            // ...and blocks stacked on those (any number high), which come along with them
            for (int i = 0; i < list.Count; i++)
            {
                var below = list[i];
                float belowTop = below.Center.y + below.HalfExtents.y;
                Vector3 bhe = below.HalfExtents;
                foreach (var pb in Pushable.All)
                {
                    if (pb == null || pb.Falling || !pb.isActiveAndEnabled || list.Contains(pb)) continue;
                    float bottom = pb.Center.y - pb.HalfExtents.y;
                    if (Mathf.Abs(bottom - belowTop) > 0.08f) continue;
                    // its middle is over the block below
                    Vector3 lp = below.transform.InverseTransformDirection(pb.Center - below.Center); // metres, in its axes
                    if (Mathf.Abs(lp.x) > bhe.x + 0.05f || Mathf.Abs(lp.z) > bhe.z + 0.05f) continue;
                    list.Add(pb);
                }
            }
        }

        // ------------------------------------------------------------------ AI camera

        protected override void LateUpdate()
        {
            base.LateUpdate();
            UpdateView();
        }

        /// <summary>Third person: behind and above the forklift, turned by the mouse, pulled in by walls.</summary>
        void UpdateView()
        {
            if (_view == null) return;
            Vector3 s = transform.lossyScale;
            Vector3 focus = transform.position + transform.rotation * Vector3.Scale(_hullC, s) + Vector3.up * (_hullHalf.y * s.y * 0.6f);
            Quaternion rot = Quaternion.Euler(_camPitch, _yaw + _camYaw, 0);
            Vector3 back = rot * Vector3.back;
            float d = cameraDistance;
            foreach (var h in Physics.SphereCastAll(focus, 0.25f, back, cameraDistance, Layers.World, QueryTriggerInteraction.Ignore))
            {
                if (h.collider.transform.IsChildOf(transform) || h.collider.GetComponentInParent<Pushable>() != null && _carried.Contains(h.collider.GetComponentInParent<Pushable>())) continue;
                if (h.distance > 0f) d = Mathf.Min(d, Mathf.Max(0.8f, h.distance - 0.1f));
            }
            _view.SetPositionAndRotation(focus + back * d, rot);
        }

        // ------------------------------------------------------------------ network

        void UpdateRemote(float dt)
        {
            if (!_hasNet) return;
            float k = 1f - Mathf.Exp(-14f * dt);
            Vector3 pos = Vector3.Lerp(transform.position, _netPos, k);
            if ((pos - _netPos).sqrMagnitude > 25f) pos = _netPos;
            Apply(pos, Mathf.LerpAngle(_yaw, _netYaw, k), Mathf.Lerp(_lift, _netLift, k));
        }

        static float _sendTimer;

        /// <summary>Called every frame by Game on the human's machine: streams forklifts that moved.</summary>
        public static void SendUpdates(float dt)
        {
            _sendTimer -= dt;
            if (_sendTimer > 0f) return;
            _sendTimer = 1f / 20f;
            foreach (var h in All)
            {
                if (h is not Forklift f || f._dirty <= 0f) continue;
                using var w = Net.Writer(32);
                w.WriteValueSafe(f.Id);
                w.WriteValueSafe(f.transform.position);
                w.WriteValueSafe(f._yaw);
                w.WriteValueSafe(f._lift);
                Net.Send(Msg, w, reliable: false);
            }
        }

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out int id);
            r.ReadValueSafe(out Vector3 pos);
            r.ReadValueSafe(out float yaw);
            r.ReadValueSafe(out float lift);
            if (Authority || Find(id) is not Forklift f) return;
            f._netPos = pos;
            f._netYaw = yaw;
            f._netLift = lift;
            if (!f._hasNet)
            {
                f._hasNet = true;
                f.Apply(pos, yaw, lift);
            }
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.8f, 0.1f, 0.8f);
            Gizmos.DrawRay(transform.position, transform.forward * 2f);
        }
    }
}
