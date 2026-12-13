using UnityEngine;
using UnityEngine.InputSystem;

namespace Athi
{
    /// <summary>
    /// First-person movement for the human (runs only on the human's machine).
    ///   Walk: WASD, Shift sprint, Space jump, C / Ctrl toggles crouch (jumping stands you up).
    ///   Ledges: grabbed automatically: jump or fall at an edge, or walk into one in reach from the ground
    ///           (a pushable block's top from the ground takes Space, so walking up to push it doesn't grab it).
    ///           While hanging: A/D shimmy along the edge (hand over hand), W pull up, S drop, Space launch the
    ///           way you're looking. The camera can turn a full 360.
    ///   Push: E on a Pushable block to grab it, W pushes it forward, E again lets go.
    ///   Cola: E picks up a can, left click throws it (guards come to look where it lands), E drops it.
    /// </summary>
    [DefaultExecutionOrder(-10)]
    [RequireComponent(typeof(CharacterController))]
    public class HumanMotor : MonoBehaviour
    {
        [Header("Walk")]
        public float walkSpeed = 4.5f;
        public float sprintSpeed = 7f;
        public float crouchSpeed = 2.2f;
        [Tooltip("Capsule height while crouched (standing is 1.95).")]
        public float crouchHeight = 1.45f;
        public float groundAccel = 45f;
        public float airAccel = 12f;
        [Tooltip("Jump height = jumpSpeed² / (2 × gravity): 8.2 → about 1.7 m.")]
        public float jumpSpeed = 8.2f;
        public float gravity = 20f;

        [Header("Ledges")]
        [Tooltip("How far the hips hang below the top of the ledge.")]
        public float hangDrop = 0.9f;
        [Tooltip("How far the hips hang out from the wall.")]
        public float hangOut = 0.38f;
        public float shimmySpeed = 1.6f;
        public float climbTime = 0.6f;
        public float launchSpeed = 12f;
        public float launchUp = 1.5f;
        [Tooltip("Seconds after letting go before you can grab again.")]
        public float regrabDelay = 0.35f;

        [Header("Push")]
        public float pushSpeed = 1.7f;
        public float pushReach = 1.8f;

        [Header("Cola")]
        public float pickupReach = 2.3f;
        public float throwSpeed = 15f;

        public bool InputEnabled = true;
        public HumanMode Mode => _mode;
        /// <summary>A pushable block in reach under the crosshair (for the HUD).</summary>
        public Pushable PushCandidate { get; private set; }
        /// <summary>A cola can E would pick up (for the HUD).</summary>
        public ColaCan CanCandidate { get; private set; }
        public bool Crouched => _crouch;
        /// <summary>A ledge is in reach from the ground, at GrabPoint (for the HUD marker).</summary>
        public bool CanGrab { get; private set; }
        public Vector3 GrabPoint { get; private set; }
        bool _grabIsBlock; // the ledge FindGrab found is the top of a pushable block

        HumanPlayer _p;
        CharacterController _cc;
        HumanMode _mode;
        Vector3 _vel;
        float _yaw, _pitch, _bodyYaw;
        float _regrab;

        // ledge
        Vector3 _edge, _n = Vector3.back, _snapFrom;
        float _snap;
        float _shimmyVel;

        // climb
        Vector3 _climbFrom, _climbTo, _climbHandL, _climbHandR;
        float _climbT;

        // ledge hands (hand over hand while shimmying)
        Vector3 _plantL, _plantR, _stepFromL, _stepFromR;
        float _stepL = -1f, _stepR = -1f; // -1 = planted, else 0..1 progress

        // crouch
        bool _crouch, _crouchToggle;
        float _crouchW;

        // push
        Pushable _block;
        Vector3 _faceN;
        float _lateral;

        const float FeetBelowHips = 0.945f;
        const float HeadAboveHips = 1.005f;
        static readonly QueryTriggerInteraction NoTriggers = QueryTriggerInteraction.Ignore;

        void Awake()
        {
            _p = GetComponent<HumanPlayer>();
            _cc = GetComponent<CharacterController>();
            _yaw = _bodyYaw = _p.ViewYaw;
        }

