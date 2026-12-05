using System.Collections.Generic;
using UnityEngine;

namespace Athi
{
    /// <summary>Shared cartoony materials (Athi/Toon), cached by colour.</summary>
    public static class Palette
    {
        static readonly Dictionary<(Color, Color), Material> Cache = new();
        static Shader _toon;

        public static Shader ToonShader
        {
            get
            {
                if (_toon == null) _toon = Shader.Find("Athi/Toon");
                if (_toon == null) _toon = Shader.Find("Universal Render Pipeline/Lit");
                return _toon;
            }
        }

        public static Material Toon(Color color) => Toon(color, Color.black);

        public static Material Toon(Color color, Color emission)
        {
            if (Cache.TryGetValue((color, emission), out var m) && m != null) return m;
            m = new Material(ToonShader) { name = "Toon " + ColorUtility.ToHtmlStringRGB(color) };
            m.SetColor("_BaseColor", color);
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", emission);
            Cache[(color, emission)] = m;
            return m;
        }

        /// <summary>Toon material with a soft two-tone checker, tiled once per 'tile' metres via world-size UV scaling.</summary>
        public static Material Checker(Color a, Color b, Vector2 tiling)
        {
            var m = new Material(ToonShader) { name = "Toon Checker" };
            m.SetColor("_BaseColor", Color.white);
            m.SetTexture("_BaseMap", CheckerTexture(a, b));
            m.SetTextureScale("_BaseMap", tiling);
            return m;
        }

        static Texture2D CheckerTexture(Color a, Color b)
        {
            const int n = 64;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "Checker", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, anisoLevel = 4 };
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    bool on = (x < n / 2) ^ (y < n / 2);
                    Color c = on ? a : b;
                    // thin darker grout line
                    if (x == 0 || y == 0) c *= 0.9f;
                    c.a = 1;
                    px[y * n + x] = c;
                }
            t.SetPixels(px);
            t.Apply(true);
            return t;
        }
    }
}
