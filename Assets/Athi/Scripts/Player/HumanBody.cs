using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Athi
{
    /// <summary>
    /// Procedural animation for the Gunbound "fellas" rig (adapted from Gunbound's ProceduralAnimator):
    /// walking gait with swinging arms, crouching, airborne tuck, hanging from ledges (hand over hand),
    /// pulling up, pushing blocks, carrying / throwing a can, holding a gun (guards), head look, and two-bone IK.
    /// In first person the whole body except the head is drawn (the full body still casts the shadow),
    /// and the eye slides forward as you look down so you see your chest and feet, never the inside.
    /// Works for anything with a Biped state (the human and the guards).
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class HumanBody : MonoBehaviour
    {
        [Tooltip("The \"PlayerModel\" object (half-scale fellas rig, hips at the player root).")]
        public Transform model;

        [Header("Carried can (eye space: x right, y up, z forward)")]
        public Vector3 readyHand = new(0.2f, -0.3f, 0.42f);
        public float palmDistance = 0.08f;
        public float maxReadyPitch = 35f;

        [Header("Gait")]
        public float groundY = -0.92f;
        public float stanceWidth = 0.13f;
        public float maxStride = 0.42f;
        public float stepHeight = 0.12f;

        [Header("Arm swing (degrees)")]
        public float walkSwing = 22f;
        public float runSwing = 42f;

        [Header("First person camera")]
        [Tooltip("How far in front of the head the eye sits looking straight ahead.")]
        public float eyeForward = 0.08f;
        [Tooltip("Extra forward slide when looking straight down (so you look over your chest, not into it).")]
        public float eyeForwardDown = 0.2f;

        public Vector3 EyePosition { get; private set; }
        /// <summary>Right palm after posing (for held items / guns).</summary>
        public Vector3 RightPalm { get; private set; }
        public Vector3 RightHandDir { get; private set; } = Vector3.forward;

        Biped _p;
        Transform _model, _rigRoot, _pelvis, _chest, _head;
        Limb _armL, _armR, _legL, _legR;
        readonly List<(Transform t, Quaternion r, Vector3 p)> _bind = new();
        float _eyeHeight = 0.865f;
        bool _ok;

        SkinnedMeshRenderer _fpBody;
        readonly List<SkinnedMeshRenderer> _bodies = new();
        bool _firstPerson;

        float _phase, _moveW, _airW, _hangW, _pushW, _climbW, _handW, _crouchW, _carryW, _rifleW, _runW;
        Vector3 _footL, _footR;
        Quaternion _sway = Quaternion.identity;
        float _lastViewYaw, _lastViewPitch;

        class Limb { public Transform root, upper, lower, end, tip; public float side, a, b; }

        public void Init(Transform model)
        {
            _p = GetComponent<Biped>();
            if (model == null) model = this.model;
            _model = model;
            this.model = model;
            // bones are posed procedurally; an imported Animator would fight it
            foreach (var anim in model.GetComponentsInChildren<Animator>(true)) anim.enabled = false;
            var b = new Dictionary<string, Transform>();
            foreach (var t in model.GetComponentsInChildren<Transform>(true))
                if (!b.ContainsKey(t.name)) b[t.name] = t;
            _rigRoot = Get(b, "both rig");
            _pelvis = Get(b, "Bone");
            _chest = Get(b, "Bone.003");
            _head = Get(b, "Bone.001");
            _armL = MakeLimb(b, "Arm L", -1);
            _armR = MakeLimb(b, "Arm R", 1);
            _legL = MakeLimb(b, "Leg L", -1);
            _legR = MakeLimb(b, "Leg R", 1);
            foreach (var t in model.GetComponentsInChildren<Transform>(true)) _bind.Add((t, t.localRotation, t.localPosition));
            if (_head) _eyeHeight = Vector3.Dot(_head.position + _head.rotation * Vector3.up * 0.15f - model.position, model.up);
            _ok = _rigRoot && _pelvis && _chest && _head && _armL != null && _armR != null && _legL != null && _legR != null;
            if (!_ok) Debug.LogWarning("[Athi] Player rig bones not found; the body won't animate.");

            BuildFirstPersonBody();
            SetFirstPerson(false);
            EyePosition = transform.position + Vector3.up * _eyeHeight;
        }

        static Transform Get(Dictionary<string, Transform> b, string n) => b.TryGetValue(n, out var t) ? t : null;

        static Limb MakeLimb(Dictionary<string, Transform> b, string n, float side)
        {
            if (!b.TryGetValue(n, out var root) || !b.TryGetValue(n + ".001", out var up) || !b.TryGetValue(n + ".002", out var lo) ||
                !b.TryGetValue(n + ".003", out var end) || !b.TryGetValue(n + ".003_end", out var tip)) return null;
            return new Limb
            {
                root = root, upper = up, lower = lo, end = end, tip = tip, side = side,
                a = Vector3.Distance(up.position, lo.position), b = Vector3.Distance(lo.position, end.position),
            };
        }

        // ------------------------------------------------------------------ first person body (everything but the head)

        static readonly Dictionary<Mesh, Mesh> HeadlessCache = new();

        void BuildFirstPersonBody()
        {
            var headBones = new HashSet<Transform>();
            if (_head != null) foreach (var t in _head.GetComponentsInChildren<Transform>(true)) headBones.Add(t);
            foreach (var smr in _model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.name == "FP_Body") continue;
                _bodies.Add(smr);
                if (_fpBody != null || headBones.Count == 0) continue;
                var mesh = smr.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                var headless = GetHeadlessMesh(mesh, smr.bones, headBones);
                if (headless == null) continue;
                var go = new GameObject("FP_Body");
                go.layer = gameObject.layer;
                go.transform.SetParent(smr.transform.parent, false);
                go.transform.localPosition = smr.transform.localPosition;
                go.transform.localRotation = smr.transform.localRotation;
                go.transform.localScale = smr.transform.localScale;
                _fpBody = go.AddComponent<SkinnedMeshRenderer>();
                _fpBody.sharedMesh = headless;
                _fpBody.bones = smr.bones;
                _fpBody.rootBone = smr.rootBone;
                _fpBody.sharedMaterials = smr.sharedMaterials;
                _fpBody.updateWhenOffscreen = true;
                _fpBody.shadowCastingMode = ShadowCastingMode.Off;
            }
        }

        public void SetFirstPerson(bool fp)
        {
            _firstPerson = fp;
            foreach (var smr in _bodies)
            {
                smr.shadowCastingMode = fp ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.On;
                smr.updateWhenOffscreen = true;
            }
            if (_fpBody != null) _fpBody.enabled = fp;
        }

        /// <summary>The body mesh without the triangles skinned to the head (and the top of the neck).</summary>
        static Mesh GetHeadlessMesh(Mesh src, Transform[] bones, HashSet<Transform> headBones)
        {
            if (HeadlessCache.TryGetValue(src, out var cached) && cached != null) return cached;
            var isHeadBone = new bool[bones.Length];
            bool any = false;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && headBones.Contains(bones[i])) { isHeadBone[i] = true; any = true; }
            if (!any) return null;
            var weights = src.boneWeights;
            if (weights == null || weights.Length != src.vertexCount) return null;
            var isHead = new bool[weights.Length];
            for (int v = 0; v < weights.Length; v++)
            {
                var w = weights[v];
                float h = 0f;
                if (w.boneIndex0 < isHeadBone.Length && isHeadBone[w.boneIndex0]) h += w.weight0;
                if (w.boneIndex1 < isHeadBone.Length && isHeadBone[w.boneIndex1]) h += w.weight1;
                if (w.boneIndex2 < isHeadBone.Length && isHeadBone[w.boneIndex2]) h += w.weight2;
                if (w.boneIndex3 < isHeadBone.Length && isHeadBone[w.boneIndex3]) h += w.weight3;
                isHead[v] = h >= 0.3f; // a bit generous, so no neck ring floats in front of the eye
            }
            var mesh = Instantiate(src);
            mesh.name = src.name + "_Headless";
            for (int s = 0; s < src.subMeshCount; s++)
            {
                var tris = src.GetTriangles(s);
                var kept = new List<int>(tris.Length);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                    if (!isHead[tris[t]] && !isHead[tris[t + 1]] && !isHead[tris[t + 2]])
                    {
                        kept.Add(tris[t]); kept.Add(tris[t + 1]); kept.Add(tris[t + 2]);
                    }
                mesh.SetTriangles(kept, s);
            }
            HeadlessCache[src] = mesh;
            return mesh;
        }

        // ------------------------------------------------------------------ pose

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (_p == null) return;
            var mode = _p.Mode;
            transform.rotation = Quaternion.Euler(0, _p.BodyYaw, 0);
            Quaternion view = _p.ViewRotation;
            if (!_ok)
            {
                EyePosition = transform.position + Vector3.up * (_eyeHeight - HumanPlayer.CrouchDrop * _p.Crouch);
                return;
            }

            bool grounded = mode == HumanMode.Ground || mode == HumanMode.Push;
            bool hanging = mode == HumanMode.Hang || mode == HumanMode.Climb;
            Quaternion yawRot = transform.rotation;
            Vector3 vel = _p.Velocity;
            Vector3 lv = Quaternion.Inverse(yawRot) * new Vector3(vel.x, 0, vel.z);
            float speed = lv.magnitude;
            Vector3 moveDir = speed > 0.1f ? lv / speed : Vector3.forward;

            float k = 1f - Mathf.Exp(-12f * dt);
            _airW = Mathf.Lerp(_airW, mode == HumanMode.Air ? 1 : 0, 1f - Mathf.Exp(-8f * dt));
            _hangW = Mathf.Lerp(_hangW, hanging ? 1 : 0, k);
            _climbW = Mathf.Lerp(_climbW, mode == HumanMode.Climb ? 1 : 0, k);
            _pushW = Mathf.Lerp(_pushW, mode == HumanMode.Push ? 1 : 0, k);
            _moveW = Mathf.Lerp(_moveW, grounded ? Mathf.Clamp01(speed / 3f) : 0, k);
            _runW = Mathf.Lerp(_runW, grounded ? Mathf.Clamp01((speed - 4.6f) / 2f) : 0, 1f - Mathf.Exp(-6f * dt));
            _handW = Mathf.Lerp(_handW, _p.HandWeight, 1f - Mathf.Exp(-20f * dt));
            _crouchW = _p.Crouch;
            _carryW = Mathf.Lerp(_carryW, _p.Hands == HandPose.Carry || _p.ThrowT > 0f ? 1 : 0, 1f - Mathf.Exp(-14f * dt));
            _rifleW = Mathf.Lerp(_rifleW, _p.Hands == HandPose.Rifle ? 1 : 0, 1f - Mathf.Exp(-14f * dt));

            // ---- reset to bind pose ----
            foreach (var (bt, br, bp) in _bind) { bt.localRotation = br; bt.localPosition = bp; }
            _model.localRotation = Quaternion.identity;

            Quaternion frame = _model.rotation;
            Vector3 origin = _model.position;
            Vector3 fUp = frame * Vector3.up, fFwd = frame * Vector3.forward, fRight = frame * Vector3.right;

            // ---- gait ----
            if (grounded)
            {
                float cycle = Mathf.Clamp(1.3f + speed * 0.11f, 1.3f, 3.6f) * Mathf.Lerp(1f, 0.75f, _crouchW);
                _phase += Mathf.PI * 2f * speed * dt / cycle;
            }
            else if (hanging) _phase += Mathf.PI * 2f * Mathf.Abs(lv.x) * dt / 1.2f; // little kicks while shimmying
            _phase = Mathf.Repeat(_phase, Mathf.PI * 2f);
            float bob = (Mathf.Cos(_phase * 2f) * 0.5f - 0.5f) * Mathf.Lerp(0.05f, 0.07f, _runW) * _moveW;
            float drop = HumanPlayer.CrouchDrop * _crouchW;

            // ---- hips & spine ----
            _rigRoot.position += fUp * (bob - drop);
            float lean = Mathf.Clamp(lv.z * 0.9f, -6f, 10f) * _moveW + _runW * 4f + _airW * 6f + _pushW * 16f + _hangW * 4f + _crouchW * 14f;
            _pelvis.rotation = Quaternion.AngleAxis(lean, fRight) * _pelvis.rotation;
            // shoulders counter-rotate against the hips a little while walking
            float twist = Mathf.Sin(_phase) * 6f * _moveW * Mathf.Sign(moveDir.z + 0.01f);

            // head follows the view (including turning around while hanging)
            float yawDelta = Mathf.Clamp(Mathf.DeltaAngle(_p.BodyYaw, _p.ViewYaw), -85f, 85f);
            float p = Mathf.Clamp(_p.ViewPitch, -85f, 85f);
            _chest.rotation = Quaternion.AngleAxis(yawDelta * 0.25f + twist, fUp) * Quaternion.AngleAxis(p * 0.3f - lean * 0.3f, fRight) * _chest.rotation;
            Vector3 headRight = Quaternion.AngleAxis(yawDelta, fUp) * fRight;
            _head.rotation = Quaternion.AngleAxis(p * 0.6f - lean * 0.6f, headRight) * Quaternion.AngleAxis(yawDelta * 0.75f - twist, fUp) * _head.rotation;

            // ---- eyes: slide forward (over the chest) as you look down, so the camera never ends up inside the body ----
            Vector3 viewFlat = view * Vector3.forward;
            viewFlat.y = 0;
            viewFlat = viewFlat.sqrMagnitude > 1e-4f ? viewFlat.normalized : fFwd;
            float down = Mathf.Clamp01(_p.ViewPitch / 80f);
            float fwd = eyeForward + eyeForwardDown * down * down * (1f - _hangW);
            EyePosition = origin + fUp * (_eyeHeight - drop + bob * 0.5f + 0.03f * down) + viewFlat * fwd;

            // ---- arms ----
            PoseArms(dt, view, fRight, fUp, fFwd, mode, moveDir);

            // ---- legs ----
            SolveLeg(_legL, ref _footL, 0f, dt, origin, frame, moveDir, speed, grounded);
            SolveLeg(_legR, ref _footR, Mathf.PI, dt, origin, frame, moveDir, speed, grounded);
        }

        void PoseArms(float dt, Quaternion view, Vector3 fRight, Vector3 fUp, Vector3 fFwd, HumanMode mode, Vector3 moveDir)
        {
            // the carry pose lags behind fast mouse moves a little (sway)
            float yawD = Mathf.DeltaAngle(_lastViewYaw, _p.ViewYaw);
            float pitchD = _p.ViewPitch - _lastViewPitch;
            _lastViewYaw = _p.ViewYaw;
            _lastViewPitch = _p.ViewPitch;
            Quaternion target = Quaternion.Euler(Mathf.Clamp(pitchD * 0.6f, -6f, 6f), Mathf.Clamp(-yawD * 0.6f, -6f, 6f), 0);
            _sway = Quaternion.Slerp(_sway, target, 1f - Mathf.Exp(-10f * dt));
            _sway = Quaternion.Slerp(_sway, Quaternion.identity, 1f - Mathf.Exp(-6f * dt));

            float readyPitch = Mathf.Clamp(_p.ViewPitch, -maxReadyPitch, maxReadyPitch);
            Quaternion readyRot = Quaternion.Euler(readyPitch, _p.ViewYaw, 0) * _sway;
            Quaternion aimRot = Quaternion.Euler(Mathf.Clamp(_p.ViewPitch, -70f, 70f), _p.ViewYaw, 0);
            Vector3 eyeBase = _model.position + fUp * (_eyeHeight - HumanPlayer.CrouchDrop * _crouchW);

            Vector3 n = _p.WallNormal.sqrMagnitude > 0.1f ? _p.WallNormal.normalized : -fFwd;
            bool ledge = mode == HumanMode.Hang || mode == HumanMode.Climb || (_hangW > 0.5f && _handW > 0.01f);
            // walking backwards: the arms still swing against the legs
            float gaitSign = moveDir.z < -0.3f ? -1f : 1f;

            for (int i = 0; i < 2; i++)
            {
                var arm = i == 0 ? _armL : _armR;
                float side = arm.side;
                Vector3 shoulder = arm.upper.position;

                // ---- free: swing at the sides, opposite to the leg on the same side ----
                float legFwd = Mathf.Sin(_phase + (side > 0 ? Mathf.PI : 0f)); // +1 = that side's foot is forward
                float amp = Mathf.Lerp(walkSwing, runSwing, _runW) * _moveW;
                float swing = -legFwd * gaitSign * amp + _crouchW * 12f;
                float elbow = Mathf.Lerp(10f, 85f, _runW) + Mathf.Max(0f, swing) * 0.5f * (0.4f + _runW) + _crouchW * 20f;
                Vector3 hang = (-fUp + fRight * (side * 0.1f)).normalized;
                // in the air the arms come up and out for balance
                hang = Vector3.Slerp(hang, (-fUp * 0.45f + fRight * (side * 0.85f) + fFwd * 0.15f).normalized, _airW * 0.6f);
                elbow = Mathf.Lerp(elbow, 35f, _airW);
                Vector3 upperDir = Quaternion.AngleAxis(-swing, fRight) * hang;
                Vector3 elbowPos = shoulder + upperDir * arm.a;
                Vector3 foreDir = Quaternion.AngleAxis(-(swing + elbow), fRight) * hang;
                Vector3 freePalm = elbowPos + foreDir * (arm.b + palmDistance);
                Vector3 freeDir = (foreDir + fRight * (-side * 0.08f)).normalized;
                Vector3 freePole = elbowPos + (elbowPos - (shoulder + freePalm) * 0.5f) - fFwd * 0.08f + fRight * (side * 0.04f);

                Vector3 palm = freePalm, dir = freeDir, pole = freePole;

                // ---- carrying a can (right hand) / throwing it ----
                if (side > 0 && _carryW > 0.001f)
                {
                    Vector3 off = readyHand;
                    if (_p.ThrowT > 0f)
                    {
                        float u = 1f - _p.ThrowT;
                        Vector3 back = new(0.32f, 0.02f, -0.05f), thru = new(0.1f, -0.12f, 0.62f);
                        off = u < 0.3f ? Vector3.Lerp(back, thru, Smooth(u / 0.3f)) : Vector3.Lerp(thru, readyHand, Smooth((u - 0.3f) / 0.7f));
                    }
                    Vector3 carryPalm = eyeBase + readyRot * off;
                    Vector3 carryDir = (readyRot * new Vector3(-0.15f, 0.15f, 1f)).normalized;
                    Vector3 carryPole = shoulder - fUp * 0.6f + fRight * 0.45f - fFwd * 0.15f;
                    palm = Vector3.Lerp(palm, carryPalm, _carryW);
                    dir = Vector3.Slerp(dir, carryDir, _carryW).normalized;
                    pole = Vector3.Lerp(pole, carryPole, _carryW);
                }

                // ---- holding a gun: right hand on the grip, left under the barrel ----
                if (_rifleW > 0.001f)
                {
                    Vector3 off = side > 0 ? new Vector3(0.16f, -0.24f, 0.3f) : new Vector3(0.03f, -0.21f, 0.6f);
                    Vector3 gunPalm = eyeBase + aimRot * off;
                    Vector3 gunDir = side > 0 ? aimRot * Vector3.forward : (aimRot * new Vector3(0.5f, 0.3f, 1f)).normalized;
                    Vector3 gunPole = shoulder - fUp * 0.7f + fRight * (side * 0.35f) - fFwd * 0.1f;
                    palm = Vector3.Lerp(palm, gunPalm, _rifleW);
                    dir = Vector3.Slerp(dir, gunDir, _rifleW).normalized;
                    pole = Vector3.Lerp(pole, gunPole, _rifleW);
                }

                // ---- hands on a ledge / block face ----
                float w = _handW;
                if (w > 0.001f)
                {
                    Vector3 contact = side < 0 ? _p.HandL : _p.HandR;
                    Vector3 contactDir = ledge
                        ? (-n * 0.7f + Vector3.down * 0.9f).normalized       // fingers curl over the lip
                        : (Vector3.up * 0.9f - n * 0.1f - Vector3.Cross(Vector3.up, -n) * (0.15f * side)).normalized; // palms up the face, fingers in a little
                    // hanging: elbows out to the sides. pushing: elbows down and tucked, so the upper arms
                    // don't swing out and back past the camera
                    Vector3 poleContact = ledge
                        ? shoulder + fRight * (side * 0.6f) - fUp * 0.15f + n * 0.35f
                        : shoulder - fUp * 0.8f + fRight * (side * 0.2f) + fFwd * 0.1f;
                    palm = Vector3.Lerp(palm, contact, w);
                    dir = Vector3.Slerp(dir, contactDir, w).normalized;
                    pole = Vector3.Lerp(pole, poleContact, w);
                }

                // shoulders shrug up to reach a ledge; stay put otherwise
                float reach = Mathf.Lerp(Mathf.Lerp(0.05f, 0.15f, Mathf.Max(_carryW * (side > 0 ? 1 : 0), _rifleW)), ledge ? 0.45f : 0.12f, w);
                SolveArm(arm, palm - dir * palmDistance, dir, pole, reach);

                if (side > 0)
                {
                    RightHandDir = dir;
                    RightPalm = arm.end.position + dir * palmDistance;
                }
            }
        }

        static float Smooth(float x) => x * x * (3f - 2f * x);

        void SolveArm(Limb arm, Vector3 wristTarget, Vector3 handDir, Vector3 pole, float clavicleReach)
        {
            Vector3 clavDir = arm.upper.position - arm.root.position;
            Vector3 toTarget = wristTarget - arm.root.position;
            Vector3 aim = Vector3.Slerp(clavDir.normalized, toTarget.normalized, clavicleReach) * clavDir.magnitude;
            Aim(arm.root, arm.upper.position, arm.root.position + aim);
            TwoBone(arm.upper, arm.lower, arm.end, wristTarget, pole);
            Aim(arm.end, arm.tip.position, arm.end.position + handDir);
        }

        void SolveLeg(Limb leg, ref Vector3 smoothed, float phaseOffset, float dt, Vector3 origin, Quaternion frame,
            Vector3 moveDir, float speed, bool grounded)
        {
            float side = leg.side;
            Vector3 fFwd = frame * Vector3.forward, fUp = frame * Vector3.up, fRight = frame * Vector3.right;

            // ground gait
            float ph = _phase + phaseOffset;
            float stride = Mathf.Clamp(speed * 0.045f, 0f, maxStride) * _moveW;
            Vector3 g = new Vector3(side * (stanceWidth + 0.05f * _crouchW), groundY, side * -0.03f + 0.04f * _crouchW) + Vector3.back * (0.18f * _pushW);
            g += moveDir * (Mathf.Sin(ph) * stride);
            g.y += Mathf.Max(0f, Mathf.Cos(ph)) * (stepHeight * Mathf.Clamp01(stride * 4f) + stride * 0.3f);

            // airborne tuck
            float vy = _p.Velocity.y;
            float tuck = Mathf.Clamp01(1f - vy / 10f) * 0.1f;
            Vector3 a = new(side * (stanceWidth + 0.03f), groundY + 0.28f - tuck, side < 0 ? 0.18f : -0.12f);

            // hanging: legs dangle, kicking a little while shimmying; knees come up while climbing
            float kick = Mathf.Sin(ph) * 0.08f;
            Vector3 h = new(side * 0.14f, groundY + 0.04f + Mathf.Max(0, kick), 0.04f + kick * 0.5f);
            Vector3 c = new(side * 0.16f, groundY + 0.45f, 0.22f);
            h = Vector3.Lerp(h, c, _climbW);

            Vector3 local = Vector3.Lerp(g, a, _airW);
            local = Vector3.Lerp(local, h, _hangW);
            Vector3 world = origin + frame * local;

            if (grounded && Physics.Raycast(world + fUp * 0.5f, -fUp, out var hit, 0.9f, Layers.World, QueryTriggerInteraction.Ignore))
            {
                float lift = local.y - groundY;
                world = hit.point + fUp * (0.04f + Mathf.Max(0, lift));
            }

            float sk = 1f - Mathf.Exp(-30f * dt);
            if (smoothed == Vector3.zero || (smoothed - world).sqrMagnitude > 4f) smoothed = world;
            else smoothed = Vector3.Lerp(smoothed, world, sk);

            Vector3 knee = leg.upper.position + fFwd * 1f + fRight * side * 0.12f;
            TwoBone(leg.upper, leg.lower, leg.end, smoothed, knee);
            Vector3 footFwd = Vector3.ProjectOnPlane(fFwd, fUp).normalized;
            Vector3 toes = footFwd * 0.9f - fUp * (0.25f + 0.6f * _hangW * (1 - _climbW));
            Aim(leg.end, leg.tip.position, leg.end.position + toes);
        }

        // ---------------- IK helpers (from Gunbound) ----------------

        static void Aim(Transform bone, Vector3 childPoint, Vector3 target)
        {
            Vector3 from = childPoint - bone.position;
            Vector3 to = target - bone.position;
            if (from.sqrMagnitude < 1e-8f || to.sqrMagnitude < 1e-8f) return;
            bone.rotation = Quaternion.FromToRotation(from, to) * bone.rotation;
        }

        static void TwoBone(Transform upper, Transform lower, Transform end, Vector3 target, Vector3 pole)
        {
            Vector3 root = upper.position;
            float a = Vector3.Distance(root, lower.position);
            float b = Vector3.Distance(lower.position, end.position);
            Vector3 toT = target - root;
            float d = Mathf.Clamp(toT.magnitude, Mathf.Abs(a - b) + 0.001f, a + b - 0.001f);
            Vector3 dir = toT.sqrMagnitude > 1e-8f ? toT.normalized : Vector3.down;
            float cosA = Mathf.Clamp((a * a + d * d - b * b) / (2f * a * d), -1f, 1f);
            float sinA = Mathf.Sqrt(1f - cosA * cosA);
            Vector3 bend = Vector3.ProjectOnPlane(pole - root, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(Vector3.forward, dir);
            bend.Normalize();
            Vector3 knee = root + dir * (a * cosA) + bend * (a * sinA);
            Aim(upper, lower.position, knee);
            Aim(lower, end.position, root + dir * d);
        }
    }
}