        public void Teleport(Vector3 pos, float yaw)
        {
            if (_mode == HumanMode.Push) EndPush();
            _cc.enabled = false;
            transform.position = pos;
            _cc.enabled = true;
            _vel = Vector3.zero;
            _yaw = _bodyYaw = yaw;
            _pitch = 0;
            _mode = HumanMode.Ground;
            SetCrouch(false);
            _crouchW = 0f;
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            bool input = InputEnabled;
            if (input && Cursor.lockState == CursorLockMode.Locked)
            {
                var look = Inp.LookDelta;
                _yaw = Mathf.Repeat(_yaw + look.x, 360f);
                _pitch = Mathf.Clamp(_pitch - look.y, -89f, 89f);
            }

            Vector2 mv = input ? Inp.Move : Vector2.zero;
            bool jump = input && Inp.Down(Key.Space);
            bool ePress = input && Inp.Down(Key.E);
            bool wPress = input && Inp.Down(Key.W);
            bool wHeld = input && Inp.Held(Key.W);
            bool sPress = input && Inp.Down(Key.S);
            bool sHeld = input && Inp.Held(Key.S);
            bool sprint = input && Inp.Held(Key.LeftShift);
            // crouch is a toggle: C / Ctrl to crouch, again to stand up
            if (input && (Inp.Down(Key.C) || Inp.Down(Key.LeftCtrl))) _crouchToggle = !_crouchToggle;
            bool crouchHeld = _crouchToggle;
            bool throwPress = input && Cursor.lockState == CursorLockMode.Locked && Inp.LeftDown;

            _p.HandWeight = 0f;
            CanGrab = false;
            CanCandidate = null;
            if (_mode == HumanMode.Ground || _mode == HumanMode.Push || (_mode == HumanMode.Air && _vel.y <= 0.5f)) RidePlatform();
            switch (_mode)
            {
                case HumanMode.Ground:
                case HumanMode.Air: UpdateWalk(dt, mv, jump, sprint, ePress, crouchHeld, throwPress); break;
                case HumanMode.Hang: UpdateHang(dt, mv, jump, wPress, sPress); break;
                case HumanMode.Climb: UpdateClimb(dt); break;
                case HumanMode.Push: UpdatePush(dt, wHeld, ePress, jump); break;
            }

            PushCandidate = _mode == HumanMode.Ground && input && CanCandidate == null && ColaCan.Held == null ? FindPushable(out _) : null;

            // anything but walking needs both hands: let go of the can
            if (_mode != HumanMode.Ground && _mode != HumanMode.Air && ColaCan.Held != null) ColaCan.DropHeld();
            _crouchW = Mathf.MoveTowards(_crouchW, _crouch ? 1f : 0f, dt * 7f);
            _p.Crouch = Smooth(_crouchW);
            _p.Hands = ColaCan.Held != null ? HandPose.Carry : HandPose.Free;
            _p.ThrowT = Mathf.MoveTowards(_p.ThrowT, 0f, dt / 0.35f);

            // fell out of the world
            if (transform.position.y < -40f)
            {
                var sp = SpawnPoint.Find();
                Teleport(sp.position, sp.eulerAngles.y);
            }

            _p.Mode = _mode;
            _p.BodyYaw = _bodyYaw;
            _p.ViewYaw = _yaw;
            _p.ViewPitch = _pitch;
            _p.Velocity = _vel;
            _p.WallNormal = _mode == HumanMode.Push ? _faceN : _n;
        }

        // ------------------------------------------------------------------ walking

        float _stepDist;

        /// <summary>Footsteps guards can hear: one sound per step, carrying 3 (crouched), 6 (walking) or 10 (running).</summary>
        void MakeSounds(float dt, bool grounded, bool sprint)
        {
            float hs = new Vector2(_vel.x, _vel.z).magnitude;
            if (!grounded || !_cc.isGrounded || hs < 0.5f) { _stepDist = 0f; return; }
            bool running = sprint && !_crouch && hs > walkSpeed + 0.5f;
            float stepLength = _crouch ? 0.6f : running ? 1.1f : 0.8f;
            _stepDist += hs * dt;
            if (_stepDist < stepLength) return;
            _stepDist = 0f;
            Noise.EmitPlayer(transform.position, _crouch ? Noise.CrouchRadius : running ? Noise.RunRadius : Noise.WalkRadius);
        }

