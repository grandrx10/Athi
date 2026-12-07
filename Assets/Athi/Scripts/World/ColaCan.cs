using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// A can of cola from a vending machine. The human picks it up (E) and throws it (left click); where a thrown
    /// can lands, nearby guards come to look. Physics runs on the human's machine and is streamed to the AI's.
    /// </summary>
    [DefaultExecutionOrder(160)] // after HumanBody, so a held can sits in the posed hand
    public class ColaCan : MonoBehaviour
    {
        public const string Msg = "athi.can";
        public static readonly List<ColaCan> All = new();

        /// <summary>Model for new cans (set by a VendingMachine). Null: a plain red can.</summary>
        public static GameObject Template;
        /// <summary>The can in the human's hand (human's machine).</summary>
        public static ColaCan Held { get; private set; }

        public int Id { get; private set; }
        public bool IsHeld => _holder != null;

        static int _nextId;
        Rigidbody _rb;
        Collider _col;
        HumanPlayer _holder;
        bool _thrown;
        float _dirty;
        Vector3 _netPos;
        Quaternion _netRot = Quaternion.identity;
        bool _hasNet;

        static bool Authority => Game.I == null || Game.I.HumanAuthority;

        // ------------------------------------------------------------------ spawning

        /// <summary>Human's machine: a new can flying out of a machine.</summary>
        public static ColaCan Spawn(Vector3 pos, Vector3 velocity)
        {
            var can = Create(_nextId++, pos, Quaternion.Euler(Random.Range(-20f, 20f), Random.Range(0f, 360f), Random.Range(-20f, 20f)));
            can._rb.linearVelocity = velocity;
            can._rb.angularVelocity = Random.insideUnitSphere * 8f;
            can._dirty = 1f;
            return can;
        }

        static ColaCan Create(int id, Vector3 pos, Quaternion rot)
        {
            var go = new GameObject("Cola Can " + id);
            go.transform.SetPositionAndRotation(pos, rot);
            var can = go.AddComponent<ColaCan>();
            can.Id = id;
            can.BuildModel();
            Layers.SetRecursive(go, Layers.Player); // never blocks ledges, hacking or guards' sight

            can._rb = go.AddComponent<Rigidbody>();
            can._rb.mass = 0.35f;
            can._rb.linearDamping = 0.05f;
            can._rb.angularDamping = 0.3f;
            can._rb.interpolation = Authority ? RigidbodyInterpolation.Interpolate : RigidbodyInterpolation.None; // remote cans are moved by hand
            can._rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            can._rb.isKinematic = !Authority;
            can._netPos = pos;
            can._netRot = rot;
            can.IgnorePlayer();
            return can;
        }

        /// <summary>Copies the template's meshes (not its components) and fits a capsule around them.</summary>
        void BuildModel()
        {
            var bounds = new Bounds();
            bool any = false;
            if (Template != null)
            {
                var root = Template.transform;
                Quaternion inv = Quaternion.Inverse(root.rotation);
                foreach (var mf in Template.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mr = mf.GetComponent<MeshRenderer>();
                    if (mf.sharedMesh == null || mr == null) continue;
                    var part = new GameObject(mf.name);
                    part.transform.SetParent(transform, false);
                    // pose relative to the template root (keeps its scale)
                    part.transform.localPosition = inv * (mf.transform.position - root.position);
                    part.transform.localRotation = inv * mf.transform.rotation;
                    part.transform.localScale = mf.transform.lossyScale;
                    part.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                    var r = part.AddComponent<MeshRenderer>();
                    r.sharedMaterials = mr.sharedMaterials;
                    // local-space bounds of this part
                    var mb = mf.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        Vector3 lc = part.transform.localPosition + part.transform.localRotation * Vector3.Scale(c, part.transform.localScale);
                        if (!any) { bounds = new Bounds(lc, Vector3.zero); any = true; }
                        else bounds.Encapsulate(lc);
                    }
                }
            }
            if (!any)
            {
                // fallback: a red can
                var body = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(body.GetComponent<Collider>());
                body.name = "Can";
                body.transform.SetParent(transform, false);
                body.transform.localScale = new Vector3(0.066f, 0.06f, 0.066f);
                body.GetComponent<Renderer>().sharedMaterial = Palette.Toon(new Color(0.85f, 0.12f, 0.14f));
                var band = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(band.GetComponent<Collider>());
                band.name = "Band";
                band.transform.SetParent(transform, false);
                band.transform.localScale = new Vector3(0.068f, 0.015f, 0.068f);
                band.GetComponent<Renderer>().sharedMaterial = Palette.Toon(new Color(0.96f, 0.94f, 0.9f));
                bounds = new Bounds(Vector3.zero, new Vector3(0.066f, 0.12f, 0.066f));
            }

            var cap = gameObject.AddComponent<CapsuleCollider>();
            Vector3 size = bounds.size;
            // the long axis of the model is the can's axis
            int axis = size.y >= size.x && size.y >= size.z ? 1 : size.x >= size.z ? 0 : 2;
            cap.direction = axis;
            cap.center = bounds.center;
            float len = size[axis];
            float rad = axis == 1 ? Mathf.Max(size.x, size.z) * 0.5f : axis == 0 ? Mathf.Max(size.y, size.z) * 0.5f : Mathf.Max(size.x, size.y) * 0.5f;
            cap.radius = Mathf.Max(0.02f, rad);
            cap.height = Mathf.Max(len, cap.radius * 2f);
            _col = cap;
        }

        void IgnorePlayer()
        {
            var h = Game.I != null ? Game.I.Human : null;
            if (h == null || _col == null) return;
            foreach (var c in h.GetComponentsInChildren<Collider>()) Physics.IgnoreCollision(_col, c, true);
        }

        void OnEnable() { if (!All.Contains(this)) All.Add(this); }
        void OnDisable() => All.Remove(this);

        /// <summary>Removes every can (match start / end).</summary>
        public static void ClearAll()
        {
            Held = null;
            for (int i = All.Count - 1; i >= 0; i--)
                if (All[i] != null) Destroy(All[i].gameObject);
            All.Clear();
            _nextId = 0;
        }

        // ------------------------------------------------------------------ picking up & throwing (human's machine)

        /// <summary>The can the human is looking at within reach (and not behind anything).</summary>
        public static ColaCan FindCandidate(Vector3 eye, Vector3 dir, float reach)
        {
            ColaCan best = null;
            float bestScore = float.MaxValue;
            foreach (var c in All)
            {
                if (c == null || c.IsHeld) continue;
                Vector3 to = c.transform.TransformPoint(((CapsuleCollider)c._col).center) - eye;
                float d = to.magnitude;
                if (d > reach || d < 0.05f) continue;
                float ang = Vector3.Angle(dir, to);
                // generous when close: anything within ~0.35 m of the crosshair ray counts
                float allowed = Mathf.Max(14f, Mathf.Atan2(0.35f, d) * Mathf.Rad2Deg);
                if (ang > allowed) continue;
                if (Physics.Linecast(eye, eye + to, Layers.World, QueryTriggerInteraction.Ignore)) continue;
                float score = ang + d * 4f;
                if (score < bestScore) { bestScore = score; best = c; }
            }
            return best;
        }

        public void PickUp(HumanPlayer human)
        {
            if (Held != null && Held != this) DropHeld();
            Held = this;
            _holder = human;
            _thrown = false;
            _rb.isKinematic = true;
            _rb.interpolation = RigidbodyInterpolation.None; // it follows the hand exactly
            _col.enabled = false;
            _dirty = 1f;
        }

        public static void ThrowHeld(Vector3 velocity)
        {
            var c = Held;
            if (c == null) return;
            c.Release(velocity);
            c._thrown = true;
            c._rb.angularVelocity = c.transform.right * Random.Range(6f, 12f);
        }

        public static void DropHeld()
        {
            var c = Held;
            if (c == null) return;
            Vector3 v = c._holder != null ? c._holder.Velocity : Vector3.zero;
            c.Release(v + (c._holder != null ? c._holder.ViewRotation * Vector3.forward : Vector3.zero) * 0.8f);
        }

        void Release(Vector3 velocity)
        {
            Held = null;
            _holder = null;
            _col.enabled = true;
            _rb.isKinematic = !Authority;
            _rb.interpolation = Authority ? RigidbodyInterpolation.Interpolate : RigidbodyInterpolation.None;
            IgnorePlayer();
            if (!_rb.isKinematic) _rb.linearVelocity = velocity;
            _dirty = 1f;
        }

        void OnCollisionEnter(Collision c)
        {
            if (!_thrown || !Authority) return;
            if (c.relativeVelocity.magnitude < 1.2f) return;
            _thrown = false;
            Noise.Emit(c.contactCount > 0 ? c.GetContact(0).point : transform.position);
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            if (Authority)
            {
                if (_rb != null && !_rb.isKinematic && !_rb.IsSleeping()) _dirty = 1f;
                if (transform.position.y < -60f) { Destroy(gameObject); return; }
                return;
            }
            if (_holder == null && _hasNet)
            {
                float k = 1f - Mathf.Exp(-16f * Time.deltaTime);
                transform.SetPositionAndRotation(Vector3.Lerp(transform.position, _netPos, k), Quaternion.Slerp(transform.rotation, _netRot, k));
            }
        }

        void LateUpdate()
        {
            if (_holder == null || _holder.Body == null) return;
            // upright in the right hand
            Quaternion rot = Quaternion.Euler(0, _holder.ViewYaw, 0) * Quaternion.Euler(-10f, 0, 8f);
            Vector3 pos = _holder.Body.RightPalm + Vector3.up * 0.01f;
            transform.SetPositionAndRotation(pos, rot);
            if (_rb != null && _rb.isKinematic) _rb.position = pos;
        }

        // ------------------------------------------------------------------ network

        static float _sendTimer;
        const int Batch = 28;

        /// <summary>Human's machine, every frame: streams moving / held cans.</summary>
        public static void SendUpdates(float dt)
        {
            _sendTimer -= dt;
            if (_sendTimer > 0f) return;
            _sendTimer = 1f / 20f;
            int i = 0;
            while (i < All.Count)
            {
                int count = 0;
                for (int j = i; j < All.Count && count < Batch; j++) if (All[j]._dirty > 0f) count++;
                if (count == 0) break;
                using var w = Net.Writer(8 + count * 32);
                w.WriteValueSafe((ushort)count);
                int written = 0;
                while (i < All.Count && written < count)
                {
                    var c = All[i++];
                    if (c._dirty <= 0f) continue;
                    c._dirty -= 1f / 20f;
                    w.WriteValueSafe((ushort)c.Id);
                    w.WriteValueSafe(c.transform.position);
                    w.WriteValueSafe(c.transform.rotation);
                    w.WriteValueSafe((byte)(c.IsHeld ? 1 : 0));
                    written++;
                }
                Net.Send(Msg, w, reliable: false);
            }
        }

        public static void Receive(FastBufferReader r)
        {
            if (Authority) return;
            r.ReadValueSafe(out ushort count);
            for (int i = 0; i < count; i++)
            {
                r.ReadValueSafe(out ushort id);
                r.ReadValueSafe(out Vector3 pos);
                r.ReadValueSafe(out Quaternion rot);
                r.ReadValueSafe(out byte held);
                ColaCan c = null;
                foreach (var x in All) if (x.Id == id) { c = x; break; }
                if (c == null) c = Create(id, pos, rot);
                c._netPos = pos;
                c._netRot = rot;
                c._hasNet = true;
                c._holder = held != 0 && Game.I != null ? Game.I.Human : null;
                c._col.enabled = held == 0;
            }
        }
    }
}
