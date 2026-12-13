using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace Athi
{
    /// <summary>
    /// The stone. Put this on an empty object where it should stand (Athi > Add Stone); its blue axis is the way it
    /// faces. At Play it builds the guard's model (for now) in stone grey, hands empty.
    ///
    ///   Dormant: stands still until someone has seen it.
    ///   Watched: while any part of it is on the human's screen or the AI's (the AI's own view, a hacked camera...),
    ///            or in a living guard's view cone (guards stare at it), it can't move at all: it stops dead
    ///            mid-stride, animation and all.
    ///   Moving:  once it has been seen, every moment nobody sees it, it rushes the closest living prey (the human
    ///            or a guard) along the NavMesh. The first time it moves it only gets to within firstApproach (5 m).
    ///            From the second time on it goes all the way, and its touch kills: the human (everything resets) or a
    ///            guard (drops dead where it stands until the reset).
    /// Nothing can hurt a stone.
    ///
    /// Simulated on the human's machine; the AI's machine tells it which stones the AI's screen shows, and holds a
    /// stone still on its own screen while it's in view.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public class Stone : Biped
    {
        public const string Msg = "athi.stn";     // human's machine -> AI's: where the stones are
        public const string SeenMsg = "athi.sts"; // AI's machine -> human's: which stones the AI's screen shows
        public static readonly List<Stone> All = new();

        [Header("Look")]
        public Color color = new(0.56f, 0.55f, 0.52f);

        [Header("Movement")]
        public float speed = 13f;
        public float acceleration = 120f;
        [Tooltip("The first time it moves it stops this far (flat) from the human.")]
        public float firstApproach = 5f;
        [Tooltip("Touching the human: this close, flat, between the middles of the two.")]
        public float touchDistance = 0.85f;

        [Header("Animation (relative to a guard)")]
        public float swingScale = 1.8f;
        public float strideScale = 1.35f;
        public float stepScale = 1.9f;
        [Tooltip("Extra forward lean (degrees) when running.")]
        public float runLean = 14f;

        public int Id { get; set; }
        public bool Ready => _built;
        public bool Frozen => _frozen;
        public Vector3 ChestPoint => transform.position + Vector3.up * (0.35f * Guard.Size);

        static float FeetBelowHips => Guard.FeetBelowHips;
        static float Height => 1.95f * Guard.Size;

        Vector3 _postPos;
        float _postYaw;
        bool _built, _armed, _frozen, _moving;
        int _moves;
        NavMeshAgent _agent;
        Vector3 _destSet = NoDest;
        float _repath;
        static readonly Vector3 NoDest = new(float.MaxValue, 0, 0);

        // the AI's screen (bit per stone id), on the human's machine; whether this machine's screen shows it, on the AI's
        static ulong _remoteSeen;
        bool _seenHere;

        // remote smoothing
        Vector3 _netPos;
        float _netBodyYaw, _netViewYaw, _netPitch;
        bool _netFrozen, _hasNet;

        static bool Authority => Game.I == null || Game.I.HumanAuthority;
        bool AgentReady => _agent != null && _agent.enabled && _agent.isOnNavMesh;

        // ------------------------------------------------------------------ setup

        void Awake()
        {
            if (!Application.isPlaying) return;
            Build();
        }

        void OnEnable() { if (!All.Contains(this)) All.Add(this); }
        void OnDisable() => All.Remove(this);

        void Build()
        {
            if (_built) return;
            _built = true;
            Physics.SyncTransforms();

            Vector3 pos = transform.position;
            if (Physics.Raycast(pos + Vector3.up * 1.2f, Vector3.down, out var hit, 6f, Layers.World, QueryTriggerInteraction.Ignore))
                pos = hit.point + Vector3.up * FeetBelowHips;
            _postPos = pos;
            _postYaw = transform.eulerAngles.y;
            transform.SetPositionAndRotation(pos, Quaternion.Euler(0, _postYaw, 0));

            var model = Guard.BuildModel(transform, color);
            Guard.AddCapsule(gameObject);
            Layers.SetRecursive(gameObject, Layers.Player); // never blocks world queries (sight, ledges, the NavMesh)

            Hands = HandPose.Free;
            Mode = HumanMode.Ground;
            BodyYaw = ViewYaw = _postYaw;
            Body = gameObject.AddComponent<HumanBody>();
            // a guard's gait, overdone: bigger strides, higher knees, wild arms, leaning into the run
            float size = Guard.Size;
            Body.groundY *= size;
            Body.soleBelowHips = FeetBelowHips;
            Body.stanceWidth *= size;
            Body.maxStride *= size * strideScale;
            Body.stepHeight *= size * stepScale;
            Body.walkSwing *= swingScale;
            Body.runSwing *= swingScale;
            Body.runLean = runLean;
            Body.gaitBlend *= 2f;
            Body.Init(model);
            Body.SetFirstPerson(false);
        }

        void EnsureAgent(bool on)
        {
            if (on && _agent == null)
            {
                _agent = gameObject.AddComponent<NavMeshAgent>();
                _agent.baseOffset = FeetBelowHips;
                _agent.height = 1.95f;
                _agent.radius = 0.35f;
                _agent.angularSpeed = 0f;
                _agent.updateRotation = false;
                _agent.stoppingDistance = 0f;
                _agent.autoBraking = false;
                _agent.obstacleAvoidanceType = ObstacleAvoidanceType.NoObstacleAvoidance;
            }
            if (_agent == null) return;
            _agent.speed = speed;
            _agent.acceleration = acceleration;
            _agent.enabled = on;
            if (on) _agent.Warp(_postPos);
        }

        /// <summary>Back where it was placed, unseen. At match start, when the human dies, and when the match ends.</summary>
        public void ResetStone()
        {
            Build();
            _armed = _moving = _seenHere = false;
            _moves = 0;
            SetFrozen(false);
            if (_agent != null && _agent.enabled)
            {
                if (_agent.isOnNavMesh) _agent.ResetPath();
                _agent.Warp(_postPos);
            }
            _destSet = NoDest;
            transform.position = _postPos;
            BodyYaw = ViewYaw = _postYaw;
            ViewPitch = 0f;
            Velocity = Vector3.zero;
            _netPos = _postPos;
            _netBodyYaw = _netViewYaw = _postYaw;
            _netPitch = 0f;
            _netFrozen = _hasNet = false;
        }

        public static void ResetAll()
        {
            foreach (var s in All) s.ResetStone();
        }

        /// <summary>Numbers stones identically on both machines and puts them back.</summary>
        public static void PrepareAll(bool authority)
        {
            foreach (var s in All) s.Build();
            All.Sort((a, b) => WorldIds.Compare(a._postPos, b._postPos));
            for (int i = 0; i < All.Count; i++)
            {
                All[i].Id = i;
                All[i].EnsureAgent(authority);
                All[i].ResetStone();
            }
            _remoteSeen = 0;
        }

        /// <summary>The NavMesh changed (something was moved): plan the way again.</summary>
        public static void RepathAll()
        {
            foreach (var s in All)
            {
                s._destSet = NoDest;
                s.Unstick();
            }
        }

        void Unstick()
        {
            if (_agent == null || !_agent.enabled || _agent.isOnNavMesh) return;
            if (NavMesh.SamplePosition(transform.position + Vector3.down * FeetBelowHips, out var hit, 3f, NavMesh.AllAreas))
                _agent.Warp(hit.position);
        }

        // ------------------------------------------------------------------ brain (human's machine)

        void Update()
        {
            if (!_built) return;
            float dt = Time.deltaTime;
            var g = Game.I;
            if (g == null || g.Phase != Phase.Playing) { Velocity = Vector3.zero; return; }
            if (!Authority) { UpdateRemote(dt); return; }
            if (g.Paused && g.Solo) { Halt(); return; }
            if (_agent != null && _agent.enabled && !_agent.isOnNavMesh) Unstick();
            Think(dt, g);
        }

        void Think(float dt, Game g)
        {
            if (Watched(g))
            {
                _armed = true;
                _moving = false;
                if (!_frozen) SetFrozen(true);
                return;
            }
            if (_frozen) SetFrozen(false);

            if (!_armed || !PickTarget(g, out var human, out var guard)) { Halt(); return; }
            if (!_moving)
            {
                // looked away: off it goes
                _moving = true;
                _moves++;
                _destSet = NoDest;
            }

            // the human and guards alike: hips (the root) and head
            Vector3 hp = human != null ? human.transform.position : guard.transform.position;
            Vector3 head = human != null ? human.HeadCenter : guard.EyePosition;
            float flat = FlatDist(transform.position, hp);
            bool first = _moves <= 1;
            bool go = !first || flat > firstApproach;

            if (AgentReady)
            {
                _agent.isStopped = !go;
                if (go)
                {
                    _repath -= dt;
                    Vector3 feet = hp + Vector3.down * 0.9f;
                    if (_repath <= 0f || (feet - _destSet).sqrMagnitude > 0.25f)
                    {
                        _repath = 0.15f;
                        Vector3 dest = NavMesh.SamplePosition(feet, out var hit, 2.5f, NavMesh.AllAreas) ? hit.position : feet;
                        if ((dest - _destSet).sqrMagnitude > 0.01f)
                        {
                            _destSet = dest;
                            _agent.SetDestination(dest);
                        }
                    }
                }
                else _agent.velocity = Vector3.zero;
                Velocity = _agent.velocity;
            }
            else Velocity = Vector3.zero;

            // eyes on its prey; the body faces where it runs
            Vector3 d = head - EyePosition;
            float lookYaw = Yaw(d);
            float lookPitch = -Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
            ViewYaw = Mathf.MoveTowardsAngle(ViewYaw, lookYaw, 900f * dt);
            ViewPitch = Mathf.MoveTowards(ViewPitch, lookPitch, 400f * dt);
            Vector3 flatVel = new(Velocity.x, 0, Velocity.z);
            float bodyTarget = flatVel.sqrMagnitude > 0.3f ? Yaw(flatVel) : ViewYaw;
            BodyYaw = Mathf.MoveTowardsAngle(BodyYaw, bodyTarget, 900f * dt);

            if (!first && flat <= touchDistance && Mathf.Abs(hp.y - transform.position.y) < Height * 0.8f)
            {
                if (human != null) human.TakeDamage(HumanPlayer.MaxHealth * 100f); // dead: everyone (this stone too) is reset
                else guard.Kill();
                _destSet = NoDest; // on to the next
            }
        }

        /// <summary>The closest living prey, straight-line: the human or a guard.</summary>
        bool PickTarget(Game g, out HumanPlayer human, out Guard guard)
        {
            human = null;
            guard = null;
            float best = float.MaxValue;
            Vector3 me = transform.position;
            var h = g.Human;
            if (h != null && h.Health > 0f)
            {
                human = h;
                best = (h.transform.position - me).sqrMagnitude;
            }
            foreach (var gd in Guard.All)
            {
                if (!gd.Alive) continue;
                float d = (gd.transform.position - me).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                guard = gd;
                human = null;
            }
            return human != null || guard != null;
        }

        void Halt()
        {
            _moving = false;
            if (AgentReady)
            {
                _agent.isStopped = true;
                _agent.velocity = Vector3.zero;
            }
            Velocity = Vector3.zero;
        }

        /// <summary>Stopped dead, animation and all (the pose stays exactly as it was).</summary>
        void SetFrozen(bool on)
        {
            _frozen = on;
            if (Body != null) Body.enabled = !on;
            if (!on) return;
            if (AgentReady)
            {
                _agent.isStopped = true;
                _agent.velocity = Vector3.zero;
                _agent.ResetPath();
            }
            _destSet = NoDest;
            Velocity = Vector3.zero;
        }

        /// <summary>Anyone who freezes it can see some part of it right now.</summary>
        bool Watched(Game g)
        {
            var cam = g.Cam;
            float aspect = cam != null ? cam.aspect : 16f / 9f;
            // the human's eyes (their screen, whoever is playing them right now)
            var h = g.Human;
            if (h != null && h.Health > 0f && SeenFrom(h.EyePosition, h.ViewRotation, CameraDirector.HumanVerticalFov(cam, aspect), aspect))
                return true;
            // single player, playing the AI: this screen is the AI's
            if (g.Solo && g.LocalRole == Role.AI && g.AI.Active && cam != null && SeenBy(cam)) return true;
            // two players: the AI's machine says what its screen shows
            if (!g.Solo && Id < 64 && (_remoteSeen & (1UL << Id)) != 0) return true;
            // any living guard looking at it
            foreach (var guard in Guard.All)
                if (SeenByGuard(guard)) return true;
            return false;
        }

        // which guards see it, worked out once a frame (guards ask too, to know what to stare at)
        int _guardFrame = -1;
        readonly HashSet<Guard> _guardsSeeing = new();

        /// <summary>Some part of the stone is in this guard's view cone and range, with nothing in the way.</summary>
        public bool SeenByGuard(Guard guard)
        {
            if (!_built || guard == null || !guard.Alive) return false;
            if (_guardFrame != Time.frameCount)
            {
                _guardFrame = Time.frameCount;
                _guardsSeeing.Clear();
                foreach (var gd in Guard.All)
                {
                    if (!gd.Alive) continue;
                    int n = Silhouette(gd.EyePosition);
                    for (int i = 0; i < n; i++)
                        if (gd.Sees(_pts[i])) { _guardsSeeing.Add(gd); break; }
                }
            }
            return _guardsSeeing.Contains(guard);
        }

        // ------------------------------------------------------------------ being seen

        static readonly Plane[] _planes = new Plane[6];

        bool SeenBy(Camera cam)
        {
            GeometryUtility.CalculateFrustumPlanes(cam, _planes);
            return SeenFrom(cam.transform.position, _planes);
        }

        bool SeenFrom(Vector3 eye, Quaternion rot, float vFov, float aspect)
        {
            var proj = Matrix4x4.Perspective(vFov, aspect, 0.03f, 600f);
            var view = Matrix4x4.TRS(eye, rot, new Vector3(1, 1, -1)).inverse; // like Camera.worldToCameraMatrix
            GeometryUtility.CalculateFrustumPlanes(proj * view, _planes);
            return SeenFrom(eye, _planes);
        }

        static readonly float[] Heights = { 0.04f, 0.3f, 0.55f, 0.78f, 0.96f };
        static readonly float[] Sides = { 0f, -1f, 1f };

        /// <summary>
        /// Any bit of it is on screen and not hidden behind the world: points over its silhouette (feet to head,
        /// middle and both sides as seen from the eye), each in the view and with a clear line to the eye.
        /// </summary>
        bool SeenFrom(Vector3 eye, Plane[] planes)
        {
            float h = Height, w = Width;
            Vector3 feet = transform.position + Vector3.down * FeetBelowHips;
            var box = new Bounds(feet + Vector3.up * (h * 0.5f), new Vector3(w * 2.6f, h * 1.05f, w * 2.6f));
            if (!GeometryUtility.TestPlanesAABB(planes, box)) return false;

            int n = Silhouette(eye);
            for (int i = 0; i < n; i++)
            {
                if (!Inside(planes, _pts[i])) continue;
                if (!Physics.Linecast(eye, _pts[i], Layers.World, QueryTriggerInteraction.Ignore)) return true;
            }
            return false;
        }

        static float Width => 0.32f * Guard.Size * 1.5f;
        static readonly Vector3[] _pts = new Vector3[15];

        /// <summary>Points over the stone's outline as seen from 'eye' (feet to head; middle and both sides), into _pts.</summary>
        int Silhouette(Vector3 eye)
        {
            float h = Height, w = Width;
            Vector3 feet = transform.position + Vector3.down * FeetBelowHips;
            Vector3 toEye = eye - transform.position;
            toEye.y = 0f;
            Vector3 side = toEye.sqrMagnitude > 1e-4f ? Vector3.Cross(Vector3.up, toEye.normalized) : transform.right;
            int n = 0;
            foreach (float hy in Heights)
                foreach (float sx in Sides)
                    _pts[n++] = feet + Vector3.up * (h * hy) + side * (w * sx);
            return n;
        }

        static bool Inside(Plane[] planes, Vector3 p)
        {
            for (int i = 0; i < 6; i++)
                if (planes[i].GetDistanceToPoint(p) < 0f) return false;
            return true;
        }

        // ------------------------------------------------------------------ network

        void UpdateRemote(float dt)
        {
            // still while anyone sees it: the human (as the human's machine says), or this screen right now
            bool hold = _netFrozen || _seenHere;
            if (Body != null) Body.enabled = !hold;
            if (!_hasNet || hold) { Velocity = hold ? Vector3.zero : Velocity; return; }
            _netPos += Velocity * dt;
            float k = 1f - Mathf.Exp(-14f * dt);
            Vector3 pos = Vector3.Lerp(transform.position, _netPos, k);
            if ((pos - _netPos).sqrMagnitude > 9f) pos = _netPos;
            transform.position = pos;
            BodyYaw = Mathf.LerpAngle(BodyYaw, _netBodyYaw, k);
            ViewYaw = Mathf.LerpAngle(ViewYaw, _netViewYaw, k);
            ViewPitch = Mathf.Lerp(ViewPitch, _netPitch, k);
        }

        static float _sendTimer, _seenTimer;

        /// <summary>Human's machine, every frame (two players): where the stones are.</summary>
        public static void SendUpdates(float dt)
        {
            if (All.Count == 0) return;
            _sendTimer -= dt;
            if (_sendTimer > 0f) return;
            _sendTimer = 1f / 20f;
            using var w = Net.Writer(8 + All.Count * 48);
            w.WriteValueSafe((byte)All.Count);
            foreach (var s in All)
            {
                w.WriteValueSafe((byte)s.Id);
                w.WriteValueSafe(s.transform.position);
                w.WriteValueSafe(s.Velocity);
                w.WriteValueSafe(s.BodyYaw);
                w.WriteValueSafe(s.ViewYaw);
                w.WriteValueSafe(s.ViewPitch);
                w.WriteValueSafe(s._frozen);
            }
            Net.Send(Msg, w, reliable: false);
        }

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out byte count);
            for (int i = 0; i < count; i++)
            {
                r.ReadValueSafe(out byte id);
                r.ReadValueSafe(out Vector3 pos);
                r.ReadValueSafe(out Vector3 vel);
                r.ReadValueSafe(out float bodyYaw);
                r.ReadValueSafe(out float viewYaw);
                r.ReadValueSafe(out float pitch);
                r.ReadValueSafe(out bool frozen);
                Stone s = null;
                foreach (var x in All) if (x.Id == id) { s = x; break; }
                if (s == null || Authority) continue;
                s._netPos = pos;
                s.Velocity = vel;
                s._netBodyYaw = bodyYaw;
                s._netViewYaw = viewYaw;
                s._netPitch = pitch;
                s._netFrozen = frozen;
                if (!s._hasNet)
                {
                    s._hasNet = true;
                    s.transform.position = pos;
                    s.BodyYaw = bodyYaw; s.ViewYaw = viewYaw; s.ViewPitch = pitch;
                }
            }
        }

        /// <summary>AI's machine, every frame (two players): which stones this screen shows, sent to the human's machine.</summary>
        public static void SendSeen(float dt)
        {
            var g = Game.I;
            var cam = g != null ? g.Cam : null;
            ulong mask = 0;
            foreach (var s in All)
            {
                s._seenHere = cam != null && s._built && s.SeenBy(cam);
                if (s._seenHere && s.Id < 64) mask |= 1UL << s.Id;
            }
            _seenTimer -= dt;
            if (_seenTimer > 0f || All.Count == 0) return;
            _seenTimer = 1f / 30f;
            using var w = Net.Writer(16);
            w.WriteValueSafe(mask);
            Net.Send(SeenMsg, w, reliable: false);
        }

        public static void ReceiveSeen(FastBufferReader r)
        {
            r.ReadValueSafe(out ulong mask);
            if (Authority) _remoteSeen = mask;
        }

        // ------------------------------------------------------------------ helpers

        static float Yaw(Vector3 d) => Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;

        static float FlatDist(Vector3 a, Vector3 b)
        {
            a.y = b.y = 0;
            return Vector3.Distance(a, b);
        }

        void OnDrawGizmos()
        {
            Vector3 hips = transform.position;
            Gizmos.color = new Color(color.r, color.g, color.b, 0.9f);
            if (!Application.isPlaying)
            {
                Gizmos.DrawWireCube(hips + Vector3.up * 0.03f, new Vector3(0.6f, 1.95f, 0.6f));
                Gizmos.DrawRay(hips + Vector3.up * 0.86f, transform.forward * 0.8f);
            }
            else
            {
                Gizmos.color = _frozen ? new Color(0.3f, 0.8f, 1f, 0.9f) : _moving ? new Color(1f, 0.2f, 0.2f, 0.9f) : Gizmos.color;
                Gizmos.DrawWireSphere(hips + Vector3.up * 1.3f, 0.15f);
            }
        }
    }
}