        void UpdateWalk(float dt, Vector2 mv, bool jump, bool sprint, bool ePress, bool crouchHeld, bool throwPress)
        {
            _bodyYaw = _yaw;
            bool grounded = _cc.isGrounded;

            // ---- crouch (hold). Standing back up needs headroom; jumping stands you up first ----
            if (crouchHeld && grounded && !_crouch) SetCrouch(true);
            else if (_crouch && (!crouchHeld || jump) && CanStand()) SetCrouch(false);
            if (_crouch) jump = false;

            // ---- ledges: grabbed automatically when you jump / fall at one, or walk into one in reach from the ground.
            // Pushable blocks need Space from the ground (walking into one is how you line up a push) ----
            _regrab -= dt;
            Vector3 grabEdge = default, grabN = default;
            CanGrab = !_crouch && _regrab <= 0f && FindGrab(out grabEdge, out grabN);
            GrabPoint = CanGrab && grounded ? grabEdge : default;
            Vector3 toward = Quaternion.Euler(0, _yaw, 0) * new Vector3(mv.x, 0, mv.y);
            bool walkingInto = CanGrab && !_grabIsBlock && toward.sqrMagnitude > 0.1f && Vector3.Dot(toward.normalized, -grabN) > 0.5f;
            if (CanGrab && (jump || !grounded || walkingInto))
            {
                CanGrab = false;
                EnterHang(grabEdge, grabN);
                return;
            }
            if (!grounded) CanGrab = false; // the HUD marker is only for "press Space"

            // ---- cola: E picks up / drops, left click throws ----
            var held = ColaCan.Held;
            if (held != null)
            {
                if (throwPress)
                {
                    Vector3 aim = Quaternion.Euler(_pitch - 4f, _yaw, 0) * Vector3.forward;
                    ColaCan.ThrowHeld(aim * throwSpeed + Vector3.up * 1.5f + Flat(_vel) * 0.5f);
                    _p.ThrowT = 1f;
                }
                else if (ePress) ColaCan.DropHeld();
                ePress = false;
            }
            else
            {
                CanCandidate = ColaCan.FindCandidate(_p.EyePosition, Quaternion.Euler(_pitch, _yaw, 0) * Vector3.forward, pickupReach);
                if (CanCandidate != null && ePress)
                {
                    CanCandidate.PickUp(_p);
                    CanCandidate = null;
                    ePress = false;
                }
            }

            Vector3 wish = Quaternion.Euler(0, _yaw, 0) * new Vector3(mv.x, 0, mv.y);
            float speed = _crouch ? crouchSpeed : sprint ? sprintSpeed : walkSpeed;
            Vector3 hv = new(_vel.x, 0, _vel.z);

            if (grounded || mv != Vector2.zero)
            {
                Vector3 target = wish * speed;
                float accel = grounded ? groundAccel : airAccel;
                if (!grounded && hv.magnitude > speed)
                {
                    // after a launch: steer, but keep the momentum
                    target = target.sqrMagnitude > 0.001f ? target.normalized * hv.magnitude : hv;
                    accel *= 0.5f;
                }
                hv = Vector3.MoveTowards(hv, target, accel * dt);
            }

            if (grounded)
            {
                if (_vel.y < 0f) _vel.y = -2f;
                if (jump) _vel.y = jumpSpeed;
            }
            _vel.y -= gravity * dt;
            _vel.x = hv.x;
            _vel.z = hv.z;

            float fallSpeed = -_vel.y;
            var flags = _cc.Move(_vel * dt);
            if ((flags & CollisionFlags.Above) != 0 && _vel.y > 0f) _vel.y = 0f;
            _mode = _cc.isGrounded ? HumanMode.Ground : HumanMode.Air;
            MakeSounds(dt, grounded, sprint);
            if (!grounded && _cc.isGrounded && fallSpeed > 3f) Noise.EmitPlayer(transform.position, Noise.LandRadius); // landing

            if (_mode == HumanMode.Ground && ePress) TryStartPush();
        }

