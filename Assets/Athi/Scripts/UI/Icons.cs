using System;
using System.Collections.Generic;
using UnityEngine;

namespace Athi
{
    /// <summary>Icons drawn from signed-distance shapes at runtime (no image assets, no text).</summary>
    public static class Icons
    {
        static readonly Dictionary<string, Sprite> Cache = new();

        public static Sprite Dot => Get("dot", 64, p => Circle(p, Vector2.zero, 0.8f));
        public static Sprite Ring => Get("ring", 64, p => Mathf.Abs(Circle(p, Vector2.zero, 0.75f)) - 0.12f);
        public static Sprite Play => Get("play", 128, p => Triangle(p, new Vector2(-0.45f, -0.6f), new Vector2(-0.45f, 0.6f), new Vector2(0.62f, 0f)));
        public static Sprite Close => Get("close", 128, p => Mathf.Min(
            Segment(p, new Vector2(-0.55f, -0.55f), new Vector2(0.55f, 0.55f)) - 0.13f,
            Segment(p, new Vector2(-0.55f, 0.55f), new Vector2(0.55f, -0.55f)) - 0.13f));
        public static Sprite Copy => Get("copy", 128, p => Mathf.Min(
            Mathf.Abs(Box(p, new Vector2(-0.15f, 0.15f), new Vector2(0.42f, 0.42f), 0.08f)) - 0.07f,
            Mathf.Abs(Box(p, new Vector2(0.18f, -0.18f), new Vector2(0.42f, 0.42f), 0.08f)) - 0.07f));
        public static Sprite Swap => Get("swap", 128, p =>
        {
            float a = Mathf.Min(Segment(p, new Vector2(-0.6f, 0.3f), new Vector2(0.5f, 0.3f)) - 0.08f,
                Triangle(p, new Vector2(0.35f, 0.55f), new Vector2(0.35f, 0.05f), new Vector2(0.7f, 0.3f)));
            float b = Mathf.Min(Segment(p, new Vector2(0.6f, -0.3f), new Vector2(-0.5f, -0.3f)) - 0.08f,
                Triangle(p, new Vector2(-0.35f, -0.05f), new Vector2(-0.35f, -0.55f), new Vector2(-0.7f, -0.3f)));
            return Mathf.Min(a, b);
        });

        /// <summary>Person silhouette (the human).</summary>
        public static Sprite Human => Get("human", 128, p => Mathf.Min(
            Circle(p, new Vector2(0, 0.45f), 0.27f),
            Box(p, new Vector2(0, -0.42f), new Vector2(0.48f, 0.4f), 0.32f)));

        /// <summary>Microchip (the AI).</summary>
        public static Sprite Chip => Get("chip", 128, p =>
        {
            float body = Mathf.Abs(Box(p, Vector2.zero, new Vector2(0.5f, 0.5f), 0.1f)) - 0.07f;
            float core = Box(p, Vector2.zero, new Vector2(0.2f, 0.2f), 0.04f);
            float pins = 9f;
            for (int i = -1; i <= 1; i++)
            {
                float o = i * 0.28f;
                pins = Mathf.Min(pins, Segment(p, new Vector2(o, 0.62f), new Vector2(o, 0.85f)) - 0.06f);
                pins = Mathf.Min(pins, Segment(p, new Vector2(o, -0.62f), new Vector2(o, -0.85f)) - 0.06f);
                pins = Mathf.Min(pins, Segment(p, new Vector2(0.62f, o), new Vector2(0.85f, o)) - 0.06f);
                pins = Mathf.Min(pins, Segment(p, new Vector2(-0.62f, o), new Vector2(-0.85f, o)) - 0.06f);
            }
            return Mathf.Min(body, Mathf.Min(core, pins));
        });

        /// <summary>Open hand (push).</summary>
        public static Sprite Hand => Get("hand", 128, p =>
        {
            float palm = Box(p, new Vector2(0, -0.3f), new Vector2(0.4f, 0.36f), 0.18f);
            float f = 9f;
            for (int i = 0; i < 4; i++)
            {
                float x = -0.3f + i * 0.2f;
                float top = 0.55f + (i == 1 || i == 2 ? 0.15f : 0f);
                f = Mathf.Min(f, Segment(p, new Vector2(x, -0.1f), new Vector2(x, top)) - 0.085f);
            }
            float thumb = Segment(p, new Vector2(-0.35f, -0.35f), new Vector2(-0.7f, 0.05f)) - 0.09f;
            return Mathf.Min(palm, Mathf.Min(f, thumb));
        });

