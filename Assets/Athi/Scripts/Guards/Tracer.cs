using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    /// <summary>Bullet tracers: a bright streak from the muzzle to where the bullet went, fading out fast, plus a muzzle flash.</summary>
    public class Tracer : MonoBehaviour
    {
        public const string Msg = "athi.sht";
        const float Life = 0.14f;

        static Material _mat;
        static readonly Stack<Tracer> Pool = new();

        LineRenderer _line;
        Transform _flash;
        float _t;

        static Material Mat
        {
            get
            {
                if (_mat != null) return _mat;
                var sh = Shader.Find("Athi/Tracer");
                if (sh == null) sh = Shader.Find("Sprites/Default");
                _mat = new Material(sh) { name = "Tracer" };
                return _mat;
            }
        }

        /// <summary>Draws a shot locally (and on the partner's screen if 'broadcast').</summary>
        public static void Spawn(Vector3 from, Vector3 to, bool broadcast)
        {
            Tracer t = null;
            while (t == null && Pool.Count > 0) t = Pool.Pop(); // skip any destroyed with an old scene
            if (t == null) t = Create();
            t.Show(from, to);
            if (broadcast && Net.Online)
            {
                using var w = Net.Writer(32);
                w.WriteValueSafe(from);
                w.WriteValueSafe(to);
                Net.Send(Msg, w, reliable: false);
            }
        }

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out Vector3 from);
            r.ReadValueSafe(out Vector3 to);
            Spawn(from, to, false);
        }

        static Tracer Create()
        {
            var go = new GameObject("Tracer");
            go.layer = Layers.Player;
            var t = go.AddComponent<Tracer>();
            t._line = go.AddComponent<LineRenderer>();
            t._line.sharedMaterial = Mat;
            t._line.positionCount = 2;
            t._line.useWorldSpace = true;
            t._line.numCapVertices = 2;
            t._line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            t._line.receiveShadows = false;
            t._line.textureMode = LineTextureMode.Stretch;

            var flash = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(flash.GetComponent<Collider>());
            flash.name = "Flash";
            flash.layer = Layers.Player;
            flash.transform.SetParent(go.transform, false);
            var fr = flash.GetComponent<Renderer>();
            fr.sharedMaterial = Palette.Toon(new Color(1f, 0.85f, 0.4f), new Color(1f, 0.7f, 0.2f) * 3f);
            fr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            t._flash = flash.transform;
            return t;
        }

        void Show(Vector3 from, Vector3 to)
        {
            gameObject.SetActive(true);
            _t = 0f;
            _line.SetPosition(0, from);
            _line.SetPosition(1, to);
            _flash.position = from;
            Apply();
        }

        void Update()
        {
            _t += Time.deltaTime;
            if (_t >= Life)
            {
                gameObject.SetActive(false);
                Pool.Push(this);
                return;
            }
            Apply();
        }

        void Apply()
        {
            float k = 1f - _t / Life;
            var hot = new Color(1f, 0.92f, 0.55f, k);
            var tail = new Color(1f, 0.6f, 0.25f, k * 0.35f);
            _line.startColor = hot;
            _line.endColor = tail;
            _line.startWidth = 0.035f;
            _line.endWidth = 0.02f;

            // muzzle flash: a little hot blob, gone after a couple of frames
            bool flash = _t < 0.05f;
            _flash.gameObject.SetActive(flash);
            if (flash) _flash.localScale = Vector3.one * Random.Range(0.08f, 0.13f);
        }
    }
}
