using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Athi
{
    /// <summary>
    /// Procedural animation for the Gunbound "fellas" rig (adapted from Gunbound's ProceduralAnimator):
    /// walking gait, airborne tuck, hanging from ledges, pulling up, pushing blocks, head look, and
    /// two-bone IK that puts the hands on ledges / block faces or in a relaxed "ready" pose in front of
    /// the camera. In first person only the arms are drawn (the full body still casts the shadow).
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class HumanBody : MonoBehaviour
    {
        [Tooltip("The \"PlayerModel\" object (half-scale fellas rig, hips at the player root).")]
        public Transform model;

        [Header("Hands (eye space: x right, y up, z forward)")]
        public Vector3 readyHand = new(0.2f, -0.3f, 0.42f);
        public float palmDistance = 0.08f;
        public float maxReadyPitch = 35f;

        [Header("Gait")]
        public float groundY = -0.92f;
        public float stanceWidth = 0.13f;
        public float maxStride = 0.42f;
        public float stepHeight = 0.12f;

        public Vector3 EyePosition { get; private set; }

        HumanPlayer _p;
        Transform _model, _rigRoot, _pelvis, _chest, _head;
        Limb _armL, _armR, _legL, _legR;
        readonly List<(Transform t, Quaternion r, Vector3 p)> _bind = new();
        float _eyeHeight = 0.865f;
        bool _ok;

        SkinnedMeshRenderer _arms;
        readonly List<SkinnedMeshRenderer> _bodies = new();
        bool _firstPerson;

        float _phase, _moveW, _airW, _hangW, _pushW, _climbW, _handW;
        Vector3 _footL, _footR;
        Quaternion _sway = Quaternion.identity;
        float _lastViewYaw, _lastViewPitch;

        class Limb { public Transform root, upper, lower, end, tip; public float side; }

        public void Init(Transform model)
        {
            _p = GetComponent<HumanPlayer>();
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

            BuildFirstPersonArms();
            SetFirstPerson(false);
            EyePosition = transform.position + Vector3.up * _eyeHeight;
        }

        static Transform Get(Dictionary<string, Transform> b, string n) => b.TryGetValue(n, out var t) ? t : null;

        static Limb MakeLimb(Dictionary<string, Transform> b, string n, float side)
        {
            if (!b.TryGetValue(n, out var root) || !b.TryGetValue(n + ".001", out var up) || !b.TryGetValue(n + ".002", out var lo) ||
                !b.TryGetValue(n + ".003", out var end) || !b.TryGetValue(n + ".003_end", out var tip)) return null;
            return new Limb { root = root, upper = up, lower = lo, end = end, tip = tip, side = side };
        }

        // ------------------------------------------------------------------ first person arms

        static readonly HashSet<string> ArmBones = new()
        {
            "Arm L.001", "Arm L.002", "Arm L.003", "Arm L.003_end",
            "Arm R.001", "Arm R.002", "Arm R.003", "Arm R.003_end",
        };
        static readonly Dictionary<Mesh, Mesh> ArmMeshCache = new();

        void BuildFirstPersonArms()
        {
            foreach (var smr in _model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                _bodies.Add(smr);
                if (_arms != null) continue;
                var mesh = smr.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                var armMesh = GetArmMesh(mesh, smr.bones);
                if (armMesh == null) continue;
                var go = new GameObject("FP_Arms");
                go.layer = gameObject.layer;
                go.transform.SetParent(smr.transform.parent, false);
                go.transform.localPosition = smr.transform.localPosition;
                go.transform.localRotation = smr.transform.localRotation;
                go.transform.localScale = smr.transform.localScale;
                _arms = go.AddComponent<SkinnedMeshRenderer>();
                _arms.sharedMesh = armMesh;
                _arms.bones = smr.bones;
                _arms.rootBone = smr.rootBone;
                _arms.sharedMaterials = smr.sharedMaterials;
                _arms.updateWhenOffscreen = true;
                _arms.shadowCastingMode = ShadowCastingMode.Off;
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
            if (_arms != null) _arms.enabled = fp;
        }

        static Mesh GetArmMesh(Mesh src, Transform[] bones)
        {
            if (ArmMeshCache.TryGetValue(src, out var cached) && cached != null) return cached;
            var armIndex = new bool[bones.Length];
            bool any = false;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && ArmBones.Contains(bones[i].name)) { armIndex[i] = true; any = true; }
            if (!any) return null;
            var weights = src.boneWeights;
            if (weights == null || weights.Length != src.vertexCount) return null;
            var isArm = new bool[weights.Length];
            for (int v = 0; v < weights.Length; v++)
            {
                var w = weights[v];
                float a = 0f;
                if (w.boneIndex0 < armIndex.Length && armIndex[w.boneIndex0]) a += w.weight0;
                if (w.boneIndex1 < armIndex.Length && armIndex[w.boneIndex1]) a += w.weight1;
                if (w.boneIndex2 < armIndex.Length && armIndex[w.boneIndex2]) a += w.weight2;
                if (w.boneIndex3 < armIndex.Length && armIndex[w.boneIndex3]) a += w.weight3;
                isArm[v] = a >= 0.5f;
            }
            var mesh = Instantiate(src);
            mesh.name = src.name + "_Arms";
            for (int s = 0; s < src.subMeshCount; s++)
            {
                var tris = src.GetTriangles(s);
                var kept = new List<int>(tris.Length / 4);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                    if (isArm[tris[t]] && isArm[tris[t + 1]] && isArm[tris[t + 2]])
                    {
                        kept.Add(tris[t]); kept.Add(tris[t + 1]); kept.Add(tris[t + 2]);
                    }
                mesh.SetTriangles(kept, s);
            }
            ArmMeshCache[src] = mesh;
            return mesh;
        }

        // ------------------------------------------------------------------ pose

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            var mode = _p.Mode;
            transform.rotation = Quaternion.Euler(0, _p.BodyYaw, 0);
            Quaternion view = _p.ViewRotation;
            if (!_ok)
            {
                EyePosition = transform.position + Vector3.up * _eyeHeight;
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
            _handW = Mathf.Lerp(_handW, _p.HandWeight, 1f - Mathf.Exp(-20f * dt));

            // ---- reset to bind pose ----
            foreach (var (bt, br, bp) in _bind) { bt.localRotation = br; bt.localPosition = bp; }
            _model.localRotation = Quaternion.identity;

            Quaternion frame = _model.rotation;
            Vector3 origin = _model.position;
            Vector3 fUp = frame * Vector3.up, fFwd = frame * Vector3.forward, fRight = frame * Vector3.right;

            // ---- gait ----
            if (grounded)
            {
                float cycle = Mathf.Clamp(1.3f + speed * 0.11f, 1.3f, 3.6f);
                _phase += Mathf.PI * 2f * speed * dt / cycle;
            }
            else if (hanging) _phase += Mathf.PI * 2f * Mathf.Abs(lv.x) * dt / 1.2f; // little kicks while shimmying
            _phase = Mathf.Repeat(_phase, Mathf.PI * 2f);
            float bob = (Mathf.Cos(_phase * 2f) * 0.5f - 0.5f) * 0.05f * _moveW;

            // ---- hips & spine ----
            _rigRoot.position += fUp * bob;
            float lean = Mathf.Clamp(lv.z * 0.9f, -6f, 10f) * _moveW + _airW * 6f + _pushW * 16f + _hangW * 4f;
            _pelvis.rotation = Quaternion.AngleAxis(lean, fRight) * _pelvis.rotation;

            // head follows the view (including turning around while hanging)
            float yawDelta = Mathf.Clamp(Mathf.DeltaAngle(_p.BodyYaw, _p.ViewYaw), -85f, 85f);
            float p = Mathf.Clamp(_p.ViewPitch, -85f, 85f);
            _chest.rotation = Quaternion.AngleAxis(yawDelta * 0.25f, fUp) * Quaternion.AngleAxis(p * 0.3f - lean * 0.3f, fRight) * _chest.rotation;
            Vector3 headRight = Quaternion.AngleAxis(yawDelta, fUp) * fRight;
            _head.rotation = Quaternion.AngleAxis(p * 0.6f - lean * 0.6f, headRight) * Quaternion.AngleAxis(yawDelta * 0.75f, fUp) * _head.rotation;

            // ---- eyes ----
            EyePosition = origin + fUp * _eyeHeight + (view * Vector3.forward) * 0.07f;

            // ---- arms ----
            PoseArms(dt, view, fRight, fUp, fFwd, mode);

            // ---- legs ----
            SolveLeg(_legL, ref _footL, 0f, dt, origin, frame, moveDir, speed, grounded);
            SolveLeg(_legR, ref _footR, Mathf.PI, dt, origin, frame, moveDir, speed, grounded);
        }

        void PoseArms(float dt, Quaternion view, Vector3 fRight, Vector3 fUp, Vector3 fFwd, HumanMode mode)
        {
            // relaxed "ready" pose in front of the camera, so you always see your hands.
            // It lags behind fast mouse moves a little (sway) and bobs with the walk.
            float yawD = Mathf.DeltaAngle(_lastViewYaw, _p.ViewYaw);
            float pitchD = _p.ViewPitch - _lastViewPitch;
            _lastViewYaw = _p.ViewYaw;
            _lastViewPitch = _p.ViewPitch;
            Quaternion target = Quaternion.Euler(Mathf.Clamp(pitchD * 0.6f, -6f, 6f), Mathf.Clamp(-yawD * 0.6f, -6f, 6f), 0);
            _sway = Quaternion.Slerp(_sway, target, 1f - Mathf.Exp(-10f * dt));
            _sway = Quaternion.Slerp(_sway, Quaternion.identity, 1f - Mathf.Exp(-6f * dt));

            float readyPitch = Mathf.Clamp(_p.ViewPitch, -maxReadyPitch, maxReadyPitch);
            Quaternion readyRot = Quaternion.Euler(readyPitch, _p.ViewYaw, 0) * _sway;
            Vector3 eyeBase = _model.position + fUp * _eyeHeight;
            float walk = _moveW;

            Vector3 n = _p.WallNormal.sqrMagnitude > 0.1f ? _p.WallNormal.normalized : -fFwd;
            bool ledge = mode == HumanMode.Hang || mode == HumanMode.Climb || (_hangW > 0.5f && _handW > 0.01f);

            for (int i = 0; i < 2; i++)
            {
                var arm = i == 0 ? _armL : _armR;
                float side = arm.side;
                float swing = Mathf.Sin(_phase + (side > 0 ? 0f : Mathf.PI));
                Vector3 off = new(readyHand.x * side, readyHand.y + Mathf.Abs(swing) * 0.015f * walk + _airW * 0.06f,
                    readyHand.z + swing * 0.03f * walk);
                Vector3 readyPalm = eyeBase + readyRot * off;
                Vector3 readyDir = (readyRot * new Vector3(-0.15f * side, 0.15f, 1f)).normalized;

                Vector3 contact = side < 0 ? _p.HandL : _p.HandR;
                Vector3 contactDir = ledge
                    ? (-n * 0.7f + Vector3.down * 0.9f).normalized       // fingers curl over the lip
                    : (Vector3.up * 0.9f - n * 0.1f - Vector3.Cross(Vector3.up, -n) * (0.15f * side)).normalized; // palms up the face, fingers in a little

                float w = _handW;
                Vector3 palm = Vector3.Lerp(readyPalm, contact, w);
                Vector3 dir = Vector3.Slerp(readyDir, contactDir, w).normalized;

                Vector3 poleReady = arm.upper.position - fUp * 0.6f + fRight * (side * 0.45f) - fFwd * 0.15f;
                // hanging: elbows out to the sides. pushing: elbows down and tucked, so the upper arms
                // don't swing out and back past the camera
                Vector3 poleContact = ledge
                    ? arm.upper.position + fRight * (side * 0.6f) - fUp * 0.15f + n * 0.35f
                    : arm.upper.position - fUp * 0.8f + fRight * (side * 0.2f) + fFwd * 0.1f;
                Vector3 pole = Vector3.Lerp(poleReady, poleContact, w);

                // shoulders shrug up to reach a ledge; stay put for pushing
                SolveArm(arm, palm - dir * palmDistance, dir, pole, Mathf.Lerp(0.15f, ledge ? 0.45f : 0.12f, w));
            }
        }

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
            Vector3 g = new Vector3(side * stanceWidth, groundY, side * -0.03f) + Vector3.back * (0.18f * _pushW);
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