        // ------------------------------------------------------------------ moving platforms

        /// <summary>Standing on something that moves (the forklift): go along with it, and turn with it.</summary>
        void RidePlatform()
        {
            if (!_cc.enabled) return;
            float r = _cc.radius * 0.9f;
            Vector3 o = transform.position + Vector3.up * (-FeetBelowHips + r + 0.05f);
            if (!Physics.SphereCast(o, r, Vector3.down, out var hit, 0.25f, Layers.World, NoTriggers)) return;
            var plat = hit.collider.GetComponentInParent<Rideable>();
            if (plat == null) return;
            Vector3 p = transform.position;
            Vector3 d = plat.Carry(p) - p;
            float turn = plat.YawDelta;
            if (d.sqrMagnitude > 1e-8f) _cc.Move(d);
            if (Mathf.Abs(turn) > 1e-4f)
            {
                _yaw = Mathf.Repeat(_yaw + turn, 360f);
                _bodyYaw += turn;
                if (_mode == HumanMode.Push) _faceN = Quaternion.Euler(0, turn, 0) * _faceN;
            }
        }

        // ------------------------------------------------------------------ crouch

        const float StandHeight = 1.95f;

        void SetCrouch(bool on)
        {
            _crouch = on;
            if (!on) _crouchToggle = false; // stood up (or made to: jump, ledge grab): the next press crouches again
            float h = on ? crouchHeight : StandHeight;
            _cc.height = h;
            _cc.center = new Vector3(0, -FeetBelowHips + h * 0.5f, 0); // feet stay put, the top comes down
        }

        bool CanStand() => !CapsuleBlocked(transform.position, _cc.radius - 0.02f);

        // ------------------------------------------------------------------ ledges

        /// <summary>A ledge you could grab right now (in front of you, or the way you're moving).</summary>
        bool FindGrab(out Vector3 edge, out Vector3 n)
        {
            Vector3 look = FlatN(Quaternion.Euler(0, _yaw, 0) * Vector3.forward);
            Vector3 moving = Flat(_vel);
            return ProbeGrab(look, out edge, out n) ||
                   (moving.sqrMagnitude > 0.5f && ProbeGrab(moving.normalized, out edge, out n));
        }

        bool ProbeGrab(Vector3 dir, out Vector3 edge, out Vector3 n)
        {
            edge = n = default;
            Vector3 hips = transform.position;
            if (!Physics.SphereCast(hips + Vector3.up * 0.45f, 0.2f, dir, out var wall, 0.6f, Layers.World, NoTriggers)) return false;
            if (Mathf.Abs(wall.normal.y) > 0.3f) return false;
            var pb = wall.collider.GetComponentInParent<Pushable>();
            if (pb != null && pb.Falling) return false;
            Vector3 wn = FlatN(wall.normal);
            if (Vector3.Dot(wn, dir) > -0.3f) return false; // not facing it

            // look down onto the top of the wall from above head reach
            Vector3 above = wall.point - wn * 0.12f;
            above.y = hips.y + 1.5f;
            if (Physics.CheckSphere(above, 0.08f, Layers.World, NoTriggers)) return false;      // no room on top
            if (!Physics.Raycast(above, Vector3.down, out var top, 1.1f, Layers.World, NoTriggers)) return false;
            if (top.normal.y < 0.75f) return false;
            float rel = top.point.y - hips.y;
            if (rel < 0.45f || rel > 1.45f) return false;

            // exact wall plane just under the lip
            Vector3 o = new Vector3(top.point.x, top.point.y - 0.06f, top.point.z) + wn * 0.6f;
            if (Physics.Raycast(o, -wn, out var w2, 0.8f, Layers.World, NoTriggers) && Mathf.Abs(w2.normal.y) < 0.3f)
            {
                wn = FlatN(w2.normal);
                edge = new Vector3(w2.point.x, top.point.y, w2.point.z);
            }
            else edge = new Vector3(wall.point.x, top.point.y, wall.point.z);

            if (CapsuleBlocked(HangPos(edge, wn), 0.3f)) return false;
            n = wn;
            _grabIsBlock = pb != null;
            return true;
        }

