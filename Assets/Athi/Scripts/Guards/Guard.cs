using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace Athi
{
    /// <summary>
    /// A guard. Put this on an empty object where the guard should stand (Athi > Add Guard); its blue axis is
    /// the way they face. At Play it builds the same model as the player in its own colour, holding a gun.
    ///
    ///   Idle:        stands at its post and watches a cone in front of it (viewRange / viewAngle).
    ///   Spotting:    seeing the human for alertTime (0.3 s) alerts it.
    ///   Alerted:     while it can see the human it aims (aimTime, 0.3 s) and fires (500 RPM, 40 damage,
    ///                80% hit chance at 5 m or closer falling linearly to 30% at 30 m). When it loses sight it
    ///                walks to where it last saw them, looks around, then gives up and returns to its post.
    ///   Investigate: a noise (vending machine, a landing can) within hearingRange, or one it can see, makes it
    ///                walk over, look around for lingerTime (10 s), and walk back. A door hacked open draws the nearest
    ///                guard that hears it through to the other side; one hacked shut draws them up to it.
    ///   Doors:       guards open doors on their path and they shut behind them; a door locked shut is a wall.
    ///
    /// Guards are simulated on the human's machine (NavMesh built at match start) and streamed to the AI's.
    /// </summary>
    [DefaultExecutionOrder(150)] // LateUpdate after HumanBody, so the gun sits in the posed hand
    public class Guard : Biped
    {
        public const string Msg = "athi.grd";
        public static readonly List<Guard> All = new();

        public enum State : byte { Idle, Investigate, Alerted, Search, Return, Dead }

        [Header("Look")]
        public Color color = new(0.32f, 0.38f, 0.62f);

        [Header("Sight")]
        public float viewRange = 30f;
        [Tooltip("Width of the view cone in front of the guard, in degrees.")]
        public float viewAngle = 120f;
        [Tooltip("Seconds the human has to be in sight before the guard is alerted.")]
        public float alertTime = 0.3f;

        [Header("Hearing")]
        [Tooltip("Device noises (vending machine, a landing can) this close are investigated even through walls. " +
                 "The human's own sounds carry their own radius (crouch 3, walk 6, landing 6, run 10).")]
        public float hearingRange = 15f;

        [Header("Reaction")]
        [Tooltip("Seconds before the guard reacts to anything it hears or sees.")]
        public float reactionTime = 0.3f;

        [Header("Gun")]
        [Tooltip("Seconds to aim after (re)acquiring the human, before firing.")]
        public float aimTime = 0.3f;
        public float roundsPerMinute = 500f;
        public float damage = 40f;
        public float nearRange = 5f;
        [Range(0, 1)] public float nearHitChance = 0.8f;
        public float farRange = 30f;
        [Range(0, 1)] public float farHitChance = 0.3f;

        [Header("Movement")]
        public float walkSpeed = 4.5f;
        [Tooltip("How long the guard sticks around looking about after reaching a noise / where it last saw you, before going back to its post.")]
        public float lingerTime = 10f;

        [Header("Gizmos")]
        public bool showSightGizmo = true;
        public bool showHearingGizmo = true;

        public int Id { get; set; }
        public State Current => _state;
        /// <summary>Killed by a stone: lies where it fell until everything is reset (the human dies, a new match).</summary>
        public bool Dead => _state == State.Dead;
        public bool Alive => _built && _state != State.Dead;

        // falling over when killed
        float _fall;
        Quaternion _fallFrom;
        bool _agentWanted;
        Vector3 _fallFeet;

        public const string GuardModelResource = "Models/Model";

        /// <summary>
        /// Guard size relative to the old half-scale fellas (1 = 1.95 m): the guard model prefab's root scale / 0.5.
        /// </summary>
        public static float Size
        {
            get
            {
                if (_size < 0f)
                {
                    var m = Resources.Load<GameObject>(GuardModelResource);
                    _size = m != null ? Mathf.Max(0.05f, m.transform.localScale.y / 0.5f) : 1f;
                }
                return _size;
            }
        }
        static float _size = -1f;

        public static float FeetBelowHips => 0.945f * Size;

        Vector3 _postPos;
        float _postYaw;
        bool _built;
        NavMeshAgent _agent;
        Transform _gun;

        State _state;
        float _spot, _aim, _fireCd, _stateTime, _searchBaseYaw;
        bool _seeing;
        // reaction delay: how long the human has been in sight, and a heard noise waiting to be reacted to
        float _seenFor, _noiseIn = -1f;
        Vector3 _noisePos;
        Door _noiseDoor;        // the noise was a door being hacked: go to it (and through, if it opened)
        bool _noiseThrough;
        Vector3 _lastSeen, _goal, _destSet = NoDest;
        static readonly Vector3 NoDest = new(float.MaxValue, 0, 0);

        // remote smoothing
        Vector3 _netPos;
        float _netBodyYaw, _netViewYaw, _netPitch;
        bool _hasNet;

        static bool Authority => Game.I == null || Game.I.HumanAuthority;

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
            Physics.SyncTransforms(); // the level may have been built this frame

            // stand on the floor below where the guard was placed (the root is at the hips, like the player)
            Vector3 pos = transform.position;
            if (Physics.Raycast(pos + Vector3.up * 1.2f, Vector3.down, out var hit, 6f, Layers.World, QueryTriggerInteraction.Ignore))
                pos = hit.point + Vector3.up * FeetBelowHips;
            _postPos = pos;
            _postYaw = transform.eulerAngles.y;
            transform.SetPositionAndRotation(pos, Quaternion.Euler(0, _postYaw, 0));

            var model = BuildModel(transform, color);
            AddCapsule(gameObject);

            // placeholder gun: a dark block (remodel later)
            var gun = GameObject.CreatePrimitive(PrimitiveType.Cube);
            gun.name = "Gun";
            Destroy(gun.GetComponent<Collider>());
            gun.GetComponent<Renderer>().sharedMaterial = Palette.Toon(new Color(0.16f, 0.17f, 0.2f));
            _gun = gun.transform;
            _gun.SetParent(transform, false);
            _gun.localScale = new Vector3(0.07f, 0.11f, 0.55f);

            Layers.SetRecursive(gameObject, Layers.Player); // guards never block world queries (ledges, hacking, sight)

            Hands = HandPose.Rifle;
            Mode = HumanMode.Ground;
            BodyYaw = ViewYaw = _postYaw;
            Body = gameObject.AddComponent<HumanBody>();
            // the gait is tuned for the half-scale fellas: scale it with the model
            Body.groundY *= Size;
            Body.soleBelowHips = FeetBelowHips;
            Body.stanceWidth *= Size;
            Body.maxStride *= Size;
            Body.stepHeight *= Size;
            Body.Init(model);
            Body.SetFirstPerson(false);
        }

        /// <summary>
        /// The guard model (Resources/Models/Model.prefab, at its own scale) under 'owner' in one colour, hips at the
        /// owner's root; without it, the plain fellas FBX at the old half scale. Returns the "PlayerModel" to animate.
        /// </summary>
        public static Transform BuildModel(Transform owner, Color color)
        {
            Transform model;
            GameObject src;
            var guardModel = Resources.Load<GameObject>(GuardModelResource);
            if (guardModel != null)
            {
                src = new GameObject("GuardRig");
                model = new GameObject("PlayerModel").transform;
                model.SetParent(src.transform, false);
                var inst = Instantiate(guardModel, model);
                inst.name = guardModel.name;
                inst.transform.localPosition = Vector3.zero; // hips at the root
                inst.transform.localRotation = Quaternion.identity;
            }
            else
            {
                var fellas = Resources.Load<GameObject>("Models/fellas");
                src = HumanPlayer.BuildRig(fellas != null ? Instantiate(fellas) : null, null);
                model = src.transform.Find("PlayerModel");
            }
            if (model != null)
            {
                model.SetParent(owner, false);
                var mat = Palette.Toon(color);
                foreach (var r in model.GetComponentsInChildren<Renderer>(true))
                {
                    var mats = r.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++) mats[i] = mat;
                    r.sharedMaterials = mats;
                }
            }
            DestroyImmediate(src);
            return model;
        }

        /// <summary>A body-sized capsule, feet to head, for a root at the hips.</summary>
        public static CapsuleCollider AddCapsule(GameObject go)
        {
            var col = go.AddComponent<CapsuleCollider>();
            col.height = 1.95f * Size;
            col.radius = 0.32f * Size;
            col.center = new Vector3(0, -FeetBelowHips + col.height * 0.5f, 0);
            return col;
        }

        // ------------------------------------------------------------------ death

        /// <summary>Human's machine: a stone touched this guard. It drops where it stands (streamed to the AI's machine).</summary>
        public void Kill()
        {
            if (!Alive) return;
            if (_agent != null && _agent.enabled)
            {
                if (_agent.isOnNavMesh) _agent.ResetPath();
                _agent.enabled = false; // also stops it counting for doors (PathCrosses)
            }
            _state = State.Dead;
            BeginFall();
        }

        void BeginFall()
        {
            _fall = 0f;
            _fallFrom = Quaternion.Euler(0, BodyYaw, 0);
            _fallFeet = Feet;
            Velocity = Vector3.zero;
            _seeing = false;
            _noiseIn = -1f;
            if (Body != null) Body.enabled = false; // the pose it died in, falling over backwards stiff
            var col = GetComponent<CapsuleCollider>();
            if (col != null) col.enabled = false;
        }

        /// <summary>Topples backwards about the feet, onto its back on the floor.</summary>
        void UpdateFall(float dt)
        {
            if (_fall >= 1f) return;
            _fall = Mathf.Min(1f, _fall + dt / 0.55f);
            float t = _fall * _fall; // speeds up as it goes, like falling
            Vector3 right = _fallFrom * Vector3.right;
            Quaternion rot = Quaternion.AngleAxis(-88f * t, right) * _fallFrom;
            transform.SetPositionAndRotation(_fallFeet + rot * Vector3.up * FeetBelowHips + Vector3.up * (0.14f * Size * t), rot);
        }

        void Revive()
        {
            if (Body != null) Body.enabled = true;
            var col = GetComponent<CapsuleCollider>();
            if (col != null) col.enabled = true;
            if (_agent != null && _agentWanted) _agent.enabled = true;
            transform.rotation = Quaternion.Euler(0, _postYaw, 0);
        }

        /// <summary>Back to the post, calm. Called at match start, on death, and when the match ends.</summary>
        public void ResetGuard()
        {
            Build();
            if (_state == State.Dead) Revive();
            _state = State.Idle;
            _spot = _aim = _fireCd = _stateTime = _seenFor = 0f;
            _noiseIn = -1f;
            _seeing = false;
            _noiseDoor = null;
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
            _hasNet = false;
        }

        void EnsureAgent(bool on)
        {
            if (on && _agent == null)
            {
                _agent = gameObject.AddComponent<NavMeshAgent>();
                _agent.baseOffset = FeetBelowHips;
                _agent.height = 1.95f;
                _agent.radius = 0.35f;
                _agent.acceleration = 24f;
                _agent.angularSpeed = 0f;
                _agent.updateRotation = false;
                _agent.stoppingDistance = 0.3f;
                _agent.autoBraking = true;
                _agent.obstacleAvoidanceType = ObstacleAvoidanceType.LowQualityObstacleAvoidance;
            }
            if (_agent == null) return;
            _agentWanted = on;
            _agent.speed = walkSpeed;
            _agent.enabled = on;
            if (on) _agent.Warp(_postPos);
        }

        public static void ResetAll()
        {
            foreach (var g in All) g.ResetGuard();
        }

        /// <summary>The NavMesh changed (something was moved): plan the way again.</summary>
        public static void RepathAll()
        {
            foreach (var g in All)
            {
                g._destSet = NoDest;
                g.Unstick();
            }
        }

        /// <summary>Something was moved onto where the guard stood: step onto the nearest walkable spot.</summary>
        void Unstick()
        {
            if (_agent == null || !_agent.enabled || _agent.isOnNavMesh) return;
            if (NavMesh.SamplePosition(transform.position + Vector3.down * FeetBelowHips, out var hit, 3f, NavMesh.AllAreas))
                _agent.Warp(hit.position);
        }

        /// <summary>Numbers guards identically on both machines and sends them back to their posts.</summary>
        public static void PrepareAll(bool authority)
        {
            foreach (var g in All) g.Build();
            All.Sort((a, b) => WorldIds.Compare(a._postPos, b._postPos));
            for (int i = 0; i < All.Count; i++)
            {
                All[i].Id = i;
                All[i].EnsureAgent(authority);
                All[i].ResetGuard();
            }
        }

        // ------------------------------------------------------------------ brain (human's machine)

        void Update()
        {
            if (!_built) return;
            float dt = Time.deltaTime;
            var g = Game.I;
            bool playing = g != null && g.Phase == Phase.Playing;
            if (!playing) { Velocity = Vector3.zero; return; }
            if (Dead) { Velocity = Vector3.zero; UpdateFall(dt); return; }
            if (!Authority) { UpdateRemote(dt); return; }
            if (g.Paused && g.Solo) { if (_agent != null && _agent.isOnNavMesh) _agent.isStopped = true; return; }
            if (_agent != null && _agent.enabled && !_agent.isOnNavMesh) Unstick();
            Think(dt, g.Human);
        }

        bool AgentReady => _agent != null && _agent.enabled && _agent.isOnNavMesh;

        void Think(float dt, HumanPlayer human)
        {
            _stateTime += dt;
            // the guard only reacts to what it sees after reactionTime of seeing it
            bool inSight = CanSee(human, out Vector3 seenPoint);
            _seenFor = inSight ? _seenFor + dt : 0f;
            _seeing = inSight && _seenFor >= reactionTime;
            // ...and to what it heard reactionTime ago
            if (_noiseIn >= 0f)
            {
                _noiseIn -= dt;
                if (_noiseIn < 0f) ReactToNoise(_noisePos);
            }
            if (_seeing) _lastSeen = human.transform.position + Vector3.down * 0.9f; // at their feet, on the floor
            Stone stone = _seeing ? null : VisibleStone();

            float lookYaw = BodyYaw, lookPitch = 0f;
            bool move = false;

            if (_state != State.Alerted)
            {
                if (_seeing)
                {
                    // spotted: stop and stare while it sinks in
                    _spot += dt;
                    LookAt(seenPoint, out lookYaw, out lookPitch);
                    if (_spot >= alertTime)
                    {
                        Enter(State.Alerted);
                        _aim = aimTime; // the alert delay doubles as the first aim
                        _fireCd = 0f;
                    }
                }
                else _spot = Mathf.Max(0f, _spot - dt);
            }

            switch (_state)
            {
                case State.Idle:
                    if (!_seeing)
                    {
                        lookYaw = _postYaw;
                        if (FlatDist(transform.position, _postPos) > 0.6f) Enter(State.Return);
                    }
                    break;

                case State.Investigate:
                    if (_seeing) break;
                    move = true;
                    lookYaw = MoveYaw(lookYaw);
                    if (Arrived(_goal)) Enter(State.Search);
                    break;

                case State.Alerted:
                    if (_seeing)
                    {
                        LookAt(seenPoint, out lookYaw, out lookPitch);
                        _aim += dt;
                        if (_aim >= aimTime && Mathf.Abs(Mathf.DeltaAngle(BodyYaw, lookYaw)) < 25f)
                        {
                            _fireCd -= dt;
                            float interval = 60f / Mathf.Max(1f, roundsPerMinute);
                            while (_fireCd <= 0f)
                            {
                                Fire(human);
                                _fireCd += interval;
                            }
                        }
                    }
                    else
                    {
                        // lost them: go to where they were last seen
                        _aim = 0f;
                        _fireCd = 0f;
                        _goal = _lastSeen;
                        move = true;
                        lookYaw = MoveYaw(lookYaw);
                        if (Arrived(_goal)) Enter(State.Search);
                    }
                    break;

                case State.Search:
                    if (_seeing) break;
                    lookYaw = _searchBaseYaw + Mathf.Sin(_stateTime * 1.6f) * 75f;
                    if (_stateTime >= lingerTime) Enter(State.Return);
                    break;

                case State.Return:
                    if (_seeing) break;
                    _goal = _postPos;
                    move = true;
                    lookYaw = MoveYaw(lookYaw);
                    if (Arrived(_postPos)) Enter(State.Idle);
                    break;
            }

            // a sighting interrupts walking anywhere
            if (_seeing) move = false;
            // a stone in sight: eyes (and gun) stay locked on it; it doesn't stop them walking where they were going
            if (stone != null) LookAt(stone.ChestPoint, out lookYaw, out lookPitch);

            if (AgentReady)
            {
                _agent.isStopped = !move;
                if (move) Go(_goal);
                Velocity = _agent.velocity;
            }
            else Velocity = Vector3.zero;

            // turn: the head leads, the body follows
            ViewYaw = Mathf.MoveTowardsAngle(ViewYaw, lookYaw, 540f * dt);
            ViewPitch = Mathf.MoveTowards(ViewPitch, lookPitch, 240f * dt);
            Vector3 flatVel = new(Velocity.x, 0, Velocity.z);
            float bodyTarget = flatVel.sqrMagnitude > 0.3f && !_seeing ? Yaw(flatVel) : ViewYaw;
            BodyYaw = Mathf.MoveTowardsAngle(BodyYaw, bodyTarget, 400f * dt);
        }

        void Go(Vector3 goal)
        {
            if (!AgentReady || (goal - _destSet).sqrMagnitude < 0.25f) return;
            _destSet = goal;
            _agent.SetDestination(goal);
        }

        void Enter(State s)
        {
            _state = s;
            _stateTime = 0f;
            if (s == State.Return) _goal = _postPos;
            if (s == State.Investigate || s == State.Return) Go(_goal);
            if (s == State.Search) _searchBaseYaw = ViewYaw;
            if (s != State.Alerted) _aim = 0f;
            if (s == State.Idle || s == State.Return) _spot = 0f;
        }

        float MoveYaw(float fallback)
        {
            Vector3 v = AgentReady ? _agent.desiredVelocity : Vector3.zero;
            v.y = 0;
            return v.sqrMagnitude > 0.2f ? Yaw(v) : fallback;
        }

        bool Arrived(Vector3 goal)
        {
            if (!AgentReady) return true;
            if (FlatDist(transform.position, goal) < 1.0f) return true;
            if ((goal - _destSet).sqrMagnitude > 0.25f || _agent.pathPending) return false; // not on its way there yet
            // as close as it can get (the spot is inside something, or only partly reachable)
            return _agent.hasPath ? _agent.remainingDistance <= _agent.stoppingDistance + 0.2f : _stateTime > 0.5f;
        }

        void LookAt(Vector3 point, out float yaw, out float pitch)
        {
            Vector3 d = point - EyePosition;
            yaw = Yaw(d);
            pitch = -Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
        }

        /// <summary>A noise somewhere: come and look if it's within hearing range, or in plain sight.</summary>
        /// <param name="radius">How far the sound carries (the human's steps); negative: a device noise, heard within
        /// hearingRange or seen within viewRange.</param>
        public void Hear(Vector3 pos, float radius = -1f)
        {
            if (!Alive || !Authority) return;
            if (_state == State.Alerted && _seeing) return; // busy shooting
            if (radius >= 0f)
            {
                // the human's own sounds: heard within their radius (seeing them is CanSee's job), not through walls / objects
                if (Vector3.Distance(transform.position, pos) > radius || !Audible(pos)) return;
            }
            else if (!NoticesDevice(pos)) return;

            // react after reactionTime (a newer noise moves the spot but doesn't restart the delay)
            _noisePos = pos;
            _noiseDoor = null;
            if (_noiseIn < 0f) _noiseIn = reactionTime;
        }

        /// <summary>A device noise here would reach this guard: within hearingRange (through walls), or in plain sight.</summary>
        bool NoticesDevice(Vector3 pos)
        {
            float d = Vector3.Distance(EyePosition, pos);
            if (d <= hearingRange) return true;
            return d <= viewRange && InCone(pos) && !Physics.Linecast(EyePosition, pos + Vector3.up * 0.2f, Layers.World, QueryTriggerInteraction.Ignore);
        }

        /// <summary>Would come to look at a device noise here (hears it and isn't busy shooting).</summary>
        public bool CanAnswer(Vector3 pos) => Alive && Authority && !(_state == State.Alerted && _seeing) && NoticesDevice(pos);

        /// <summary>A door was hacked: walk to it, and through to the other side if it opened.</summary>
        public void HearDoor(Door door, bool through)
        {
            if (!CanAnswer(door.NoisePoint)) return;
            _noisePos = door.NoisePoint;
            _noiseDoor = door;
            _noiseThrough = through;
            if (_noiseIn < 0f) _noiseIn = reactionTime;
        }

        /// <summary>Nothing solid between the guard's head and the sound (the last bit, where the source itself is, is ignored).</summary>
        bool Audible(Vector3 pos)
        {
            Vector3 from = EyePosition, to = pos + Vector3.up * 0.2f;
            Vector3 d = to - from;
            float len = d.magnitude;
            if (len < 0.4f) return true;
            return !Physics.Raycast(from, d / len, len - 0.35f, Layers.World, QueryTriggerInteraction.Ignore);
        }

        void ReactToNoise(Vector3 pos)
        {
            if (_state == State.Alerted && _seeing) return;
            // the closest walkable spot next to the noise (a hacked door: this side of it, or the far side if it opened)
            if (_noiseDoor != null) pos = _noiseDoor.SideSpot(transform.position, _noiseThrough);
            _noiseDoor = null;
            Vector3 goal = pos;
            if (NavMesh.SamplePosition(pos, out var hit, 3f, NavMesh.AllAreas)) goal = hit.position;
            _goal = goal;
            if (_state == State.Alerted) _lastSeen = goal;
            else Enter(State.Investigate);
        }

        // ------------------------------------------------------------------ doors

        readonly Vector3[] _corners = new Vector3[32];
        int _cornerCount, _cornerFrame = -1;

        /// <summary>Where the guard's feet are.</summary>
        public Vector3 Feet => transform.position + Vector3.down * FeetBelowHips;

        /// <summary>
        /// The guard is walking and its path goes through the plane at 'center' (normal 'n', horizontal) within
        /// 'halfWidth' of the centre along 'right', in the next 'within' metres. Doors use it to open for guards.
        /// </summary>
        public bool PathCrosses(Vector3 center, Vector3 n, Vector3 right, float halfWidth, float within)
        {
            if (!AgentReady || _agent.isStopped || !_agent.hasPath || _agent.pathPending) return false;
            if (_cornerFrame != Time.frameCount)
            {
                _cornerFrame = Time.frameCount;
                _cornerCount = _agent.path.GetCornersNonAlloc(_corners);
            }
            Vector3 a = transform.position;
            float travelled = 0f;
            for (int i = 0; i < _cornerCount; i++)
            {
                Vector3 b = _corners[i];
                float da = Vector3.Dot(a - center, n), db = Vector3.Dot(b - center, n);
                if ((da > 0f) != (db > 0f))
                {
                    Vector3 p = Vector3.Lerp(a, b, da / (da - db));
                    Vector3 fa = a, fp = p;
                    fa.y = fp.y = 0f;
                    if (Mathf.Abs(Vector3.Dot(p - center, right)) <= halfWidth && travelled + Vector3.Distance(fa, fp) <= within) return true;
                }
                Vector3 fb = b, fa2 = a;
                fb.y = fa2.y = 0f;
                travelled += Vector3.Distance(fa2, fb);
                if (travelled > within) break;
                a = b;
            }
            return false;
        }

        // ------------------------------------------------------------------ sight & shooting

        bool InCone(Vector3 point)
        {
            Vector3 d = point - EyePosition;
            Vector3 fwd = Quaternion.Euler(0, ViewYaw, 0) * Vector3.forward;
            return Vector3.Angle(fwd, d) <= viewAngle * 0.5f;
        }

        bool CanSee(HumanPlayer h, out Vector3 point)
        {
            point = default;
            if (h == null || h.Health <= 0f) return false;
            Vector3 eye = EyePosition;
            // head first, then chest, then hips: any of them visible counts
            for (int i = 0; i < 3; i++)
            {
                Vector3 p = i == 0 ? h.HeadCenter : i == 1 ? h.ChestCenter : h.HipCenter;
                Vector3 d = p - eye;
                if (d.sqrMagnitude > viewRange * viewRange) continue;
                if (!InCone(p)) continue;
                if (Physics.Linecast(eye, p, Layers.World, QueryTriggerInteraction.Ignore)) continue;
                point = h.ChestCenter;
                return true;
            }
            return false;
        }

        /// <summary>The closest stone in the guard's view cone and line of sight.</summary>
        public Stone VisibleStone()
        {
            Stone best = null;
            float bestD = float.MaxValue;
            if (!Alive) return null;
            foreach (var s in Stone.All)
            {
                float d = (s.transform.position - transform.position).sqrMagnitude;
                if (d >= bestD || !s.SeenByGuard(this)) continue; // the same test that holds the stone still
                best = s;
                bestD = d;
            }
            return best;
        }

        /// <summary>A living guard sees this point (in its view cone and range, nothing in the way).</summary>
        public bool Sees(Vector3 p)
        {
            if (!Alive) return false;
            Vector3 eye = EyePosition;
            return (p - eye).sqrMagnitude <= viewRange * viewRange && InCone(p) &&
                   !Physics.Linecast(eye, p, Layers.World, QueryTriggerInteraction.Ignore);
        }

        Vector3 Muzzle => _gun != null ? _gun.position + _gun.forward * (_gun.localScale.z * 0.5f + 0.02f) : EyePosition;

        void Fire(HumanPlayer human)
        {
            Vector3 muzzle = Muzzle;
            Vector3 target = human.ChestCenter;
            float dist = Vector3.Distance(EyePosition, target);
            float chance = Mathf.Lerp(nearHitChance, farHitChance, Mathf.InverseLerp(nearRange, farRange, dist));
            Vector3 end;
            if (Random.value < chance)
            {
                end = target + Random.insideUnitSphere * 0.12f;
                human.TakeDamage(damage);
            }
            else
            {
                // a near miss: whizzes past and hits whatever is behind
                Vector3 dir = (target - muzzle).normalized;
                Vector3 side = Vector3.Cross(dir, Random.onUnitSphere);
                if (side.sqrMagnitude < 1e-4f) side = Vector3.Cross(dir, Vector3.up);
                Vector3 aim = target + side.normalized * Random.Range(0.45f, 1.2f);
                Vector3 d2 = (aim - muzzle).normalized;
                end = Physics.Raycast(muzzle, d2, out var hit, 80f, Layers.World, QueryTriggerInteraction.Ignore) ? hit.point : muzzle + d2 * 80f;
            }
            Tracer.Spawn(muzzle, end, broadcast: true);
        }

        // ------------------------------------------------------------------ gun follows the hands

        void LateUpdate()
        {
            if (_gun == null || Body == null || Dead) return;
            Vector3 aim = ViewRotation * Vector3.forward;
            if (ViewPitch > 70f || ViewPitch < -70f) aim = Quaternion.Euler(Mathf.Clamp(ViewPitch, -70f, 70f), ViewYaw, 0) * Vector3.forward;
            _gun.rotation = Quaternion.LookRotation(aim, Vector3.up);
            // grip in the right palm, barrel forward past the left hand
            _gun.position = Body.RightPalm + aim * (_gun.localScale.z * 0.5f - 0.1f) + Vector3.up * 0.02f;
        }

        // ------------------------------------------------------------------ network

        void UpdateRemote(float dt)
        {
            if (!_hasNet) return;
            _netPos += Velocity * dt;
            float k = 1f - Mathf.Exp(-14f * dt);
            Vector3 pos = Vector3.Lerp(transform.position, _netPos, k);
            if ((pos - _netPos).sqrMagnitude > 9f) pos = _netPos;
            transform.position = pos;
            BodyYaw = Mathf.LerpAngle(BodyYaw, _netBodyYaw, k);
            ViewYaw = Mathf.LerpAngle(ViewYaw, _netViewYaw, k);
            ViewPitch = Mathf.Lerp(ViewPitch, _netPitch, k);
        }

        static float _sendTimer;

        /// <summary>Called every frame by Game on the human's machine.</summary>
        public static void SendUpdates(float dt)
        {
            if (All.Count == 0) return;
            _sendTimer -= dt;
            if (_sendTimer > 0f) return;
            _sendTimer = 1f / 20f;
            using var w = Net.Writer(8 + All.Count * 48);
            w.WriteValueSafe((byte)All.Count);
            foreach (var g in All)
            {
                w.WriteValueSafe((byte)g.Id);
                w.WriteValueSafe(g.transform.position);
                w.WriteValueSafe(g.Velocity);
                w.WriteValueSafe(g.BodyYaw);
                w.WriteValueSafe(g.ViewYaw);
                w.WriteValueSafe(g.ViewPitch);
                w.WriteValueSafe((byte)g._state);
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
                r.ReadValueSafe(out byte state);
                Guard g = null;
                foreach (var x in All) if (x.Id == id) { g = x; break; }
                if (g == null || Authority) continue;
                g._netPos = pos;
                g.Velocity = vel;
                g._netBodyYaw = bodyYaw;
                g._netViewYaw = viewYaw;
                g._netPitch = pitch;
                var st = (State)state;
                if (st == State.Dead && !g.Dead) { g._state = st; g.BeginFall(); }
                else if (st != State.Dead && g.Dead) { g.Revive(); g._hasNet = false; }
                g._state = st;
                if (!g._hasNet)
                {
                    g._hasNet = true;
                    g.transform.position = pos;
                    g.BodyYaw = bodyYaw; g.ViewYaw = viewYaw; g.ViewPitch = pitch;
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        static float Yaw(Vector3 d) => Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;

        static float FlatDist(Vector3 a, Vector3 b)
        {
            a.y = b.y = 0;
            return Vector3.Distance(a, b);
        }

        // ------------------------------------------------------------------ gizmos

        /// <summary>Editor toggles (Athi > Guards menu): show every guard's sight / hearing range.</summary>
        public static bool GizmoSightAll = true, GizmoHearingAll = true;

        void OnDrawGizmos()
        {
            Vector3 hips = transform.position;
            Vector3 eye = Application.isPlaying && Body != null ? EyePosition : hips + Vector3.up * 0.86f;
            float yaw = Application.isPlaying && _built ? ViewYaw : transform.eulerAngles.y;

            // body
            Gizmos.color = new Color(color.r, color.g, color.b, 0.9f);
            if (!Application.isPlaying)
            {
                Gizmos.DrawWireCube(hips + Vector3.up * 0.03f, new Vector3(0.6f, 1.95f, 0.6f));
                Gizmos.DrawRay(eye, Quaternion.Euler(0, yaw, 0) * Vector3.forward * 0.8f);
            }

            if (showSightGizmo && GizmoSightAll)
            {
                Color c = _state == State.Alerted ? new Color(1f, 0.2f, 0.2f, 0.9f)
                    : _spot > 0f ? new Color(1f, 0.75f, 0.1f, 0.9f)
                    : new Color(1f, 0.95f, 0.3f, 0.6f);
                DrawCone(eye, yaw, viewAngle, viewRange, c);
            }
            if (showHearingGizmo && GizmoHearingAll)
            {
                Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.5f);
                DrawCircle(eye, hearingRange);
                DrawCircle(new Vector3(eye.x, hips.y - FeetBelowHips + 0.05f, eye.z), hearingRange);
            }
        }

        static void DrawCone(Vector3 eye, float yaw, float angle, float range, Color c)
        {
            Gizmos.color = c;
            float half = angle * 0.5f;
            const int seg = 24;
            // horizontal fan
            Vector3 prev = eye + Quaternion.Euler(0, yaw - half, 0) * Vector3.forward * range;
            Gizmos.DrawLine(eye, prev);
            for (int i = 1; i <= seg; i++)
            {
                Vector3 p = eye + Quaternion.Euler(0, yaw - half + angle * i / seg, 0) * Vector3.forward * range;
                Gizmos.DrawLine(prev, p);
                prev = p;
            }
            Gizmos.DrawLine(eye, prev);
            // vertical fan (the cone is round)
            prev = eye + Quaternion.Euler(-half, yaw, 0) * Vector3.forward * range;
            Gizmos.DrawLine(eye, prev);
            for (int i = 1; i <= seg; i++)
            {
                Vector3 p = eye + Quaternion.Euler(-half + angle * i / seg, yaw, 0) * Vector3.forward * range;
                Gizmos.DrawLine(prev, p);
                prev = p;
            }
            Gizmos.DrawLine(eye, prev);
            // rim
            Quaternion fwd = Quaternion.Euler(0, yaw, 0);
            float r = Mathf.Sin(half * Mathf.Deg2Rad) * range, along = Mathf.Cos(half * Mathf.Deg2Rad) * range;
            Vector3 center = eye + fwd * Vector3.forward * along;
            prev = center + fwd * new Vector3(r, 0, 0);
            for (int i = 1; i <= 32; i++)
            {
                float a = i / 32f * Mathf.PI * 2f;
                Vector3 p = center + fwd * new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, 0);
                Gizmos.DrawLine(prev, p);
                prev = p;
            }
        }

        static void DrawCircle(Vector3 c, float r)
        {
            Vector3 prev = c + new Vector3(r, 0, 0);
            for (int i = 1; i <= 48; i++)
            {
                float a = i / 48f * Mathf.PI * 2f;
                Vector3 p = c + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
                Gizmos.DrawLine(prev, p);
                prev = p;
            }
        }
    }
}
