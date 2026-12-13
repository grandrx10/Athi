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
        [Tooltip("How far up/down (degrees) the carried item follows your view; past this it stays put.")]
        public float maxReadyPitch = 70f;

        [Header("Gait")]
        public float groundY = -0.92f;
        [Tooltip("How far below the root (hips) the soles of the feet are.")]
        public float soleBelowHips = 0.945f;
        public float stanceWidth = 0.13f;
        public float maxStride = 0.42f;
        public float stepHeight = 0.12f;

        [Header("Arm swing (degrees)")]
        public float walkSwing = 22f;
        public float runSwing = 42f;
        [Tooltip("Main character: turn on if the palms face away from what the hands touch.")]
        public bool flipPalms;
        [Tooltip("How quickly the gait follows a change of walking direction (higher = snappier).")]
        public float gaitBlend = 7f;
        [Tooltip("Extra forward lean (degrees) when running.")]
        public float runLean;

        [Header("Crouch")]
        [Tooltip("Crouch-walk stride per m/s of speed (longer, lower steps than walking).")]
        public float crouchStride = 0.105f;
        [Tooltip("How quickly the kneel (crouched and still: right knee down) blends in and out.")]
        public float kneelBlend = 6f;

        [Header("Hair (any extra bones under the head)")]
        [Tooltip("How strongly hair springs back to its rest pose (per 60 Hz frame).")]
        [Range(0f, 1f)] public float hairStiffness = 0.12f;
        [Tooltip("How much of its swing hair loses per 60 Hz frame.")]
        [Range(0f, 1f)] public float hairDamping = 0.18f;
        public float hairGravity = 3f;
        [Tooltip("Hair stays out of a sphere this big (fraction of the head's length) around the middle of the head.")]
        public float hairHeadRadius = 0.42f;

        [Header("First person camera")]
        [Tooltip("No head bob: the eye pivots about the neck with the mouse but doesn't bounce with the steps.")]
        public bool classicCamera = true;
        [Tooltip("How far in front of the head the eye sits looking straight ahead.")]
        public float eyeForward = 0.08f;
        [Tooltip("Extra forward slide when looking straight down (so you look over your chest, not into it).")]
        public float eyeForwardDown = 0.1f;
        [Tooltip("Pushing: how much further back the eye sits, so the straight arms and the block are in view.")]
        public float pushEyeBack = 0.12f;
        [Tooltip("Rigs with a head tip bone: how far from the head bone to the top of the head the eyes are (0..1).")]
        [Range(0f, 1f)] public float eyeAlongHead = 0.45f;

        /// <summary>Which version of the editor's main character setup built this prefab's model.</summary>
        [HideInInspector] public int modelSetupVersion;

        public Vector3 EyePosition { get; private set; }
        /// <summary>Right palm after posing (for held items / guns).</summary>
        public Vector3 RightPalm { get; private set; }
        public Vector3 RightHandDir { get; private set; } = Vector3.forward;
        /// <summary>Rotation of a carried item: follows the view (pitch, yaw and the sway), like the hand holding it.</summary>
        public Quaternion HeldRotation { get; private set; } = Quaternion.identity;

        Biped _p;
        Transform _model, _rigRoot, _pelvis, _chest, _head;
        Limb _armL, _armR, _legL, _legR;
        readonly List<(Transform t, Quaternion r, Vector3 p)> _bind = new();
        float _eyeHeight = 0.865f;
        // eye above the head bone (the neck pivot): the eye swings about it as you look up and down
        float _eyeUp = 0.12f;
        bool _ok;

        class HairBone { public Transform t; public Vector3 tipLocal, p, pp; public float len; public bool live; }
        readonly List<HairBone> _hair = new();
        Vector3 _hairCenterLocal;
        float _hairRadius;

        float _kneelW;
        // pushing: how far the body stands back from its root so the arms reach the block straight
        float _pushShift;
        Vector3 _raisedKnee;

        readonly List<SkinnedMeshRenderer> _fpBodies = new();
        readonly List<SkinnedMeshRenderer> _bodies = new();
        bool _firstPerson;

        float _phase, _moveW, _airW, _hangW, _pushW, _climbW, _handW, _crouchW, _carryW, _rifleW, _runW;
        Vector3 _footL, _footR;
        Quaternion _sway = Quaternion.identity;
        float _lastViewYaw, _lastViewPitch;

        class Limb
        {
            public Transform root, upper, lower, end, tip; public float side, a, b; public Vector3 palm;
            /// <summary>Finger chains (knuckle first), thumb excluded: curled toward the palm.</summary>
            public readonly List<Transform[]> fingers = new();
        }

        // smoothed movement, so changing direction blends instead of snapping the gait
        Vector3 _lvS, _moveDirS = Vector3.forward;
        float _gaitS = 1f;
        // the main character's hands are rolled so the palms face the right way (fellas' block hands don't need it)
        bool _rollHands;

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
            Transform headTip = null;
            // the fellas rig root may have picked up a suffix in the editor ("both rig (1)")
            string fellasRoot = null;
            foreach (var n in b.Keys)
                if (n.StartsWith("both rig")) { fellasRoot = n; break; }
            if (fellasRoot != null)
            {
                // Gunbound "fellas" rig
                _rigRoot = Get(b, fellasRoot);
                _pelvis = Get(b, "Bone");
                _chest = Get(b, "Bone.003");
                _head = Get(b, "Bone.001");
                _armL = MakeLimb(b, "Arm L", ".001", ".002", ".003", ".003_end", -1);
                _armR = MakeLimb(b, "Arm R", ".001", ".002", ".003", ".003_end", 1);
                _legL = MakeLimb(b, "Leg L", ".001", ".002", ".003", ".003_end", -1);
                _legR = MakeLimb(b, "Leg R", ".001", ".002", ".003", ".003_end", 1);
            }
            else
            {
                // Blender "Main Rig" (pelvis / spine_0x / left_shoulder ...): the main character
                _pelvis = Get(b, "pelvis");
                _rigRoot = _pelvis != null ? _pelvis.parent : null;
                _chest = Get(b, "spine_04") ?? Get(b, "spine_03");
                _head = Get(b, "head");
                headTip = Get(b, "head.001_end") ?? Get(b, "head.001");
                _armL = MakeLimb(b, "left_clavicle", "left_shoulder", "left_elbow", "left_wrist", "left_middle_01", -1);
                _armR = MakeLimb(b, "right_clavicle", "right_shoulder", "right_elbow", "right_wrist", "right_middle_01", 1);
                _legL = MakeLimb(b, "left_hip", "left_hip", "left_knee", "left_ankle", "left_ball", -1);
                _legR = MakeLimb(b, "right_hip", "right_hip", "right_knee", "right_ankle", "right_ball", 1);
                _rollHands = true;
            }
            // which side a limb is on comes from where it actually is (imported rigs can be mirrored)
            SortSides(model, ref _armL, ref _armR);
            SortSides(model, ref _legL, ref _legR);
            // palm normal in the hand bone's space. With finger bones it comes from the hand itself (the palm side of
            // the plane through the fingers, by which side the index is on), so it doesn't depend on the rest pose;
            // without, from the rest (T-)pose, where the palms face down
            foreach (var arm in new[] { _armL, _armR })
            {
                if (arm == null) continue;
                FindFingers(arm);
                Vector3 hd = (arm.tip.position - arm.end.position).normalized;
                Vector3 palmW = Vector3.zero;
                Transform index = FindUnder(arm.end, "index"), pinky = FindUnder(arm.end, "pinky");
                if (index != null && pinky != null)
                    palmW = Vector3.Cross(hd, index.position - pinky.position) * arm.side;
                if (palmW.sqrMagnitude < 1e-8f)
                {
                    palmW = Vector3.ProjectOnPlane(-model.up, hd);
                    if (palmW.sqrMagnitude < 1e-6f) palmW = Vector3.ProjectOnPlane(-model.forward, hd);
                }
                arm.palm = Quaternion.Inverse(arm.end.rotation) * palmW.normalized * (flipPalms ? -1f : 1f);
            }
            foreach (var t in model.GetComponentsInChildren<Transform>(true)) _bind.Add((t, t.localRotation, t.localPosition));
            if (_head)
            {
                Vector3 eye = headTip != null
                    ? Vector3.Lerp(_head.position, headTip.position, eyeAlongHead)
                    : _head.position + _head.rotation * Vector3.up * 0.15f;
                _eyeHeight = Vector3.Dot(eye - model.position, model.up);
                _eyeUp = Mathf.Max(0.02f, Vector3.Dot(eye - _head.position, model.up));
                FindHair(headTip);
            }
            _ok = _rigRoot && _pelvis && _chest && _head && _armL != null && _armR != null && _legL != null && _legR != null;
            if (!_ok) Debug.LogWarning("[Athi] Player rig bones not found; the body won't animate.");

            BuildFirstPersonBody();
            SetFirstPerson(false);
            EyePosition = transform.position + Vector3.up * _eyeHeight;
        }

        static Transform Get(Dictionary<string, Transform> b, string n) => b.TryGetValue(n, out var t) ? t : null;

        static Limb MakeLimb(Dictionary<string, Transform> b, string n, string upper, string lower, string end, string tip, float side)
        {
            // names starting with '.' are suffixes of the root's name (fellas: "Arm L" + ".001")
            string Full(string s) => s.StartsWith(".") ? n + s : s;
            if (!b.TryGetValue(n, out var root) || !b.TryGetValue(Full(upper), out var up) || !b.TryGetValue(Full(lower), out var lo) ||
                !b.TryGetValue(Full(end), out var e) || !b.TryGetValue(Full(tip), out var t)) return null;
            return new Limb
            {
                root = root, upper = up, lower = lo, end = e, tip = t, side = side,
                a = Vector3.Distance(up.position, lo.position), b = Vector3.Distance(lo.position, e.position),
            };
        }

        /// <summary>Makes sure "left" is the limb on the model's -x side and "right" the one on +x.</summary>
        static void SortSides(Transform model, ref Limb left, ref Limb right)
        {
            if (left == null || right == null) return;
            Vector3 r = model.right;
            if (Vector3.Dot(left.upper.position - right.upper.position, r) > 0f) (left, right) = (right, left);
            left.side = -1f;
            right.side = 1f;
        }

        static Transform FindUnder(Transform root, string part)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t != root && t.name.IndexOf(part, System.StringComparison.OrdinalIgnoreCase) >= 0) return t;
            return null;
        }

        static void FindFingers(Limb arm)
        {
            foreach (var name in new[] { "index", "middle", "ring", "pinky" })
            {
                var k = FindUnder(arm.end, name);
                if (k == null) continue;
                var chain = new List<Transform>();
                // knuckle, middle and tip joints (the "_end" leaf only marks where the finger ends)
                for (var t = k; t != null && !t.name.EndsWith("_end") && chain.Count < 3; t = t.childCount > 0 ? t.GetChild(0) : null)
                    chain.Add(t);
                if (chain.Count > 0) arm.fingers.Add(chain.ToArray());
            }
        }

        static readonly string[] NotHair = { "eye", "jaw", "teeth", "tongue", "brow", "lip", "ear" };

        /// <summary>
        /// Every bone under the head that isn't the head's own tip (or a face bone) is treated as hair and
        /// springs: it trails behind as the head moves, sags with gravity and stays out of the head.
        /// </summary>
        void FindHair(Transform headTip)
        {
            _hair.Clear();
            Vector3 top = headTip != null ? headTip.position : _head.position + _model.up * 0.2f;
            _hairCenterLocal = _head.InverseTransformPoint(Vector3.Lerp(_head.position, top, 0.5f));
            _hairRadius = Vector3.Distance(_head.position, top) * hairHeadRadius;
            foreach (var t in _head.GetComponentsInChildren<Transform>(true))
            {
                if (t == _head || t.GetComponent<Renderer>() != null) continue;
                if (headTip != null && (t == headTip || t.IsChildOf(headTip) || headTip.IsChildOf(t))) continue;
                string n = t.name.ToLowerInvariant();
                if (n == _head.name.ToLowerInvariant() + "_end") continue;
                bool face = false;
                foreach (var f in NotHair) face |= n.Contains(f);
                if (face) continue;
                Transform tip = null;
                for (int i = 0; i < t.childCount && tip == null; i++)
                    if (t.GetChild(i).GetComponent<Renderer>() == null) tip = t.GetChild(i);
                if (tip == null) continue;
                float len = Vector3.Distance(t.position, tip.position);
                if (len < 1e-4f) continue;
                _hair.Add(new HairBone { t = t, tipLocal = tip.localPosition, len = len });
            }
            if (_hair.Count > 0) Debug.Log($"[Athi] {name}: {_hair.Count} hair bones spring.");
        }

        void UpdateHair(float dt)
        {
            if (_hair.Count == 0 || dt <= 0f) return;
            Vector3 c = _head.TransformPoint(_hairCenterLocal);
            Vector3 g = Vector3.down * (hairGravity * dt * dt);
            float f = dt * 60f;
            float pull = 1f - Mathf.Pow(1f - hairStiffness, f);
            float keep = Mathf.Pow(1f - hairDamping, f);
            foreach (var h in _hair)
            {
                // parents earlier in the list are already simulated, so this is where the bone sits right now
                Vector3 root = h.t.position;
                Vector3 rest = h.t.TransformPoint(h.tipLocal);
                if (!h.live || (h.p - rest).sqrMagnitude > 1f) { h.p = h.pp = rest; h.live = true; continue; }
                Vector3 v = (h.p - h.pp) * keep;
                h.pp = h.p;
                h.p += v + g;
                h.p += (rest - h.p) * pull;
                Vector3 dc = h.p - c;
                if (dc.sqrMagnitude < _hairRadius * _hairRadius && dc.sqrMagnitude > 1e-10f) h.p = c + dc.normalized * _hairRadius;
                Vector3 seg = h.p - root;
                if (seg.sqrMagnitude < 1e-10f) continue;
                h.p = root + seg.normalized * h.len;
                h.t.rotation = Quaternion.FromToRotation(rest - root, h.p - root) * h.t.rotation;
            }
        }

        /// <summary>Curls the fingers toward the palm, more at the middle joints.</summary>
        static void CurlFingers(Limb arm, float degrees)
        {
            if (arm.fingers.Count == 0 || Mathf.Abs(degrees) < 0.01f) return;
            Vector3 hd = arm.tip.position - arm.end.position;
            Vector3 axis = Vector3.Cross(hd, arm.end.rotation * arm.palm);
            if (axis.sqrMagnitude < 1e-10f) return;
            axis.Normalize();
            foreach (var chain in arm.fingers)
                for (int j = 0; j < chain.Length; j++)
                    chain[j].rotation = Quaternion.AngleAxis(degrees * (j == 1 ? 1.2f : j == 2 ? 0.8f : 1f), axis) * chain[j].rotation;
        }

        // ------------------------------------------------------------------ first person body (everything but the head)

        static readonly Dictionary<Mesh, Mesh> HeadlessCache = new();

        void BuildFirstPersonBody()
        {
            var headBones = new HashSet<Transform>();
            if (_head != null) foreach (var t in _head.GetComponentsInChildren<Transform>(true)) headBones.Add(t);
            // every skinned part (body, hair, face...) gets a first person copy without what's skinned to the head;
            // parts that are all head (hair, eyes) get none and only cast their shadow
            foreach (var smr in _model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.name.StartsWith("FP_")) continue;
                _bodies.Add(smr);
                if (headBones.Count == 0) continue;
                var mesh = smr.sharedMesh;
                if (mesh == null || !mesh.isReadable || smr.sharedMaterials.Length == 0) continue;
                var headless = GetHeadlessMesh(mesh, smr.bones, headBones);
                if (headless == null) continue;
                var go = new GameObject("FP_" + smr.name);
                go.layer = gameObject.layer;
                go.transform.SetParent(smr.transform.parent, false);
                go.transform.localPosition = smr.transform.localPosition;
                go.transform.localRotation = smr.transform.localRotation;
                go.transform.localScale = smr.transform.localScale;
                var fp = go.AddComponent<SkinnedMeshRenderer>();
                fp.sharedMesh = headless;
                fp.bones = smr.bones;
                fp.rootBone = smr.rootBone;
                fp.sharedMaterials = smr.sharedMaterials;
                fp.updateWhenOffscreen = true;
                fp.shadowCastingMode = ShadowCastingMode.Off;
                _fpBodies.Add(fp);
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
            foreach (var b in _fpBodies) b.enabled = fp;
        }

        /// <summary>
        /// The mesh without the triangles skinned to the head (and the top of the neck): the mesh itself when none
        /// are, null when all of it is.
        /// </summary>
        static Mesh GetHeadlessMesh(Mesh src, Transform[] bones, HashSet<Transform> headBones)
        {
            if (HeadlessCache.TryGetValue(src, out var cached)) return cached;
            var isHeadBone = new bool[bones.Length];
            bool any = false;
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && headBones.Contains(bones[i])) { isHeadBone[i] = true; any = true; }
            if (!any) return HeadlessCache[src] = src;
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
            bool anyBody = false;
            for (int v = 0; v < isHead.Length && !anyBody; v++) anyBody = !isHead[v];
            if (!anyBody) return HeadlessCache[src] = null; // all head (hair, eyes...)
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
            // blend the walking direction (forward -> backward passes through a short stride, no snap)
            float gb = 1f - Mathf.Exp(-gaitBlend * dt);
            _lvS = Vector3.Lerp(_lvS, lv, gb);
            if (speed > 0.1f)
            {
                _moveDirS = Vector3.Lerp(_moveDirS, lv / speed, gb);
                _gaitS = Mathf.Lerp(_gaitS, lv.z < -0.3f * speed ? -1f : 1f, gb);
            }
            Vector3 moveDir = _moveDirS;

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
            // crouched and still: down on one knee
            float kneel = grounded && mode != HumanMode.Push ? _crouchW * (1f - Mathf.Clamp01((speed - 0.15f) / 0.5f)) : 0f;
            _kneelW = Mathf.Lerp(_kneelW, kneel, 1f - Mathf.Exp(-kneelBlend * dt));

            // ---- reset to bind pose ----
            foreach (var (bt, br, bp) in _bind) { bt.localRotation = br; bt.localPosition = bp; }
            _model.localRotation = Quaternion.identity;

            Quaternion frame = _model.rotation;
            Vector3 origin = _model.position;
            Vector3 fUp = frame * Vector3.up, fFwd = frame * Vector3.forward, fRight = frame * Vector3.right;

            // ---- gait ----
            if (grounded)
            {
                // distance per full cycle (two steps); crouch-walking takes long, low steps (2π × stride: no foot slide)
                float cycle = Mathf.Lerp(Mathf.Clamp(1.3f + speed * 0.11f, 1.3f, 3.6f),
                    Mathf.Max(0.9f, Mathf.PI * 2f * Mathf.Min(speed * crouchStride, 0.32f)), _crouchW);
                _phase += Mathf.PI * 2f * speed * dt / cycle;
            }
            else if (hanging) _phase += Mathf.PI * 2f * Mathf.Abs(lv.x) * dt / 1.2f; // little kicks while shimmying
            _phase = Mathf.Repeat(_phase, Mathf.PI * 2f);
            float bob = (Mathf.Cos(_phase * 2f) * 0.5f - 0.5f) * Mathf.Lerp(0.05f, 0.07f, _runW) * _moveW;
            float drop = HumanPlayer.CrouchDrop * _crouchW;

            // ---- hips & spine ----
            _rigRoot.position += fUp * (bob - drop);
            // crouch-walking leans well forward; kneeling sits up straighter
            float lean = Mathf.Clamp(_lvS.z * 0.9f, -6f, 10f) * _moveW + _runW * (4f + runLean) + _airW * 6f + _pushW * 16f + _hangW * 4f
                         + _crouchW * Mathf.Lerp(18f, 6f, _kneelW);
            _pelvis.rotation = Quaternion.AngleAxis(lean, fRight) * _pelvis.rotation;
            // shoulders counter-rotate against the hips a little while walking
            float twist = Mathf.Sin(_phase) * 6f * _moveW * _gaitS;

            // head follows the view (including turning around while hanging)
            float yawDelta = Mathf.Clamp(Mathf.DeltaAngle(_p.BodyYaw, _p.ViewYaw), -85f, 85f);
            float p = Mathf.Clamp(_p.ViewPitch, -85f, 85f);
            _chest.rotation = Quaternion.AngleAxis(yawDelta * 0.25f + twist, fUp) * Quaternion.AngleAxis(p * 0.3f - lean * 0.3f, fRight) * _chest.rotation;
            Vector3 headRight = Quaternion.AngleAxis(yawDelta, fUp) * fRight;
            _head.rotation = Quaternion.AngleAxis(p * 0.6f - lean * 0.6f, headRight) * Quaternion.AngleAxis(yawDelta * 0.75f - twist, fUp) * _head.rotation;

            // ---- pushing: stand back until the arms are straight (feet go back too: leaning into the block) ----
            PushShift(dt, fFwd);

            // ---- eyes: they swing about the neck with the view, like a real head. Looking down carries them forward,
            // in front of the neck and over the chest, and they follow the body's lean (crouching, climbing...), so the
            // camera never ends up behind the neck looking at where the head was cut out ----
            Vector3 viewFlat = view * Vector3.forward;
            viewFlat.y = 0;
            viewFlat = viewFlat.sqrMagnitude > 1e-4f ? viewFlat.normalized : fFwd;
            float down = Mathf.Clamp01(_p.ViewPitch / 80f);
            Vector3 neck = _head.position - fUp * (bob * (classicCamera ? 1f : 0.5f));
            EyePosition = neck + view * new Vector3(0f, _eyeUp, eyeForward) + viewFlat * (eyeForwardDown * down * down * (1f - _hangW));
            EyePosition -= viewFlat * (pushEyeBack * _pushW);

            UpdateHair(dt);

            // ---- legs (first: a kneeling hand rests on the raised knee) ----
            SolveLeg(_legL, ref _footL, 0f, dt, origin, frame, moveDir, speed, grounded);
            SolveLeg(_legR, ref _footR, Mathf.PI, dt, origin, frame, moveDir, speed, grounded);

            // ---- arms ----
            PoseArms(dt, view, fRight, fUp, fFwd, mode, moveDir);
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
            // a carried item tilts with the view; during a throw it also rolls forward with the swing
            float throwTilt = _p.ThrowT > 0f ? Mathf.Sin((1f - _p.ThrowT) * Mathf.PI) * 50f : 0f;
            HeldRotation = readyRot * Quaternion.Euler(-10f + throwTilt, 0f, 8f);
            Quaternion aimRot = Quaternion.Euler(Mathf.Clamp(_p.ViewPitch, -70f, 70f), _p.ViewYaw, 0);
            Vector3 eyeBase = _model.position + fUp * (_eyeHeight - HumanPlayer.CrouchDrop * _crouchW);

            Vector3 n = _p.WallNormal.sqrMagnitude > 0.1f ? _p.WallNormal.normalized : -fFwd;
            bool ledge = mode == HumanMode.Hang || mode == HumanMode.Climb || (_hangW > 0.5f && _handW > 0.01f);
            // walking backwards: the arms still swing against the legs (blended, so it doesn't flip in one frame)
            float gaitSign = _gaitS;

            for (int i = 0; i < 2; i++)
            {
                var arm = i == 0 ? _armL : _armR;
                float side = arm.side;
                Vector3 shoulder = arm.upper.position;

                // ---- free: swing at the sides, opposite to the leg on the same side ----
                float legFwd = Mathf.Sin(_phase + (side > 0 ? Mathf.PI : 0f)); // +1 = that side's foot is forward
                float amp = Mathf.Lerp(walkSwing, runSwing, _runW) * _moveW;
                float swing = -legFwd * gaitSign * amp + _crouchW * 12f;
                // running: elbows bent near 90° and the hands pump up in front of the chest on the forward swing
                float elbow = Mathf.Lerp(10f, 70f, _runW) + Mathf.Max(0f, swing) * Mathf.Lerp(0.3f, 0.6f, _runW) + _crouchW * 20f;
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
                Vector3 palmN = -side * fRight; // palms face the thighs
                float curl = Mathf.Lerp(12f, 40f, _runW); // relaxed hands; loose fists when running

                // ---- kneeling: left hand rests on the raised knee ----
                float kw = side < 0 ? _kneelW * (1f - _rifleW) : 0f;
                if (kw > 0.001f)
                {
                    Vector3 kneePalm = _raisedKnee + fUp * 0.06f + fFwd * 0.02f;
                    Vector3 kneeDir = (fFwd * 0.75f - fUp * 0.55f + fRight * 0.1f).normalized;
                    Vector3 kneePole = shoulder + fRight * (side * 0.35f) - fUp * 0.3f - fFwd * 0.1f;
                    palm = Vector3.Lerp(palm, kneePalm, kw);
                    dir = Vector3.Slerp(dir, kneeDir, kw).normalized;
                    pole = Vector3.Lerp(pole, kneePole, kw);
                    palmN = Vector3.Slerp(palmN, -fUp, kw);
                    curl = Mathf.Lerp(curl, 30f, kw); // fingers draped over the knee
                }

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
                    // held in front of the camera (the real eye, which swings about the neck), so it stays at the
                    // same spot on screen wherever you look; pulled in toward the eye where the arm can't reach
                    Vector3 carryDir = (readyRot * new Vector3(-0.15f, 0.15f, 1f)).normalized;
                    Vector3 carryPalm = EyePosition + readyRot * off;
                    float armReach = (arm.a + arm.b) * 0.96f;
                    for (int it = 0; it < 6 && (carryPalm - carryDir * palmDistance - shoulder).magnitude > armReach; it++)
                    {
                        off.z = Mathf.Max(0.12f, off.z * 0.88f);
                        off.x *= 0.92f;
                        carryPalm = EyePosition + readyRot * off;
                    }
                    // elbow hangs below the arm, turning with the view (half the pitch, so it doesn't swing behind you)
                    Quaternion elbowRot = Quaternion.Euler(readyPitch * 0.5f, _p.ViewYaw, 0);
                    Vector3 carryPole = shoulder + elbowRot * new Vector3(0.45f, -0.6f, -0.15f);
                    palm = Vector3.Lerp(palm, carryPalm, _carryW);
                    dir = Vector3.Slerp(dir, carryDir, _carryW).normalized;
                    pole = Vector3.Lerp(pole, carryPole, _carryW);
                    palmN = Vector3.Slerp(palmN, readyRot * new Vector3(-1f, 0.2f, 0f).normalized, _carryW); // wrapped round the can
                    curl = Mathf.Lerp(curl, 55f, _carryW);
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
                    palmN = Vector3.Slerp(palmN, side > 0 ? aimRot * Vector3.left : aimRot * Vector3.up, _rifleW); // grip / under the barrel
                    curl = Mathf.Lerp(curl, 50f, _rifleW);
                }

                // ---- hands on a ledge / block face ----
                float w = _handW;
                if (w > 0.001f)
                {
                    Vector3 contact = side < 0 ? _p.HandL : _p.HandR;
                    // ledge: the hand lies flat on top of the lip, fingers pointing over it (away from you), angled in
                    // a little, the wrist bent at the edge with the forearm down the wall. (Fingers pointing down the
                    // wall left "palm down" undefined, so the hands rolled edge-on.)
                    Vector3 wallRight = Vector3.Cross(Vector3.up, -n);
                    Vector3 contactDir = ledge
                        ? (-n * 0.9f + Vector3.down * 0.2f - wallRight * (0.25f * side)).normalized
                        : (Vector3.up * 0.9f - n * 0.1f - wallRight * (0.15f * side)).normalized; // palms up the face, fingers in a little
                    // hanging: elbows out to the sides. pushing: elbows down and tucked, so the upper arms
                    // don't swing out and back past the camera
                    Vector3 poleContact = ledge
                        ? shoulder + fRight * (side * 0.6f) - fUp * 0.15f + n * 0.35f
                        : shoulder - fUp * 0.8f + fRight * (side * 0.2f) + fFwd * 0.1f;
                    palm = Vector3.Lerp(palm, contact, w);
                    dir = Vector3.Slerp(dir, contactDir, w).normalized;
                    pole = Vector3.Lerp(pole, poleContact, w);
                    // palms flat on the block face / down on top of the ledge
                    palmN = Vector3.Slerp(palmN, ledge ? Vector3.down : -n, w);
                    curl = Mathf.Lerp(curl, ledge ? 25f : 6f, w); // fingertips dig in on the lip / flat on a block
                }

                // shoulders shrug up to reach a ledge; stay put otherwise
                float reach = Mathf.Lerp(Mathf.Lerp(0.05f, 0.15f, Mathf.Max(_carryW * (side > 0 ? 1 : 0), _rifleW)), ledge ? 0.45f : 0.12f, w);
                SolveArm(arm, palm - dir * palmDistance, dir, pole, reach);
                if (_rollHands) RollHand(arm, palmN);
                CurlFingers(arm, curl);

                if (side > 0)
                {
                    RightHandDir = dir;
                    RightPalm = arm.end.position + dir * palmDistance;
                }
            }
        }

        static float Smooth(float x) => x * x * (3f - 2f * x);

        /// <summary>
        /// Pushing: moves the body back (along its facing) until both arms reach the hands on the block face fully
        /// straight, and remembers the shift so the feet step back with it.
        /// </summary>
        void PushShift(float dt, Vector3 fFwd)
        {
            float want = 0f;
            float w = _pushW * _handW;
            if (w > 0.001f)
            {
                want = float.MaxValue;
                foreach (var arm in new[] { _armL, _armR })
                {
                    // the wrist sits a palm's length below the contact (fingers point up the face)
                    Vector3 to = (arm.side < 0 ? _p.HandL : _p.HandR) - Vector3.up * palmDistance - arm.upper.position;
                    float reach = (arm.a + arm.b) * 0.97f;
                    float along = Vector3.Dot(to, fFwd);
                    float across = (to - fFwd * along).sqrMagnitude;
                    float straight = Mathf.Sqrt(Mathf.Max(0f, reach * reach - across));
                    // the arm that would over-reach first decides (the other stays a touch bent)
                    want = Mathf.Min(want, straight - along);
                }
                want = Mathf.Clamp(want, 0f, 0.45f);
            }
            _pushShift = Mathf.Lerp(_pushShift, want * w, 1f - Mathf.Exp(-10f * dt));
            if (_pushShift > 1e-4f) _rigRoot.position -= fFwd * _pushShift;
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

        /// <summary>
        /// Twists the hand about its own axis so the palm faces <paramref name="palmN"/>: half of it in the forearm
        /// (the way a real forearm turns), the rest in the wrist, so the skin doesn't wring at the wrist.
        /// </summary>
        static void RollHand(Limb arm, Vector3 palmN)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                Vector3 hd = arm.tip.position - arm.end.position;
                if (hd.sqrMagnitude < 1e-10f) return;
                hd.Normalize();
                Vector3 cur = Vector3.ProjectOnPlane(arm.end.rotation * arm.palm, hd);
                Vector3 want = Vector3.ProjectOnPlane(palmN, hd);
                if (cur.sqrMagnitude < 1e-6f || want.sqrMagnitude < 1e-6f) return;
                float angle = Vector3.SignedAngle(cur, want, hd);
                if (pass == 0)
                {
                    Vector3 fa = (arm.end.position - arm.lower.position).normalized;
                    arm.lower.rotation = Quaternion.AngleAxis(angle * 0.5f, fa) * arm.lower.rotation;
                }
                else arm.end.rotation = Quaternion.AngleAxis(angle, hd) * arm.end.rotation;
            }
        }

        void SolveLeg(Limb leg, ref Vector3 smoothed, float phaseOffset, float dt, Vector3 origin, Quaternion frame,
            Vector3 moveDir, float speed, bool grounded)
        {
            float side = leg.side;
            Vector3 fFwd = frame * Vector3.forward, fUp = frame * Vector3.up, fRight = frame * Vector3.right;

            // ground gait
            float ph = _phase + phaseOffset;
            // crouch-walk: long, deliberate strides with the feet lifted clear (not a shuffle); the moving-scale
            // weight (_moveW) only reaches 1 at 3 m/s, which crouching never does, so it's topped up here
            float moveW = Mathf.Lerp(_moveW, Mathf.Clamp01(speed / 1.2f), _crouchW);
            float stride = Mathf.Clamp(speed * Mathf.Lerp(0.045f, crouchStride, _crouchW), 0f, Mathf.Lerp(maxStride, 0.32f, _crouchW)) * moveW;
            Vector3 g = new Vector3(side * (stanceWidth + 0.05f * _crouchW), groundY, side * -0.03f + 0.04f * _crouchW) + Vector3.back * (0.18f * _pushW + _pushShift);
            g += moveDir * (Mathf.Sin(ph) * stride);
            g.y += Mathf.Max(0f, Mathf.Cos(ph)) * (stepHeight * Mathf.Lerp(1f, 1.4f, _crouchW) * Mathf.Clamp01(stride * 4f) + stride * 0.3f);
            // kneeling: the left (front) foot plants forward, knee up
            if (side < 0) g = Vector3.Lerp(g, new Vector3(side * (stanceWidth + 0.02f), groundY, 0.3f), _kneelW);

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
                // ankle height above the sole (fellas: 0.04)
                float ankle = Mathf.Max(0.02f, groundY + soleBelowHips + 0.015f);
                world = hit.point + fUp * (ankle + Mathf.Max(0, lift));
            }

            float sk = 1f - Mathf.Exp(-30f * dt);
            if (smoothed == Vector3.zero || (smoothed - world).sqrMagnitude > 4f) smoothed = world;
            else smoothed = Vector3.Lerp(smoothed, world, sk);

            Vector3 knee = leg.upper.position + fFwd * 1f + fRight * side * 0.12f;
            Vector3 target = smoothed;
            Vector3 footFwd = Vector3.ProjectOnPlane(fFwd, fUp).normalized;
            Vector3 toes = footFwd * 0.9f - fUp * (0.25f + 0.6f * _hangW * (1 - _climbW));

            // kneeling: the right knee goes down on the floor under the hip, the shin lies back along it and the
            // toes tuck under
            if (side > 0 && _kneelW > 0.001f)
            {
                Vector3 hip = leg.upper.position;
                Vector3 floor = origin + frame * new Vector3(side * 0.12f, -soleBelowHips, 0.05f);
                if (Physics.Raycast(floor + fUp * 0.5f, -fUp, out var fh, 0.9f, Layers.World, QueryTriggerInteraction.Ignore))
                    floor = fh.point;
                Vector3 kneeAt = hip + ((floor + fUp * 0.05f) - hip).normalized * leg.a;
                Vector3 ankle = kneeAt - footFwd * (leg.b * 0.95f);
                ankle += fUp * (0.07f - Vector3.Dot(ankle - floor, fUp));
                target = Vector3.Lerp(target, ankle, _kneelW);
                knee = Vector3.Lerp(knee, kneeAt + footFwd * 0.3f, _kneelW);
                toes = Vector3.Slerp(toes.normalized, (-fUp * 0.85f - footFwd * 0.3f).normalized, _kneelW);
            }

            TwoBone(leg.upper, leg.lower, leg.end, target, knee);
            Aim(leg.end, leg.tip.position, leg.end.position + toes);
            if (side < 0) _raisedKnee = leg.lower.position;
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