        Vector3 HangPos(Vector3 edge, Vector3 n) => edge + n * hangOut + Vector3.down * hangDrop;

        void EnterHang(Vector3 edge, Vector3 n)
        {
            _mode = HumanMode.Hang;
            _edge = edge;
            _n = n;
            _vel = Vector3.zero;
            _cc.enabled = false;
            _snapFrom = transform.position;
            _snap = 0f;
            _bodyYaw = Yaw(-n);
            _shimmyVel = 0f;
            if (_crouch) SetCrouch(false);
            // hands slap onto the lip where they'll hang
            Vector3 right = Vector3.Cross(Vector3.up, -n);
            Vector3 c = LedgeHandCenter(edge, n);
            _plantL = c - right * HandSpread;
            _plantR = c + right * HandSpread;
            _stepL = _stepR = -1f;
        }

        void UpdateHang(float dt, Vector2 mv, bool jump, bool wPress, bool sPress)
        {
            _snap = Mathf.Min(1f, _snap + dt / 0.15f);
            Vector3 right = Vector3.Cross(Vector3.up, -_n);

            float want = mv.x * shimmySpeed;
            _shimmyVel = Mathf.MoveTowards(_shimmyVel, want, 10f * dt);
            if (Mathf.Abs(_shimmyVel) > 0.01f && !Shimmy(_shimmyVel * dt)) _shimmyVel = 0f;

            Vector3 target = HangPos(_edge, _n);
            transform.position = _snap < 1f ? Vector3.Lerp(_snapFrom, target, Smooth(_snap)) : target;
            _bodyYaw = Mathf.MoveTowardsAngle(_bodyYaw, Yaw(-_n), 720f * dt);
            _vel = right * _shimmyVel;

            SetLedgeHands(dt, _edge, _n, right);

            if (jump) Launch();
            else if (sPress) Drop();
            else if (wPress && _snap >= 1f) TryClimb();
        }

        const float HandSpread = 0.22f;
        const float HandStepTime = 0.17f;

        static Vector3 LedgeHandCenter(Vector3 edge, Vector3 n) => edge - n * 0.05f + Vector3.up * 0.02f;

        /// <summary>
        /// Hands stay planted on the lip while the body slides under them; when one falls too far behind
        /// (or gets too far ahead) it lifts and reaches to its new spot, the leading hand first, one at a time.
        /// </summary>
        void SetLedgeHands(float dt, Vector3 edge, Vector3 n, Vector3 right)
        {
            Vector3 c = LedgeHandCenter(edge, n);
            Vector3 homeL = c - right * HandSpread, homeR = c + right * HandSpread;
            float dir = Mathf.Abs(_shimmyVel) > 0.05f ? Mathf.Sign(_shimmyVel) : 0f;
            float limit = dir != 0f ? 0.13f : 0.035f;

            // the hand on the side we're moving toward goes first
            bool rightFirst = dir >= 0f;
            for (int pass = 0; pass < 2; pass++)
            {
                bool isRight = (pass == 0) == rightFirst;
                ref Vector3 plant = ref (isRight ? ref _plantR : ref _plantL);
                ref float step = ref (isRight ? ref _stepR : ref _stepL);
                ref Vector3 from = ref (isRight ? ref _stepFromR : ref _stepFromL);
                float otherStep = isRight ? _stepL : _stepR;
                Vector3 home = isRight ? homeR : homeL;

                if (step < 0f)
                {
                    Vector3 off = plant - home;
                    float along = Vector3.Dot(off, right);
                    bool lost = (off - right * along).sqrMagnitude > 0.04f; // edge turned a corner / changed height
                    if ((Mathf.Abs(along) > limit || lost) && otherStep < 0f)
                    {
                        step = 0f;
                        from = plant;
                    }
                }
                if (step >= 0f)
                {
                    step = Mathf.Min(1f, step + dt / HandStepTime);
                    // reach a little past home in the direction of travel, so the next step comes later
                    Vector3 goal = home + right * (dir * 0.07f);
                    float u = Smooth(step);
                    float arc = Mathf.Sin(step * Mathf.PI);
                    plant = Vector3.Lerp(from, goal, u) + Vector3.up * (arc * 0.07f) + n * (arc * 0.05f);
                    if (step >= 1f)
                    {
                        plant = goal;
                        step = -1f;
                    }
                }
            }
            _p.HandL = _plantL;
            _p.HandR = _plantR;
            _p.HandWeight = 1f;
        }

