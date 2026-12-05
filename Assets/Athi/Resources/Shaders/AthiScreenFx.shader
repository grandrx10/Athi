// Full-screen effects for the AI player (used by a URP "Full Screen Pass Renderer Feature").
// Driven by global floats set from ScreenFx.cs:
//   _AthiHackFx  0..1  zooming through the network: radial streak + red afterimages + data bands
//   _AthiCamFx   0..1  looking through a security camera: fisheye, CCTV grade, scanlines, REC dot
//   _AthiStatic  0..1  burst of static (arriving in / leaving a device)
Shader "Athi/ScreenFx"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off
        Blend Off

        Pass
        {
            Name "ScreenFx"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            // globals (not material properties)
            float _AthiHackFx;
            float _AthiCamFx;
            float _AthiStatic;

            float Hash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            half3 Sample(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv).rgb;
            }

            float Box(float2 p, float2 b)
            {
                float2 d = abs(p) - b;
                return length(max(d, 0)) + min(max(d.x, d.y), 0);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float aspect = _ScreenParams.x / _ScreenParams.y;
                float t = _Time.y;

                float cam = saturate(_AthiCamFx);
                float hack = saturate(_AthiHackFx);

                // ---------------- camera lens (fisheye) ----------------
                float2 cc = uv * 2 - 1;
                float r2 = dot(cc, cc);
                float2 lensUv = (cc * (1 + 0.14 * r2 * cam) / (1 + 0.14 * cam * 0.5)) * 0.5 + 0.5;
                // slight horizontal jitter lines
                float jitterRow = floor(uv.y * 90 + floor(t * 8) * 13);
                lensUv.x += (Hash(float2(jitterRow, floor(t * 12))) - 0.5) * 0.004 * cam * step(0.93, Hash(float2(jitterRow, 3.1)));

                half3 col;
                if (cam > 0.001)
                {
                    float2 dir = (lensUv - 0.5) * 0.006 * cam;
                    col.r = Sample(lensUv + dir).r;
                    col.g = Sample(lensUv).g;
                    col.b = Sample(lensUv - dir).b;
                }
                else col = Sample(uv);

                // ---------------- hack transit: zoom streaks + red afterimages ----------------
                if (hack > 0.001)
                {
                    float2 c = lensUv - 0.5;
                    half3 acc = 0;
                    [unroll] for (int i = 0; i < 8; i++)
                    {
                        float s = 1 - hack * 0.16 * (i / 7.0);
                        acc += Sample(0.5 + c * s);
                    }
                    acc /= 8;
                    // afterimages: echoes of the frame trailing outward, tinted red
                    half3 g1 = Sample(0.5 + c * (1 - 0.07 * hack));
                    half3 g2 = Sample(0.5 + c * (1 - 0.15 * hack));
                    half3 g3 = Sample(0.5 + c * (1 - 0.26 * hack));
                    half ghost = dot(g1, 0.33) * 0.5 + dot(g2, 0.33) * 0.35 + dot(g3, 0.33) * 0.25;
                    col = lerp(col, acc, hack * 0.85);
                    col = lerp(col, col * half3(1.0, 0.55, 0.6), hack * 0.5);
                    col += half3(1.0, 0.08, 0.12) * ghost * hack * 0.9;
                    // horizontal data bands racing past
                    float band = step(0.92, Hash(float2(floor(uv.y * 40), floor(t * 20))));
                    col += half3(1.0, 0.2, 0.25) * band * hack * 0.35;
                    // vignette pulls focus to the centre
                    col *= 1 - smoothstep(0.2, 0.75, length(c)) * hack * 0.7;
                }

                // ---------------- security camera grade ----------------
                if (cam > 0.001)
                {
                    half lum = dot(col, half3(0.299, 0.587, 0.114));
                    half3 cctv = lum * half3(0.72, 1.0, 0.86) * 1.1 + half3(0.02, 0.04, 0.03);
                    half3 graded = lerp(col, cctv, 0.78);

                    // scanlines + rolling bright band
                    float scan = 0.86 + 0.14 * sin(uv.y * _ScreenParams.y * 1.2);
                    float roll = frac(uv.y * 0.6 - t * 0.12);
                    float rollBand = smoothstep(0.0, 0.04, roll) * (1 - smoothstep(0.04, 0.12, roll));
                    graded *= scan;
                    graded += rollBand * 0.06;

                    // grain
                    float n = Hash(uv * _ScreenParams.xy + frac(t * 37.0) * 100);
                    graded += (n - 0.5) * 0.09;

                    // vignette & black outside the bent lens
                    graded *= 1 - smoothstep(0.55, 1.35, length(cc)) * 0.85;
                    float outside = step(1, max(abs(lensUv.x - 0.5), abs(lensUv.y - 0.5)) * 2);
                    graded *= 1 - outside;

                    // corner brackets (aspect-correct, 4% in from the edges)
                    float2 p = float2((uv.x - 0.5) * aspect, uv.y - 0.5);
                    float2 corner = float2(0.5 * aspect - 0.06, 0.44);
                    float2 q = abs(p) - corner;           // >0 beyond the bracket corner
                    float arm = 0.07, thick = 0.004;
                    float bx = step(abs(q.y), thick) * step(-arm, q.x) * step(q.x, thick);
                    float by = step(abs(q.x), thick) * step(-arm, q.y) * step(q.y, thick);
                    float bracket = saturate(bx + by);

                    // blinking REC dot, top-left
                    float2 dotPos = float2(-0.5 * aspect + 0.11, 0.38);
                    float dotMask = 1 - smoothstep(0.012, 0.015, length(p - dotPos));
                    float blink = step(0.45, frac(t * 0.9));

                    // centre reticle: small open square
                    float ret = abs(Box(p, float2(0.018, 0.018)));
                    float reticle = 1 - smoothstep(0.0015, 0.003, ret);

                    graded = lerp(graded, half3(0.85, 1.0, 0.9), bracket * 0.8);
                    graded = lerp(graded, half3(0.85, 1.0, 0.9), reticle * 0.6);
                    graded = lerp(graded, half3(1.0, 0.12, 0.1), dotMask * blink);

                    col = lerp(col, graded, cam);
                }

                // ---------------- static burst ----------------
                if (_AthiStatic > 0.001)
                {
                    float s = Hash(floor(uv * _ScreenParams.xy / 2) + frac(t * 61.0) * 1000);
                    float lines = step(0.5, Hash(float2(floor(uv.y * 120), floor(t * 30))));
                    half3 st = s * lerp(half3(1, 1, 1), half3(1, 0.3, 0.35), lines * 0.6);
                    col = lerp(col, st, saturate(_AthiStatic));
                }

                return half4(col, 1);
            }
            ENDHLSL
        }
    }
}
