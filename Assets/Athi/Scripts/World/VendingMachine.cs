using System.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// A vending machine the AI can hack from wherever it is (no need to zoom into it): it spits out 5–7 cans of
    /// cola, then needs 5 seconds before it can be hacked again, until all 30 are out. The racket draws guards
    /// within their hearing range. Put it on the root of the machine's model (Athi > Make Selected Vending Machine).
    ///
    /// Cans come out of the front: the side the "Glass" child is on (or set ejectDirection / a spout by hand;
    /// the gizmo shows where they'll come out).
    /// </summary>
    public class VendingMachine : Hackable
    {
        public const string Msg = "athi.vnd";

        [Header("Cola")]
        public int capacity = 30;
        public int minPerHack = 5;
        public int maxPerHack = 7;
        [Tooltip("Seconds before it can be hacked again.")]
        public float cooldown = 5f;
        [Tooltip("The can model (a scene object or prefab). Empty: a scene object called \"Cola\", else a plain red can.")]
        public GameObject colaModel;

        [Header("Where cans come out")]
        [Tooltip("Optional: cans come out here, along this transform's blue axis.")]
        public Transform spout;
        [Tooltip("Local direction out of the machine's front. Zero = work it out from the \"Glass\" child.")]
        public Vector3 ejectDirection = Vector3.zero;
        [Tooltip("Height of the dispensing flap above the bottom of the machine.")]
        public float spoutHeight = 0.45f;
        [Tooltip("How fast cans fly out of the front (m/s, ±25%).")]
        public float ejectSpeed = 7f;

        int _remaining;
        float _cooldownLeft;
        Vector3 _front;
        bool _frontReady;

        public override Transform ViewPoint => transform;
        public override bool Possessable => false;
        public override Sprite Icon => Icons.Soda;
        public override Vector3 MarkerPoint => RenderBounds().center;
        public override bool Available => _remaining > 0 && _cooldownLeft <= 0f;
        public override float Cooldown01 => _remaining <= 0 ? 1f : Mathf.Clamp01(_cooldownLeft / Mathf.Max(0.01f, cooldown));
        public int Remaining => _remaining;

        void Awake()
        {
            _remaining = capacity;
            if (colaModel == null)
            {
                var found = GameObject.Find("Cola");
                if (found != null && !found.transform.IsChildOf(transform)) colaModel = found;
            }
            if (colaModel != null) ColaCan.Template = colaModel;
        }

        public override void ResetDevice()
        {
            base.ResetDevice();
            _remaining = capacity;
            _cooldownLeft = 0f;
            StopAllCoroutines();
        }

        void Update()
        {
            if (_cooldownLeft > 0f) _cooldownLeft = Mathf.Max(0f, _cooldownLeft - Time.deltaTime);
        }

        // ------------------------------------------------------------------ hacking (human's machine)

        public override void Activate()
        {
            if (!Available) return;
            int n = Mathf.Min(_remaining, Random.Range(minPerHack, maxPerHack + 1));
            _remaining -= n;
            _cooldownLeft = cooldown;
            Flash();
            SendState();
            StartCoroutine(Spill(n));
            Noise.Emit(SpoutPosition);
        }

        IEnumerator Spill(int n)
        {
            Vector3 front = Front;
            Vector3 side = Vector3.Cross(Vector3.up, front);
            for (int i = 0; i < n; i++)
            {
                Vector3 pos = SpoutPosition + side * Random.Range(-0.12f, 0.12f);
                Vector3 vel = front * Random.Range(ejectSpeed * 0.75f, ejectSpeed * 1.25f) + Vector3.up * Random.Range(2f, 3.5f) + side * Random.Range(-1.6f, 1.6f);
                ColaCan.Spawn(pos, vel);
                Flash();
                yield return new WaitForSeconds(Random.Range(0.08f, 0.16f));
            }
        }

        // ------------------------------------------------------------------ geometry

        /// <summary>Horizontal direction out of the front of the machine.</summary>
        public Vector3 Front
        {
            get
            {
                if (spout != null) return FlatN(spout.forward);
                if (ejectDirection.sqrMagnitude > 0.01f) return FlatN(transform.TransformDirection(ejectDirection));
                if (_frontReady && Application.isPlaying) return _front;
                _front = GuessFront();
                _frontReady = true;
                return _front;
            }
        }

        Vector3 GuessFront()
        {
            var b = RenderBounds();
            // the glass panel is on the front
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (!r.name.ToLowerInvariant().Contains("glass")) continue;
                Vector3 d = r.bounds.center - b.center;
                d.y = 0;
                if (d.sqrMagnitude < 1e-4f) break;
                // snap to the machine's nearest local axis
                Vector3 l = transform.InverseTransformDirection(d);
                l = Mathf.Abs(l.x) > Mathf.Abs(l.z) ? new Vector3(Mathf.Sign(l.x), 0, 0) : new Vector3(0, 0, Mathf.Sign(l.z));
                return FlatN(transform.TransformDirection(l));
            }
            return FlatN(transform.forward);
        }

        public Vector3 SpoutPosition
        {
            get
            {
                if (spout != null) return spout.position;
                var b = RenderBounds();
                Vector3 f = Front;
                // distance from the centre to the front face along f, plus a gap so cans start outside
                float reach = Mathf.Abs(Vector3.Dot(b.extents, new Vector3(Mathf.Abs(f.x), 0, Mathf.Abs(f.z)))) + 0.18f;
                Vector3 p = b.center + f * reach;
                p.y = b.min.y + spoutHeight;
                return p;
            }
        }

        static Vector3 FlatN(Vector3 v)
        {
            v.y = 0;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        // ------------------------------------------------------------------ network

        void SendState()
        {
            if (!Net.Online) return;
            using var w = Net.Writer(16);
            w.WriteValueSafe(Id);
            w.WriteValueSafe((byte)_remaining);
            w.WriteValueSafe(_cooldownLeft);
            Net.Send(Msg, w);
        }

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out int id);
            r.ReadValueSafe(out byte remaining);
            r.ReadValueSafe(out float cd);
            if (Find(id) is VendingMachine vm)
            {
                vm._remaining = remaining;
                vm._cooldownLeft = cd;
                vm.Flash();
            }
        }

        void OnDrawGizmosSelected()
        {
            Vector3 p = SpoutPosition, f = Front;
            Gizmos.color = new Color(1f, 0.25f, 0.2f, 0.9f);
            Gizmos.DrawWireSphere(p, 0.08f);
            Gizmos.DrawRay(p, (f * 3f + Vector3.up * 1.8f) * 0.35f);
        }
    }
}