        bool Shimmy(float step)
        {
            Vector3 right = Vector3.Cross(Vector3.up, -_n);
            Vector3 dir = right * Mathf.Sign(step);
            float dist = Mathf.Abs(step);
            Vector3 hips = transform.position;

            // body or hands would hit something to the side
            if (Physics.SphereCast(hips + Vector3.up * 0.3f, 0.25f, dir, out _, dist + 0.1f, Layers.World, NoTriggers)) return false;
            if (Physics.Raycast(_edge + _n * 0.12f + Vector3.up * 0.08f, dir, dist + 0.3f, Layers.World, NoTriggers)) return false;
            // the ledge has to continue under the leading hand
            if (!ProbeLedgeAt(_edge + dir * (dist + 0.22f), out _, out _)) return false;
            if (!ProbeLedgeAt(_edge + dir * dist, out var e2, out var n2)) return false;
            _edge = e2;
            _n = n2;
            return true;
        }

        bool ProbeLedgeAt(Vector3 p, out Vector3 edge, out Vector3 n)
        {
            edge = n = default;
            Vector3 o = p + _n * 0.5f + Vector3.down * 0.08f;
            if (!Physics.Raycast(o, -_n, out var w, 0.8f, Layers.World, NoTriggers) || Mathf.Abs(w.normal.y) > 0.35f) return false;
            Vector3 wn = FlatN(w.normal);
            if (Vector3.Angle(wn, _n) > 50f) return false;
            Vector3 above = w.point - wn * 0.1f + Vector3.up * 0.4f;
            if (Physics.CheckSphere(above, 0.08f, Layers.World, NoTriggers)) return false;
            if (!Physics.Raycast(above, Vector3.down, out var t, 0.6f, Layers.World, NoTriggers) || t.normal.y < 0.75f) return false;
            if (Mathf.Abs(t.point.y - p.y) > 0.2f) return false;
            edge = new Vector3(w.point.x, t.point.y, w.point.z);
            n = wn;
            return true;
        }

        void TryClimb()
        {
            Vector3 stand = _edge - _n * 0.5f + Vector3.up * (FeetBelowHips + 0.03f);
            if (CapsuleBlocked(stand, 0.33f)) return; // no room to stand up there
            _mode = HumanMode.Climb;
            _climbFrom = transform.position;
            _climbTo = stand;
            _climbT = 0f;
            _climbHandL = _p.HandL;
            _climbHandR = _p.HandR;
        }

        void UpdateClimb(float dt)
        {
            Vector3 prev = transform.position;
            _climbT = Mathf.Min(1f, _climbT + dt / climbTime);
            float u = _climbT;
            float up = Smooth(Mathf.Clamp01(u / 0.55f));
            float fwd = Smooth(Mathf.Clamp01((u - 0.45f) / 0.55f));
            Vector3 p = Vector3.Lerp(_climbFrom, _climbTo, fwd);
            p.y = Mathf.Lerp(_climbFrom.y, _climbTo.y, up);
            transform.position = p;
            _vel = (p - prev) / dt;

            _p.HandL = _climbHandL;
            _p.HandR = _climbHandR;
            _p.HandWeight = 1f - Smooth(Mathf.Clamp01((u - 0.7f) / 0.3f));

            if (u >= 1f)
            {
                _cc.enabled = true;
                _mode = HumanMode.Ground;
                _vel = Vector3.zero;
            }
        }

        void Drop()
        {
            _cc.enabled = true;
            _mode = HumanMode.Air;
            _vel = _n * 1.2f;
            _regrab = regrabDelay;
        }

        void Launch()
        {
            Vector3 dir = Quaternion.Euler(_pitch, _yaw, 0) * Vector3.forward;
            _cc.enabled = true;
            _mode = HumanMode.Air;
            _vel = dir * launchSpeed + Vector3.up * launchUp;
            _regrab = regrabDelay;
        }

