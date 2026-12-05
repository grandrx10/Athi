using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// The streak the AI leaves when it jumps through the network: a stream of glowing 0s and 1s along the
    /// path plus red afterimages of the AI's "eye" that pop in as it passes and fade out. Seen by both players.
    /// </summary>
    public class DataTrail : MonoBehaviour
    {
        public const string Msg = "athi.trl";

        struct Glyph
        {
            public Vector3 pos, vel;
            public float born, life, size, flip;
            public int kind; // 0 = '0', 1 = '1', 2 = afterimage
        }

        static Material _mat;
        static Texture2D _atlas;

        readonly List<Glyph> _glyphs = new();
        Mesh _mesh;
        float _t;
        float _end;
        readonly List<Vector3> _v = new();
        readonly List<Vector2> _uv = new();
        readonly List<Color> _c = new();
        readonly List<int> _tri = new();

        /// <summary>Spawns locally (and on the partner's screen if 'broadcast').</summary>
        public static void Spawn(Vector3 a, Vector3 ctrl, Vector3 b, float duration, bool broadcast)
        {
            var go = new GameObject("DataTrail");
            var trail = go.AddComponent<DataTrail>();
            trail.Init(a, ctrl, b, duration);
            if (broadcast && Net.Online)
            {
                using var w = Net.Writer(64);
                w.WriteValueSafe(a);
                w.WriteValueSafe(ctrl);
                w.WriteValueSafe(b);
                w.WriteValueSafe(duration);
                Net.Send(Msg, w);
            }
        }

        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out Vector3 a);
            r.ReadValueSafe(out Vector3 c);
            r.ReadValueSafe(out Vector3 b);
            r.ReadValueSafe(out float d);
            Spawn(a, c, b, d, false);
        }

        public static Vector3 Bezier(Vector3 a, Vector3 c, Vector3 b, float t)
        {
            float it = 1f - t;
            return it * it * a + 2f * it * t * c + t * t * b;
        }

        void Init(Vector3 a, Vector3 ctrl, Vector3 b, float duration)
        {
            EnsureMaterial();
            float len = Vector3.Distance(a, ctrl) + Vector3.Distance(ctrl, b);
            int digits = Mathf.Clamp(Mathf.RoundToInt(len * 14f), 24, 320);
            for (int i = 0; i < digits; i++)
            {
                float u = (i + Random.value) / digits;
                Vector3 p = Bezier(a, ctrl, b, u);
                Vector3 jitter = Random.insideUnitSphere * Mathf.Lerp(0.05f, 0.35f, Random.value * Random.value);
                _glyphs.Add(new Glyph
                {
                    pos = p + jitter,
                    vel = Random.insideUnitSphere * 0.25f + Vector3.up * 0.15f,
                    born = u * duration,
                    life = Random.Range(0.6f, 1.5f),
                    size = Random.Range(0.06f, 0.14f),
                    flip = Random.Range(0.05f, 0.25f),
                    kind = Random.value < 0.5f ? 0 : 1,
                });
            }
            int ghosts = Mathf.Clamp(Mathf.RoundToInt(len * 1.6f), 5, 22);
            for (int i = 0; i < ghosts; i++)
            {
                float u = (i + 0.5f) / ghosts;
                _glyphs.Add(new Glyph
                {
                    pos = Bezier(a, ctrl, b, u),
                    vel = Vector3.zero,
                    born = u * duration,
                    life = 0.55f,
                    size = 0.55f,
                    kind = 2,
                });
            }
            _end = duration + 1.6f;

            _mesh = new Mesh { name = "DataTrail" };
            _mesh.MarkDynamic();
            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var mr = gameObject.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        void LateUpdate()
        {
            _t += Time.deltaTime;
            if (_t > _end) { Destroy(gameObject); return; }
            var cam = Camera.main;
            if (cam == null) return;
            Vector3 right = cam.transform.right, up = cam.transform.up;

            _v.Clear(); _uv.Clear(); _c.Clear(); _tri.Clear();
            for (int i = 0; i < _glyphs.Count; i++)
            {
                var g = _glyphs[i];
                float age = _t - g.born;
                if (age < 0f || age > g.life) continue;
                float k = age / g.life;
                Vector3 p = g.pos + g.vel * age;
                Color col;
                float size = g.size;
                int cell;
                if (g.kind == 2)
                {
                    // afterimage: pops big and bright red, shrinks and fades
                    float a = (1f - k) * (1f - k);
                    col = new Color(1f, 0.1f, 0.14f) * (1.6f * a);
                    size *= Mathf.Lerp(1.15f, 0.6f, k);
                    cell = 2;
                }
                else
                {
                    // digits: white-hot when spawned, cooling to red, flickering between 0 and 1
                    float a = k < 0.1f ? k / 0.1f : 1f - (k - 0.1f) / 0.9f;
                    Color hot = new(1f, 0.92f, 0.95f), cold = new(1f, 0.08f, 0.12f);
                    col = Color.Lerp(hot, cold, Mathf.Clamp01(k * 2.5f)) * (1.3f * a);
                    cell = (g.kind + (int)(age / g.flip)) & 1;
                }
                AddQuad(p, right * size, up * size, cell, col);
            }
            _mesh.Clear();
            _mesh.SetVertices(_v);
            _mesh.SetUVs(0, _uv);
            _mesh.SetColors(_c);
            _mesh.SetTriangles(_tri, 0);
            _mesh.bounds = new Bounds(cam.transform.position, Vector3.one * 2000f);
        }

        void AddQuad(Vector3 p, Vector3 r, Vector3 u, int cell, Color c)
        {
            int i = _v.Count;
            _v.Add(p - r - u); _v.Add(p - r + u); _v.Add(p + r + u); _v.Add(p + r - u);
            float u0 = cell / 3f, u1 = (cell + 1) / 3f;
            _uv.Add(new Vector2(u0, 0)); _uv.Add(new Vector2(u0, 1)); _uv.Add(new Vector2(u1, 1)); _uv.Add(new Vector2(u1, 0));
            _c.Add(c); _c.Add(c); _c.Add(c); _c.Add(c);
            _tri.Add(i); _tri.Add(i + 1); _tri.Add(i + 2);
            _tri.Add(i); _tri.Add(i + 2); _tri.Add(i + 3);
        }

        // ------------------------------------------------------------------ atlas: '0' | '1' | afterimage eye

        static readonly string[] Zero =
        {
            ".###.",
            "#...#",
            "#..##",
            "#.#.#",
            "##..#",
            "#...#",
            ".###.",
        };
        static readonly string[] One =
        {
            "..#..",
            ".##..",
            "..#..",
            "..#..",
            "..#..",
            "..#..",
            ".###.",
        };

        static void EnsureMaterial()
        {
            if (_mat != null) return;
            const int cell = 32;
            _atlas = new Texture2D(cell * 3, cell, TextureFormat.RGBA32, false)
            {
                name = "DigitsAtlas", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color[cell * 3 * cell];
            DrawGlyph(px, cell, 0, Zero);
            DrawGlyph(px, cell, 1, One);
            // afterimage: a diamond eye with a bright pupil, soft edges
            for (int y = 0; y < cell; y++)
                for (int x = 0; x < cell; x++)
                {
                    float dx = (x + 0.5f) / cell * 2 - 1, dy = (y + 0.5f) / cell * 2 - 1;
                    float diamond = Mathf.Abs(dx) * 0.75f + Mathf.Abs(dy) * 1.25f;
                    float ring = Mathf.Clamp01(1f - Mathf.Abs(diamond - 0.75f) * 9f);
                    float pupil = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy) * 4f);
                    float glow = Mathf.Clamp01(1f - diamond) * 0.25f;
                    px[y * cell * 3 + cell * 2 + x] = new Color(1, 1, 1, Mathf.Clamp01(ring + pupil + glow));
                }
            _atlas.SetPixels(px);
            _atlas.Apply(false, true);
            var shader = Shader.Find("Athi/Digits");
            _mat = new Material(shader != null ? shader : Shader.Find("Sprites/Default")) { name = "DataTrail" };
            _mat.SetTexture("_MainTex", _atlas);
        }

        static void DrawGlyph(Color[] px, int cell, int index, string[] rows)
        {
            const int scale = 4; // 5x7 glyph -> 20x28 inside a 32x32 cell
            int ox = index * cell + (cell - 5 * scale) / 2, oy = (cell - 7 * scale) / 2;
            for (int r = 0; r < 7; r++)
                for (int c = 0; c < 5; c++)
                {
                    if (rows[r][c] != '#') continue;
                    for (int sy = 0; sy < scale; sy++)
                        for (int sx = 0; sx < scale; sx++)
                        {
                            int x = ox + c * scale + sx;
                            int y = oy + (6 - r) * scale + sy; // texture rows go bottom-up
                            px[y * cell * 3 + x] = new Color(1, 1, 1, 1);
                        }
                }
        }
    }
}
