using UnityEngine;

namespace Athi
{
    /// <summary>
    /// A wall-mounted security camera the AI can hack and look through.
    /// Place it on a wall with its blue (forward) axis pointing out of the wall. If it has no "Head" child,
    /// a cartoony camera model is built for it. While idle it sweeps left and right; while the AI is inside,
    /// its light turns red and it turns to follow the AI's mouse (on both players' screens).
    /// </summary>
    public class HackableCamera : Hackable
    {
        [Header("Look limits (degrees)")]
        public float yawLimit = 70f;
        [Tooltip("How far it can tilt up past level.")]
        public float pitchUp = 25f;
        [Tooltip("How far it can tilt down.")]
        public float pitchDown = 60f;
        [Tooltip("Resting tilt (down is positive).")]
        public float restPitch = 20f;
        public float fov = 78f;

        [Header("Idle sweep")]
        public float idleSweep = 35f;
        public float idleSweepSpeed = 0.35f;

        [Header("Parts (built automatically if empty)")]
        public Transform head;
        public Transform view;
        public Renderer statusLight;

        float _yaw, _pitch, _netYaw, _netPitch;
        Material _ledMat;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        public override Transform ViewPoint => view != null ? view : transform;
        public override float ViewFov => fov;

        void Awake()
        {
            EnsureModel();
            _pitch = _netPitch = restPitch;
        }

        public void EnsureModel()
        {
            if (head == null) head = transform.Find("Head");
            if (head == null) BuildModel();
            if (view == null) view = head.Find("View");
            if (statusLight == null) statusLight = head.Find("Light")?.GetComponent<Renderer>();
        }

        public override void ResetDevice()
        {
            base.ResetDevice();
            _yaw = _netYaw = 0;
            _pitch = _netPitch = restPitch;
        }

        public override void Control(Vector2 look)
        {
            _yaw = Mathf.Clamp(_yaw + look.x, -yawLimit, yawLimit);
            _pitch = Mathf.Clamp(_pitch - look.y, -pitchUp, pitchDown);
            _netYaw = _yaw;
            _netPitch = _pitch;
        }

        public override void SetControlState(float a, float b, float c) { _netYaw = a; _netPitch = b; }
        public override void GetControlState(out float a, out float b, out float c) { a = _yaw; b = _pitch; c = 0; }

        public bool LocallyControlled { get; set; }

        void Update()
        {
            float dt = Time.deltaTime;
            if (!Possessed)
            {
                float target = Mathf.Sin(Time.time * idleSweepSpeed + Id * 1.7f) * idleSweep;
                _yaw = Mathf.MoveTowards(_yaw, target, 40f * dt);
                _pitch = Mathf.MoveTowards(_pitch, restPitch, 40f * dt);
            }
            else if (!LocallyControlled)
            {
                float k = 1f - Mathf.Exp(-15f * dt);
                _yaw = Mathf.LerpAngle(_yaw, _netYaw, k);
                _pitch = Mathf.Lerp(_pitch, _netPitch, k);
            }
            if (head != null) head.localRotation = Quaternion.Euler(_pitch, _yaw, 0);

            // status light: slow green blink while idle, solid pulsing red while hacked
            if (statusLight != null)
            {
                if (_ledMat == null) _ledMat = statusLight.material;
                Color c;
                if (Possessed) c = new Color(1f, 0.08f, 0.1f) * (2.2f + Mathf.Sin(Time.time * 10f) * 0.8f);
                else c = Mathf.Repeat(Time.time + Id * 0.37f, 1.6f) < 0.25f ? new Color(0.2f, 1f, 0.35f) * 2f : new Color(0.05f, 0.2f, 0.08f);
                _ledMat.SetColor(BaseColorId, c);
                _ledMat.SetColor(EmissionId, c * 0.8f);
            }
        }

        // ------------------------------------------------------------------ model

        /// <summary>Builds the default camera model from primitives (works in edit mode too).</summary>
        public void BuildModel()
        {
            var dark = Palette.Toon(new Color(0.22f, 0.23f, 0.27f));
            var shell = Palette.Toon(new Color(0.93f, 0.91f, 0.85f));
            var hood = Palette.Toon(new Color(0.78f, 0.76f, 0.72f));
            var black = Palette.Toon(new Color(0.06f, 0.06f, 0.07f));
            var glass = Palette.Toon(new Color(0.15f, 0.35f, 0.55f));
            var led = Palette.Toon(new Color(0.2f, 1f, 0.35f), new Color(0.2f, 1f, 0.35f));

            Part(PrimitiveType.Cube, "Plate", transform, new Vector3(0, 0, 0.02f), Vector3.zero, new Vector3(0.22f, 0.22f, 0.04f), dark);
            Part(PrimitiveType.Cube, "Arm", transform, new Vector3(0, 0, 0.15f), Vector3.zero, new Vector3(0.06f, 0.06f, 0.22f), dark);

            head = new GameObject("Head").transform;
            head.SetParent(transform, false);
            head.localPosition = new Vector3(0, 0, 0.27f);
            head.localRotation = Quaternion.Euler(restPitch, 0, 0);

            Part(PrimitiveType.Cube, "Body", head, new Vector3(0, 0, 0.1f), Vector3.zero, new Vector3(0.17f, 0.15f, 0.36f), shell);
            Part(PrimitiveType.Cube, "Hood", head, new Vector3(0, 0.09f, 0.12f), Vector3.zero, new Vector3(0.21f, 0.03f, 0.42f), hood);
            Part(PrimitiveType.Cylinder, "Lens", head, new Vector3(0, 0, 0.29f), new Vector3(90, 0, 0), new Vector3(0.11f, 0.02f, 0.11f), black);
            Part(PrimitiveType.Cylinder, "Glass", head, new Vector3(0, 0, 0.305f), new Vector3(90, 0, 0), new Vector3(0.075f, 0.006f, 0.075f), glass);
            statusLight = Part(PrimitiveType.Sphere, "Light", head, new Vector3(0.06f, 0.045f, 0.285f), Vector3.zero, Vector3.one * 0.03f, led).GetComponent<Renderer>();

            view = new GameObject("View").transform;
            view.SetParent(head, false);
            view.localPosition = new Vector3(0, 0, 0.34f);

            // one collider for hovering / clicking the whole head
            var col = head.gameObject.AddComponent<BoxCollider>();
            col.center = new Vector3(0, 0.01f, 0.12f);
            col.size = new Vector3(0.24f, 0.22f, 0.46f);
        }

        static GameObject Part(PrimitiveType type, string name, Transform parent, Vector3 pos, Vector3 euler, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            var c = go.GetComponent<Collider>();
            if (Application.isPlaying) Destroy(c); else DestroyImmediate(c);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localEulerAngles = euler;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            go.layer = parent.gameObject.layer;
            return go;
        }

        void OnDrawGizmos()
        {
            Vector3 p = transform.position + transform.forward * 0.3f * transform.lossyScale.z;
            Gizmos.color = new Color(1f, 0.2f, 0.25f, 0.8f);
            Gizmos.DrawWireSphere(p, 0.12f * transform.lossyScale.x);
            Gizmos.matrix = Matrix4x4.TRS(p, transform.rotation * Quaternion.Euler(restPitch, 0, 0), Vector3.one);
            Gizmos.DrawFrustum(Vector3.zero, fov * 0.6f, 6f, 0.05f, 16f / 9f);
        }
    }
}