        /// <summary>Grab: a ledge line with two hands hooked over it, and an up arrow.</summary>
        public static Sprite Grab => Get("grab", 128, p =>
        {
            float ledge = Segment(p, new Vector2(-0.8f, -0.35f), new Vector2(0.8f, -0.35f)) - 0.07f;
            float hookL = Mathf.Abs(Circle(p, new Vector2(-0.38f, -0.35f), 0.2f)) - 0.07f;
            hookL = Mathf.Max(hookL, -(p.y + 0.35f)); // top half of the ring = fingers curled over
            float hookR = Mathf.Abs(Circle(p, new Vector2(0.38f, -0.35f), 0.2f)) - 0.07f;
            hookR = Mathf.Max(hookR, -(p.y + 0.35f));
            float arrow = Mathf.Min(Segment(p, new Vector2(0, 0.0f), new Vector2(0, 0.75f)) - 0.07f,
                Triangle(p, new Vector2(-0.25f, 0.5f), new Vector2(0.25f, 0.5f), new Vector2(0f, 0.85f)));
            return Mathf.Min(Mathf.Min(ledge, arrow), Mathf.Min(hookL, hookR));
        });

        /// <summary>Security camera: a box body with a lens and a little mount.</summary>
        public static Sprite CameraIcon => Get("camera", 128, p =>
        {
            float body = Box(p, new Vector2(-0.12f, 0.05f), new Vector2(0.5f, 0.3f), 0.1f);
            float lens = Triangle(p, new Vector2(0.3f, 0.05f), new Vector2(0.75f, 0.32f), new Vector2(0.75f, -0.22f));
            float mount = Segment(p, new Vector2(-0.3f, -0.25f), new Vector2(-0.3f, -0.7f)) - 0.08f;
            float plate = Segment(p, new Vector2(-0.6f, -0.72f), new Vector2(0.0f, -0.72f)) - 0.07f;
            float dot = Circle(p, new Vector2(-0.38f, 0.15f), 0.08f);
            return Mathf.Max(Mathf.Min(Mathf.Min(body, lens), Mathf.Min(mount, plate)), -dot);
        });

        /// <summary>A soda can with a band around it.</summary>
        public static Sprite Soda => Get("soda", 128, p =>
        {
            float can = Box(p, new Vector2(0, -0.02f), new Vector2(0.4f, 0.68f), 0.14f);
            float top = Segment(p, new Vector2(-0.22f, 0.78f), new Vector2(0.22f, 0.78f)) - 0.06f;
            float cut = Box(p, new Vector2(0, 0.02f), new Vector2(0.5f, 0.07f), 0f); // a stripe across the label
            return Mathf.Max(Mathf.Min(can, top), -cut);
        });

        static float DoorFrame(Vector2 p)
        {
            float frame = Mathf.Abs(Box(p, new Vector2(0, -0.04f), new Vector2(0.64f, 0.8f), 0.05f)) - 0.06f;
            return Mathf.Max(frame, -0.78f - p.y); // no sill
        }

        /// <summary>A double door, shut.</summary>
        public static Sprite DoorClosed => Get("doorclosed", 128, p => Mathf.Min(DoorFrame(p),
            Mathf.Min(Box(p, new Vector2(-0.26f, -0.12f), new Vector2(0.21f, 0.6f), 0.03f),
                      Box(p, new Vector2(0.26f, -0.12f), new Vector2(0.21f, 0.6f), 0.03f))));

        /// <summary>A double door, slid open (arrows pointing apart).</summary>
        public static Sprite DoorOpen => Get("dooropen", 128, p =>
        {
            float panels = Mathf.Min(Box(p, new Vector2(-0.46f, -0.12f), new Vector2(0.07f, 0.6f), 0.02f),
                                     Box(p, new Vector2(0.46f, -0.12f), new Vector2(0.07f, 0.6f), 0.02f));
            float arrows = Mathf.Min(
                Mathf.Min(Segment(p, new Vector2(-0.08f, -0.1f), new Vector2(-0.22f, -0.1f)) - 0.05f,
                          Triangle(p, new Vector2(-0.18f, 0.06f), new Vector2(-0.18f, -0.26f), new Vector2(-0.34f, -0.1f))),
                Mathf.Min(Segment(p, new Vector2(0.08f, -0.1f), new Vector2(0.22f, -0.1f)) - 0.05f,
                          Triangle(p, new Vector2(0.18f, 0.06f), new Vector2(0.18f, -0.26f), new Vector2(0.34f, -0.1f))));
            return Mathf.Min(DoorFrame(p), Mathf.Min(panels, arrows));
        });

