using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Put this on any block (with a BoxCollider) you want the human to be able to push.
    /// The block slides on its own faces, stops at obstacles, and falls off edges once its middle
    /// passes over. Moves are made on the human's machine and streamed to the AI's.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(BoxCollider))]
    public class Pushable : MonoBehaviour
    {
        public const string Msg = "athi.box";
        public static readonly List<Pushable> All = new();

        public int Id { get; set; }
        public bool Falling { get; private set; }
        /// <summary>The human currently has their hands on it.</summary>
        public bool Grabbed { get; set; }

        BoxCollider _box;
        Vector3 _startPos;
        Quaternion _startRot;
        float _fallSpeed;
        float _dirty;          // seconds left to keep streaming this block's position
        Vector3 _netPos;
        Quaternion _netRot = Quaternion.identity;
        bool _hasNet;

        void Awake()
        {
            _box = GetComponent<BoxCollider>();
            var rb = GetComponent<Rigidbody>();
            if (rb == null) rb = gameObject.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.interpolation = RigidbodyInterpolation.None;
            // the human standing on it goes along when it moves (carried on a forklift, shoved, falling)
            if (GetComponent<Rideable>() == null) gameObject.AddComponent<Rideable>();
            _startPos = transform.position;
            _startRot = transform.rotation;
        }

        void OnEnable() { if (!All.Contains(this)) All.Add(this); }
        void OnDisable() => All.Remove(this);

        public Vector3 StartPosition => _startPos;

        public void ResetBlock()
        {
            transform.SetPositionAndRotation(_startPos, _startRot);
            Physics.SyncTransforms();
            Falling = false;
            Grabbed = false;
            _fallSpeed = 0;
            _dirty = 0;
            _hasNet = false;
        }

        static bool Authority => Game.I == null || Game.I.HumanAuthority;

        // ------------------------------------------------------------------ geometry

        public Vector3 Center => transform.TransformPoint(_box.center);
        public Vector3 HalfExtents => Vector3.Scale(_box.size, transform.lossyScale) * 0.5f;

        /// <summary>
        /// The vertical face closest to 'normal': outward normal, centre, half width along the face, and bottom/top heights.
        /// </summary>
        public bool GetFace(Vector3 normal, out Vector3 n, out Vector3 center, out float halfWidth, out float bottom, out float top)
        {
            Vector3 he = HalfExtents;
            Vector3 c = Center;
            Vector3 right = transform.right, fwd = transform.forward;
            n = default; center = c; halfWidth = 0; bottom = c.y - he.y; top = c.y + he.y;
            normal.y = 0;
            if (normal.sqrMagnitude < 0.01f) return false;
            normal.Normalize();
            float dr = Vector3.Dot(normal, right), df = Vector3.Dot(normal, fwd);
            if (Mathf.Abs(dr) > Mathf.Abs(df))
            {
                n = FlatN(right * Mathf.Sign(dr));
                center = c + n * he.x;
                halfWidth = he.z;
            }
            else
            {
                n = FlatN(fwd * Mathf.Sign(df));
                center = c + n * he.z;
                halfWidth = he.x;
            }
            return true;
        }

        static Vector3 FlatN(Vector3 v) { v.y = 0; return v.normalized; }

        /// <summary>Slides the block by delta unless something is in the way. Returns whether it moved.</summary>
        public bool TryMove(Vector3 delta, Transform ignore = null)
        {
            if (Falling) return false;
            float dist = delta.magnitude;
            if (dist < 1e-5f) return true;
            Vector3 he = HalfExtents;
            // lifted a little and shrunk so the floor it rests on and walls it touches sideways don't count
            Vector3 c = Center + Vector3.up * 0.03f;
            Vector3 castHe = new(he.x - 0.02f, he.y - 0.04f, he.z - 0.02f);
            var hits = Physics.BoxCastAll(c, castHe, delta / dist, transform.rotation, dist + 0.02f, Layers.World, QueryTriggerInteraction.Ignore);
            foreach (var h in hits)
            {
                if (h.collider.transform.IsChildOf(transform)) continue;
                if (ignore != null && h.collider.transform.IsChildOf(ignore)) continue;
                return false;
            }
            transform.position += delta;
            Physics.SyncTransforms();
            _dirty = 1f;
            if (!Supported()) StartFalling();
            return true;
        }

        /// <summary>Carried by something (a forklift): put it here. No collision checks: the carrier does those.</summary>
        public void SetCarriedPose(Vector3 pos, Quaternion rot)
        {
            transform.SetPositionAndRotation(pos, rot);
            Falling = false;
            _fallSpeed = 0f;
            _dirty = 1f;
        }

        /// <summary>Let go by a carrier: falls if nothing (but 'ignore') holds it up.</summary>
        public void Release()
        {
            Physics.SyncTransforms();
            if (!Supported()) StartFalling();
        }

        /// <summary>Something other than 'ignore' (and the block itself) is right under the middle of the block.</summary>
        public bool SupportedIgnoring(Transform ignore)
        {
            Vector3 he = HalfExtents;
            Vector3 small = new(he.x * 0.25f, 0.02f, he.z * 0.25f);
            foreach (var h in Physics.BoxCastAll(Center, small, Vector3.down, transform.rotation, he.y + 0.06f, Layers.World, QueryTriggerInteraction.Ignore))
            {
                var t = h.collider.transform;
                if (t.IsChildOf(transform) || (ignore != null && t.IsChildOf(ignore))) continue;
                return true;
            }
            return false;
        }

        /// <summary>Something under the middle of the block holds it up.</summary>
        bool Supported()
        {
            Vector3 he = HalfExtents;
            Vector3 c = Center;
            Vector3 small = new(he.x * 0.25f, 0.02f, he.z * 0.25f);
            var hits = Physics.BoxCastAll(c, small, Vector3.down, transform.rotation, he.y + 0.06f, Layers.World, QueryTriggerInteraction.Ignore);
            foreach (var h in hits)
                if (!h.collider.transform.IsChildOf(transform)) return true;
            return false;
        }

        void StartFalling()
        {
            Falling = true;
            Grabbed = false;
            _fallSpeed = 0f;
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (!Authority)
            {
                if (_hasNet)
                {
                    float k = 1f - Mathf.Exp(-18f * dt);
                    transform.SetPositionAndRotation(Vector3.Lerp(transform.position, _netPos, k), Quaternion.Slerp(transform.rotation, _netRot, k));
                }
                return;
            }

            if (Falling)
            {
                _fallSpeed = Mathf.Min(_fallSpeed + 22f * dt, 30f);
                float step = _fallSpeed * dt;
                Vector3 he = HalfExtents;
                Vector3 castHe = new(he.x - 0.02f, he.y - 0.02f, he.z - 0.02f);
                float best = step;
                bool landed = false;
                foreach (var h in Physics.BoxCastAll(Center, castHe, Vector3.down, transform.rotation, step + 0.02f, Layers.World, QueryTriggerInteraction.Ignore))
                {
                    if (h.collider.transform.IsChildOf(transform)) continue;
                    if (h.distance <= 0f) continue; // already overlapping (started inside): ignore
                    float d = Mathf.Max(0f, h.distance - 0.02f);
                    if (d < best) { best = d; landed = true; }
                }
                transform.position += Vector3.down * best;
                Physics.SyncTransforms();
                _dirty = 1f;
                if (landed) { Falling = false; _fallSpeed = 0f; }
                if (transform.position.y < -60f) ResetBlock();
            }
        }

        // ------------------------------------------------------------------ network

        static float _sendTimer;

        /// <summary>Called every frame by Game on the human's machine: streams recently moved blocks.</summary>
        public static void SendUpdates(float dt)
        {
            _sendTimer -= dt;
            if (_sendTimer > 0f) return;
            _sendTimer = 1f / 20f;
            int count = 0;
            foreach (var p in All) if (p._dirty > 0f) count++;
            if (count == 0) return;
            using var w = Net.Writer(8 + count * 36);
            w.WriteValueSafe((ushort)count);
            foreach (var p in All)
            {
                if (p._dirty <= 0f) continue;
                p._dirty -= 1f / 20f;
                w.WriteValueSafe(p.Id);
                w.WriteValueSafe(p.transform.position);
                w.WriteValueSafe(p.transform.rotation);
            }
            Net.Send(Msg, w, reliable: false);
        }

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out ushort count);
            for (int i = 0; i < count; i++)
            {
                r.ReadValueSafe(out int id);
                r.ReadValueSafe(out Vector3 pos);
                r.ReadValueSafe(out Quaternion rot);
                var p = Find(id);
                if (p == null) continue;
                p._netPos = pos;
                p._netRot = rot;
                p._hasNet = true;
            }
        }

        public static Pushable Find(int id)
        {
            foreach (var p in All) if (p.Id == id) return p;
            return null;
        }

        /// <summary>Resets every block and numbers them identically on both machines (by starting position).</summary>
        public static void PrepareAll()
        {
            All.Sort((a, b) => WorldIds.Compare(a._startPos, b._startPos));
            for (int i = 0; i < All.Count; i++)
            {
                All[i].ResetBlock();
                All[i].Id = i;
            }
        }

        void OnDrawGizmosSelected()
        {
            var box = GetComponent<BoxCollider>();
            if (box == null) return;
            Gizmos.color = new Color(1f, 0.8f, 0.1f, 0.6f);
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawWireCube(box.center, box.size * 1.02f);
        }
    }

    /// <summary>Stable ordering of world objects so both players agree on ids.</summary>
    public static class WorldIds
    {
        public static int Compare(Vector3 a, Vector3 b)
        {
            int c = Mathf.RoundToInt(a.x * 100).CompareTo(Mathf.RoundToInt(b.x * 100));
            if (c != 0) return c;
            c = Mathf.RoundToInt(a.y * 100).CompareTo(Mathf.RoundToInt(b.y * 100));
            if (c != 0) return c;
            return Mathf.RoundToInt(a.z * 100).CompareTo(Mathf.RoundToInt(b.z * 100));
        }
    }
}