        bool CapsuleBlocked(Vector3 root, float radius)
        {
            Vector3 a = root + Vector3.up * (-FeetBelowHips + radius + 0.05f);
            Vector3 b = root + Vector3.up * (HeadAboveHips - radius);
            return Physics.CheckCapsule(a, b, radius, Layers.World, NoTriggers);
        }

        // ------------------------------------------------------------------ pushing

        Pushable FindPushable(out RaycastHit hit)
        {
            Vector3 dir = Quaternion.Euler(_pitch, _yaw, 0) * Vector3.forward;
            if (Physics.Raycast(_p.EyePosition, dir, out hit, pushReach, Layers.World, NoTriggers) && Mathf.Abs(hit.normal.y) < 0.5f)
            {
                var pb = hit.collider.GetComponentInParent<Pushable>();
                if (pb != null && !pb.Falling) return pb;
            }
            return null;
        }

        void TryStartPush()
        {
            var pb = FindPushable(out var hit);
            if (pb == null || !pb.GetFace(hit.normal, out var n, out var center, out float halfWidth, out _, out _)) return;
            if (_crouch)
            {
                if (!CanStand()) return;
                SetCrouch(false);
            }
            _block = pb;
            _faceN = n;
            Vector3 t = Vector3.Cross(Vector3.up, -n);
            _lateral = halfWidth > 0.3f
                ? Mathf.Clamp(Vector3.Dot(transform.position - center, t), -halfWidth + 0.3f, halfWidth - 0.3f)
                : 0f;
            _mode = HumanMode.Push;
            pb.Grabbed = true;
        }

        void EndPush()
        {
            if (_block != null) _block.Grabbed = false;
            _block = null;
            _mode = HumanMode.Ground;
        }

        void UpdatePush(float dt, bool wHeld, bool ePress, bool jump)
        {
            if (_block == null || _block.Falling || ePress) { EndPush(); return; }
            if (jump)
            {
                EndPush();
                _vel.y = jumpSpeed;
                _mode = HumanMode.Air;
                _cc.Move(_vel * dt);
                return;
            }
            if (!_block.GetFace(_faceN, out var n, out var center, out float halfWidth, out float bottom, out float top)) { EndPush(); return; }
            _faceN = n;
            Vector3 t = Vector3.Cross(Vector3.up, -n);
            Vector3 stand = center + t * _lateral + n * (0.35f + 0.15f); // close enough that the arms reach the face nearly straight
            Vector3 to = Flat(stand - transform.position);
            if (to.magnitude > 1.3f) { EndPush(); return; }

            Vector3 move = to * Mathf.Min(1f, 10f * dt);
            if (wHeld)
            {
                Vector3 d = -n * (pushSpeed * dt);
                if (_block.TryMove(d)) move += d;
            }
            _vel.y = _cc.isGrounded ? -2f : _vel.y - gravity * dt;
            _cc.Move(move + Vector3.up * (_vel.y * dt));
            _vel = new Vector3(move.x / dt, _vel.y, move.z / dt);
            _bodyYaw = Mathf.MoveTowardsAngle(_bodyYaw, Yaw(-n), 540f * dt);

            // palms flat on the face at chest height
            float hy = Mathf.Clamp(transform.position.y + 0.5f, bottom + 0.15f, top - 0.12f); // shoulder height
            Vector3 c = center + t * _lateral;
            c.y = hy;
            _p.HandL = c - t * 0.2f + n * 0.07f; // palms just in front of the face, not in it
            _p.HandR = c + t * 0.2f + n * 0.07f;
            _p.HandWeight = 1f;

            if (_block.Falling) EndPush();
        }

        // ------------------------------------------------------------------ helpers

        static Vector3 Flat(Vector3 v)
        {
            v.y = 0;
            return v;
        }

        static Vector3 FlatN(Vector3 v)
        {
            v.y = 0;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        static float Yaw(Vector3 dir) => Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        static float Smooth(float x) => x * x * (3f - 2f * x);
    }
}