        static float Padlock(Vector2 p, float shackleLift, bool open)
        {
            float body = Box(p, new Vector2(0, -0.3f), new Vector2(0.48f, 0.38f), 0.1f);
            Vector2 c = new(0, 0.22f + shackleLift);
            float arc = Mathf.Abs(Circle(p, c, 0.28f)) - 0.075f;
            arc = Mathf.Max(arc, c.y - p.y); // top half
            float legL = Segment(p, new Vector2(-0.28f, c.y), new Vector2(-0.28f, 0f)) - 0.075f;
            float legR = Segment(p, new Vector2(0.28f, c.y), new Vector2(0.28f, open ? c.y - 0.12f : 0f)) - 0.075f;
            float shackle = Mathf.Min(arc, Mathf.Min(legL, legR));
            float hole = Mathf.Min(Circle(p, new Vector2(0, -0.24f), 0.09f), Box(p, new Vector2(0, -0.4f), new Vector2(0.04f, 0.12f), 0f));
            return Mathf.Max(Mathf.Min(body, shackle), -hole);
        }

        /// <summary>A shut padlock (locked).</summary>
        public static Sprite Lock => Get("lock", 128, p => Padlock(p, 0f, false));
        /// <summary>An open padlock (unlocked).</summary>
        public static Sprite Unlock => Get("unlock", 128, p => Padlock(p, 0.2f, true));

        /// <summary>A forklift seen from the side: body, cab, mast and forks.</summary>
        public static Sprite Forklift => Get("forklift", 128, p =>
        {
            float body = Box(p, new Vector2(-0.2f, -0.28f), new Vector2(0.42f, 0.22f), 0.06f);
            float cab = Mathf.Max(Mathf.Abs(Box(p, new Vector2(-0.24f, 0.2f), new Vector2(0.3f, 0.32f), 0.05f)) - 0.055f, -0.1f - p.y + 0.06f);
            float mast = Segment(p, new Vector2(0.36f, -0.56f), new Vector2(0.36f, 0.72f)) - 0.06f;
            float forks = Segment(p, new Vector2(0.36f, -0.6f), new Vector2(0.86f, -0.6f)) - 0.05f;
            float wheels = Mathf.Min(Circle(p, new Vector2(-0.44f, -0.55f), 0.17f), Circle(p, new Vector2(0.1f, -0.55f), 0.17f));
            float gap = Mathf.Min(Circle(p, new Vector2(-0.44f, -0.55f), 0.24f), Circle(p, new Vector2(0.1f, -0.55f), 0.24f));
            float shape = Mathf.Max(Mathf.Min(Mathf.Min(body, cab), Mathf.Min(mast, forks)), -gap);
            return Mathf.Min(shape, wheels);
        });

        /// <summary>Bridge pad: a plank on a hinge, with an arrow swinging it up flat.</summary>
        public static Sprite Bridge => Get("bridge", 128, p =>
        {
            Vector2 h = new(-0.55f, 0.05f);
            float plank = Segment(p, h, new Vector2(0.8f, 0.05f)) - 0.09f;
            float pin = Circle(p, h, 0.15f);
            float post = Segment(p, h, new Vector2(-0.55f, -0.85f)) - 0.07f;
            // arc swinging up from hanging to flat (lower-right quarter round the hinge), arrow head at its end
            Vector2 q = p - h;
            float arc = Mathf.Max(Mathf.Abs(q.magnitude - 0.62f) - 0.06f, Mathf.Max(-q.x, q.y + 0.25f));
            float head = Triangle(p, new Vector2(0.14f, -0.26f), new Vector2(-0.11f, -0.14f), new Vector2(0.1f, 0.0f));
            return Mathf.Min(Mathf.Min(plank, pin), Mathf.Min(post, Mathf.Min(arc, head)));
        });

        /// <summary>A thick ring (health meter).</summary>
        public static Sprite ThickRing => Get("thickring", 256, p => Mathf.Abs(Circle(p, Vector2.zero, 0.82f)) - 0.13f);

        /// <summary>A soft filled disc (marker backdrop).</summary>
        public static Sprite Disc => Get("disc", 128, p => Circle(p, Vector2.zero, 0.92f));

        /// <summary>Soft edge darkening for the hurt flash (transparent middle).</summary>
        public static Sprite Vignette => Get("vignette", 128, p => (0.5f - Mathf.Clamp01((p.magnitude - 0.55f) / 0.75f)) / 64f);

        /// <summary>Four corner brackets (hack cursor / target).</summary>
        public static Sprite Brackets => Get("brackets", 64, BracketsSdf);

