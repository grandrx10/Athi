using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// A bridge pad that hangs down from its hinge (vertical) until the AI hacks it, then swings up flat to walk on.
    /// Only one pad is out at a time: hacking another swings the previous one back down.
    ///
    /// Put it on the root of the pad (Athi > Make Selected Bridge Pad), modelled lying flat as it should be when out.
    /// The "Hinge" child marks the edge it swings about; everything else under the root swings. Objects called
    /// "BridgePad" with a "Hinge" child are set up by themselves at Play. The human standing on it rides along.
    /// </summary>
    public class BridgePad : Hackable
    {
        public const string Msg = "athi.brg";

        [Tooltip("The edge it swings about. Empty: the child called \"Hinge\".")]
        public Transform hinge;
        [Tooltip("How far it hangs down from flat, in degrees.")]
        public float downAngle = 90f;
        [Tooltip("Seconds to swing up / down.")]
        public float swingTime = 0.6f;

        /// <summary>The pad that's out (its id), or -1. Only the human's machine decides; the other follows.</summary>
        static int _activeId = -1;

        Transform _pivot;
        Quaternion _pivotFlat;
        Vector3 _axis;
        float _t; // 0 = hanging down, 1 = flat
        bool _ready;

        public bool IsOut => _activeId == Id && _ready;

        public override Transform ViewPoint => transform;
        public override bool Possessable => false;
        public override Sprite Icon => Icons.Bridge;
        public override Vector3 MarkerPoint => RenderBounds().center;
        /// <summary>Already out: nothing to do (hack another pad to bring this one down).</summary>
        public override bool Available => !IsOut;

        static bool Authority => Game.I == null || Game.I.HumanAuthority;

        // ------------------------------------------------------------------ setup

        void Awake() => Setup();

        void Setup()
        {
            if (_ready) return;
            _ready = true;
            if (hinge == null) hinge = transform.Find("Hinge");

            // everything but the hinge marker swings, on a pivot at the hinge
            var b = RenderBounds();
            Vector3 h = hinge != null ? hinge.position : new Vector3(b.center.x, b.center.y, b.max.z);
            _pivot = new GameObject("Swing").transform;
            _pivot.SetParent(transform, false);
            _pivot.SetPositionAndRotation(h, transform.rotation);
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                var c = transform.GetChild(i);
                if (c != _pivot && c != hinge) c.SetParent(_pivot, true);
            }
            _pivotFlat = _pivot.rotation;

            // swing axis: along the hinge edge, turning so the pad's far side goes down
            Vector3 d = b.center - h;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-4f) d = -transform.forward;
            _axis = Vector3.Cross(Vector3.up, d.normalized);

            // a moving collider the human can ride
            var rb = _pivot.gameObject.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            _pivot.gameObject.AddComponent<Rideable>();

            _t = 0f;
            Pose();
        }

        public override void ResetDevice()
        {
            base.ResetDevice();
            Setup();
            _activeId = -1;
            _t = 0f;
            Pose();
            Physics.SyncTransforms();
        }

        // ------------------------------------------------------------------ hacking (human's machine)

        public override void Activate()
        {
            if (!Available) return;
            Flash();
            SetActive(Id);
            if (Net.Online)
            {
                using var w = Net.Writer(8);
                w.WriteValueSafe(_activeId);
                Net.Send(Msg, w);
            }
        }

        static void SetActive(int id) => _activeId = id; // every pad swings toward its own state in Update

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out int id);
            if (Authority) return;
            SetActive(id);
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            float target = IsOut ? 1f : 0f;
            if (Mathf.Approximately(_t, target)) return;
            _t = Mathf.MoveTowards(_t, target, Time.deltaTime / Mathf.Max(0.05f, swingTime));
            Pose();
        }

        void Pose()
        {
            if (_pivot == null) return;
            float s = _t * _t * (3f - 2f * _t);
            _pivot.rotation = Quaternion.AngleAxis(downAngle * (1f - s), _axis) * _pivotFlat;
        }

        void OnDrawGizmosSelected()
        {
            var h = hinge != null ? hinge : transform.Find("Hinge");
            if (h == null) return;
            Gizmos.color = new Color(1f, 0.8f, 0.1f, 0.9f);
            Gizmos.DrawWireSphere(h.position, 0.12f);
        }
    }
}
