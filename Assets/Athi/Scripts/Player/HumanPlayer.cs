using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    public enum HumanMode : byte { Ground, Air, Hang, Climb, Push }

    /// <summary>
    /// The human player. On the human's machine a HumanMotor simulates it (client authoritative)
    /// and this component streams the state; on the AI's machine the same component smooths the
    /// received state. HumanBody turns the state into a posed Gunbound "fellas" model.
    /// </summary>
    public class HumanPlayer : MonoBehaviour
    {
        public const string Msg = "athi.hum";
        const float SendRate = 30f;

        // ---- shared state (written by the motor locally, by the network remotely) ----
        public HumanMode Mode;
        public float BodyYaw, ViewYaw, ViewPitch;
        public Vector3 Velocity;
        /// <summary>Out of the wall / block face the hands are on (hang, climb, push).</summary>
        public Vector3 WallNormal = Vector3.back;
        public Vector3 HandL, HandR;
        /// <summary>0 = free hands, 1 = hands on HandL/HandR.</summary>
        public float HandWeight;

        public bool IsAuthority { get; private set; }
        public HumanMotor Motor { get; private set; }
        public HumanBody Body { get; private set; }

        public Quaternion ViewRotation => Quaternion.Euler(ViewPitch, ViewYaw, 0);
        public Vector3 EyePosition => Body != null ? Body.EyePosition : transform.position + Vector3.up * 0.86f;
        public Vector3 HeadCenter => transform.position + Vector3.up * 0.7f;

        // remote smoothing targets
        Vector3 _netPos;
        float _netBodyYaw, _netViewYaw, _netPitch, _netHandW;
        Vector3 _netHandL, _netHandR;
        bool _hasNet;
        float _sendTimer;

        public static HumanPlayer Create(Vector3 position, float yaw, bool authority)
        {
            var prefab = Resources.Load<GameObject>(PrefabResource);
            GameObject go;
            if (prefab != null) go = Instantiate(prefab, position, Quaternion.identity);
            else
            {
                // no prefab yet (Athi > Create Player Prefab makes one): build the default rig in code
                var src = Resources.Load<GameObject>("Models/fellas");
                if (src == null) Debug.LogError("[Athi] Missing Resources/Models/fellas.fbx");
                go = BuildRig(src != null ? Instantiate(src) : null, Palette.Toon(DefaultColor));
                go.transform.position = position;
            }
            go.name = "Human";
            Layers.SetRecursive(go, Layers.Player);

            var p = go.GetComponent<HumanPlayer>();
            if (p == null) p = go.AddComponent<HumanPlayer>();
            p.IsAuthority = authority;
            p.BodyYaw = p.ViewYaw = yaw;
            p.ViewPitch = 0f;
            p._netPos = position;

            var motor = go.GetComponent<HumanMotor>();
            var cc = go.GetComponent<CharacterController>();
            if (authority)
            {
                if (cc == null) ConfigureController(go.AddComponent<CharacterController>());
                if (motor == null) motor = go.AddComponent<HumanMotor>();
                p.Motor = motor;
                motor.Teleport(position, yaw);
            }
            else
            {
                // the partner's copy is driven by the network: no physics, no input
                if (motor != null) DestroyImmediate(motor);
                if (cc != null) DestroyImmediate(cc);
            }

            p.Body = go.GetComponent<HumanBody>();
            if (p.Body == null) p.Body = go.AddComponent<HumanBody>();
            var model = p.Body.model != null ? p.Body.model : go.transform.Find("PlayerModel");
            p.Body.Init(model);
            return p;
        }

        public const string PrefabResource = "Prefabs/Human";
        public static readonly Color DefaultColor = new(0.78f, 0.78f, 0.82f);

        /// <summary>
        /// Builds the player object: root at the hips with CharacterController, HumanPlayer, HumanMotor and HumanBody,
        /// and the model under "PlayerModel" at half scale. Used for the prefab (editor) and as a fallback at runtime.
        /// </summary>
        public static GameObject BuildRig(GameObject modelInstance, Material material)
        {
            var go = new GameObject("Human");
            var modelRoot = new GameObject("PlayerModel").transform;
            modelRoot.SetParent(go.transform, false);
            modelRoot.localScale = Vector3.one * 0.5f;
            if (modelInstance != null)
            {
                modelInstance.name = "fellas";
                modelInstance.transform.SetParent(modelRoot, false);
                modelInstance.transform.localPosition = Vector3.zero;
                modelInstance.transform.localRotation = Quaternion.identity;
                if (material != null)
                    foreach (var r in modelInstance.GetComponentsInChildren<Renderer>(true))
                    {
                        var mats = r.sharedMaterials;
                        for (int i = 0; i < mats.Length; i++) mats[i] = material;
                        r.sharedMaterials = mats;
                    }
            }
            ConfigureController(go.AddComponent<CharacterController>());
            go.AddComponent<HumanPlayer>();
            go.AddComponent<HumanMotor>();
            go.AddComponent<HumanBody>().model = modelRoot;
            Layers.SetRecursive(go, Layers.Player);
            return go;
        }

        /// <summary>Capsule matching the model: root at the hips, feet 0.945 m below, head 1.005 m above.</summary>
        public static void ConfigureController(CharacterController cc)
        {
            cc.height = 1.95f;
            cc.radius = 0.35f;
            cc.center = new Vector3(0, -0.945f + 1.95f * 0.5f, 0);
            cc.stepOffset = 0.4f;
            cc.skinWidth = 0.04f;
            cc.slopeLimit = 50f;
            cc.minMoveDistance = 0f;
        }

        void Update()
        {
            if (IsAuthority)
            {
                if (Net.Online)
                {
                    _sendTimer -= Time.deltaTime;
                    if (_sendTimer <= 0f)
                    {
                        _sendTimer = 1f / SendRate;
                        Send();
                    }
                }
                return;
            }

            if (!_hasNet) return;
            float dt = Time.deltaTime;
            // light extrapolation + exponential smoothing hides the 30 Hz stream
            _netPos += Velocity * dt;
            float k = 1f - Mathf.Exp(-14f * dt);
            Vector3 pos = Vector3.Lerp(transform.position, _netPos, k);
            if ((pos - _netPos).sqrMagnitude > 9f) pos = _netPos; // teleport / large correction
            transform.position = pos;
            BodyYaw = Mathf.LerpAngle(BodyYaw, _netBodyYaw, k);
            ViewYaw = Mathf.LerpAngle(ViewYaw, _netViewYaw, k);
            ViewPitch = Mathf.Lerp(ViewPitch, _netPitch, k);
            HandL = Vector3.Lerp(HandL, _netHandL, k);
            HandR = Vector3.Lerp(HandR, _netHandR, k);
            HandWeight = Mathf.Lerp(HandWeight, _netHandW, k);
        }

        void Send()
        {
            using var w = Net.Writer(96);
            w.WriteValueSafe(transform.position);
            w.WriteValueSafe(Velocity);
            w.WriteValueSafe(BodyYaw);
            w.WriteValueSafe(ViewYaw);
            w.WriteValueSafe(ViewPitch);
            w.WriteValueSafe((byte)Mode);
            w.WriteValueSafe(WallNormal);
            w.WriteValueSafe(HandL);
            w.WriteValueSafe(HandR);
            w.WriteValueSafe(HandWeight);
            Net.Send(Msg, w, reliable: false);
        }

        public void Receive(FastBufferReader r)
        {
            if (IsAuthority) return;
            r.ReadValueSafe(out Vector3 pos);
            r.ReadValueSafe(out Vector3 vel);
            r.ReadValueSafe(out float bodyYaw);
            r.ReadValueSafe(out float viewYaw);
            r.ReadValueSafe(out float pitch);
            r.ReadValueSafe(out byte mode);
            r.ReadValueSafe(out Vector3 wall);
            r.ReadValueSafe(out Vector3 hl);
            r.ReadValueSafe(out Vector3 hr);
            r.ReadValueSafe(out float hw);
            _netPos = pos;
            Velocity = vel;
            _netBodyYaw = bodyYaw;
            _netViewYaw = viewYaw;
            _netPitch = pitch;
            Mode = (HumanMode)mode;
            WallNormal = wall;
            _netHandL = hl;
            _netHandR = hr;
            _netHandW = hw;
            if (!_hasNet)
            {
                _hasNet = true;
                transform.position = pos;
                BodyYaw = bodyYaw; ViewYaw = viewYaw; ViewPitch = pitch;
                HandL = hl; HandR = hr; HandWeight = hw;
            }
        }

        /// <summary>Human's own screen: first-person arms only. Everyone else: the full body.</summary>
        public void SetFirstPerson(bool fp) => Body?.SetFirstPerson(fp);

        public bool InputEnabled
        {
            set { if (Motor != null) Motor.InputEnabled = value; }
        }
    }
}