        static float BracketsSdf(Vector2 p)
        {
            Vector2 q = new(Mathf.Abs(p.x), Mathf.Abs(p.y));
            float a = Segment(q, new Vector2(0.85f, 0.85f), new Vector2(0.4f, 0.85f));
            float b = Segment(q, new Vector2(0.85f, 0.85f), new Vector2(0.85f, 0.4f));
            float dot = Circle(p, Vector2.zero, 0.12f);
            return Mathf.Min(Mathf.Min(a, b) - 0.08f, dot);
        }

        public static Sprite RoundRect => Get("roundrect", 64, p => Box(p, Vector2.zero, new Vector2(0.98f, 0.98f), 0.45f), border: true);

        /// <summary>Raw texture of the hack cursor (for Cursor.SetCursor).</summary>
        public static Texture2D CursorTexture(Color color)
        {
            const int n = 32;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "HackCursor", filterMode = FilterMode.Bilinear };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    var p = new Vector2((x + 0.5f) / n * 2 - 1, (y + 0.5f) / n * 2 - 1);
                    float a = Mathf.Clamp01(0.5f - BracketsSdf(p) * n * 0.5f);
                    // dark outline so it reads on bright backgrounds
                    float o = Mathf.Clamp01(0.5f - (BracketsSdf(p) - 0.09f) * n * 0.5f);
                    Color c = Color.Lerp(new Color(0, 0, 0, o * 0.8f), color, a);
                    c.a = Mathf.Max(a, o * 0.8f);
                    px[y * n + x] = c;
                }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        // ------------------------------------------------------------------ rasteriser

        static Sprite Get(string key, int size, Func<Vector2, float> sdf, bool border = false)
        {
            if (Cache.TryGetValue(key, out var s) && s != null) return s;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = key, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    var p = new Vector2((x + 0.5f) / size * 2 - 1, (y + 0.5f) / size * 2 - 1);
                    float a = Mathf.Clamp01(0.5f - sdf(p) * size * 0.5f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255));
                }
            t.SetPixels32(px);
            t.Apply(false, true);
            var b = border ? new Vector4(size * 0.3f, size * 0.3f, size * 0.3f, size * 0.3f) : Vector4.zero;
            s = Sprite.Create(t, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, b);
            s.name = key;
            Cache[key] = s;
            return s;
        }

        static float Circle(Vector2 p, Vector2 c, float r) => (p - c).magnitude - r;

        static float Box(Vector2 p, Vector2 c, Vector2 b, float r)
        {
            Vector2 d = new Vector2(Mathf.Abs(p.x - c.x), Mathf.Abs(p.y - c.y)) - b + new Vector2(r, r);
            return new Vector2(Mathf.Max(d.x, 0), Mathf.Max(d.y, 0)).magnitude + Mathf.Min(Mathf.Max(d.x, d.y), 0) - r;
        }

        static float Segment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 pa = p - a, ba = b - a;
            float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Vector2.Dot(ba, ba));
            return (pa - ba * h).magnitude;
        }

        static float Triangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            // exact SDF of a triangle (Inigo Quilez)
            Vector2 e0 = b - a, e1 = c - b, e2 = a - c;
            Vector2 v0 = p - a, v1 = p - b, v2 = p - c;
            Vector2 pq0 = v0 - e0 * Mathf.Clamp01(Vector2.Dot(v0, e0) / Vector2.Dot(e0, e0));
            Vector2 pq1 = v1 - e1 * Mathf.Clamp01(Vector2.Dot(v1, e1) / Vector2.Dot(e1, e1));
            Vector2 pq2 = v2 - e2 * Mathf.Clamp01(Vector2.Dot(v2, e2) / Vector2.Dot(e2, e2));
            float s = Mathf.Sign(e0.x * e2.y - e0.y * e2.x);
            Vector2 d = Vector2.Min(Vector2.Min(
                new Vector2(Vector2.Dot(pq0, pq0), s * (v0.x * e0.y - v0.y * e0.x)),
                new Vector2(Vector2.Dot(pq1, pq1), s * (v1.x * e1.y - v1.y * e1.x))),
                new Vector2(Vector2.Dot(pq2, pq2), s * (v2.x * e2.y - v2.y * e2.x)));
            return -Mathf.Sqrt(d.x) * Mathf.Sign(d.y);
        }
    }

    /// <summary>Swaps the OS cursor for red hack brackets while the AI hovers a device.</summary>
    public static class HudCursor
    {
        static Texture2D _tex;
        static bool _on;

        public static void Set(bool hacking)
        {
            if (hacking == _on) return;
            _on = hacking;
            if (hacking)
            {
                if (_tex == null) _tex = Icons.CursorTexture(new Color(1f, 0.2f, 0.25f));
                Cursor.SetCursor(_tex, new Vector2(16, 16), CursorMode.Auto);
            }
            else Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
        }
    }
}
