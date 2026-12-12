// Full-screen "ink" outline (used by a URP "Full Screen Pass Renderer Feature").
//
// Low poly models have a hard crease on nearly every edge, so outlining every normal break draws a wire mesh.
// This only inks silhouettes: where one shape passes in front of something farther away (the outer edge of a
// body, an arm in front of the chest, a crate against the wall). Faces meeting at a crease on the same surface
// are left to the flat shading.
//
// Silhouettes are found from the Laplacian of 1/depth: 1/depth is linear across any flat face in screen space
// (even at grazing angles, where plain depth differences light up the whole floor), barely bends at a crease,
// and jumps at a silhouette. Only the far side of the jump is inked, so the line sits just outside the shape.
//
// Style:
//   * coloured ink: the line takes a deep, saturated version of the colour of the shape it outlines, mixed with
//     the ink colour (reads as painted rather than a black wire),
//   * line weight: near things get a heavier line, far things a thin one,
//   * optional faint crease lines for very sharp corners only (off by default).
Shader "Athi/ScreenOutline"
{
    Properties
    {
        _OutlineColor ("Ink Color", Color) = (0.13, 0.12, 0.2, 1)
        _Thickness ("Thickness (pixels)", Range(0.5, 4)) = 1.4
        _NearBoost ("Near Line Weight (x)", Range(1, 3)) = 1.8
        _NearDistance ("Heavy Lines Within (m)", Float) = 4
        _Silhouette ("Silhouette Threshold", Range(0.005, 0.5)) = 0.035
        _TintFromSurface ("Ink Takes Surface Colour", Range(0, 1)) = 0.55
        _InkDarkness ("Coloured Ink Darkness", Range(0, 1)) = 0.72
        _CreaseStrength ("Crease Lines (sharp corners only)", Range(0, 1)) = 0
        _CreaseAngle ("Crease Min Angle (deg)", Range(30, 120)) = 75
        _FadeStart ("Fade Start (m)", Float) = 60
        _FadeEnd ("Fade End (m)", Float) = 160
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off
        Blend Off

        Pass
        {
            Name "Outline"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"

            float4 _OutlineColor;
            float _Thickness;
            float _NearBoost;
            float _NearDistance;
            float _Silhouette;
            float _TintFromSurface;
            float _InkDarkness;
            float _CreaseStrength;
            float _CreaseAngle;
            float _FadeStart;
            float _FadeEnd;

            float EyeDepth(float2 uv)
            {
                return LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
            }

            // How strongly uv sits just outside a silhouette, sampling a ring of radius px (pixels as uv).
            // nearUv / nearDepth: the closest neighbour (the shape being outlined).
            float SilhouetteAt(float2 uv, float2 px, float d, out float2 nearUv, out float nearDepth)
            {
                float r = 1.0 / max(d, 1e-4);
                float2 offs[4] = { float2(px.x, 0), float2(0, px.y), float2(px.x, px.y) * 0.7071, float2(px.x, -px.y) * 0.7071 };
                float edge = 0;
                nearUv = uv;
                nearDepth = d;
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    float da = EyeDepth(uv + offs[i]), db = EyeDepth(uv - offs[i]);
                    float ra = 1.0 / max(da, 1e-4), rb = 1.0 / max(db, 1e-4);
                    // positive only: this pixel is behind its neighbours (the far side of the edge)
                    float lap = (ra + rb - 2.0 * r) / r;
                    edge = max(edge, lap);
                    if (da < nearDepth) { nearDepth = da; nearUv = uv + offs[i]; }
                    if (db < nearDepth) { nearDepth = db; nearUv = uv - offs[i]; }
                }
                return smoothstep(_Silhouette, _Silhouette * 2.0, edge);
            }

            half3 InkSaturate(half3 c, half s)
            {
                half l = dot(c, half3(0.299h, 0.587h, 0.114h));
                return saturate(lerp(l.xxx, c, s));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                half4 col = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
                float d = EyeDepth(uv);

                float2 px = _Thickness / _ScreenParams.xy;

                // thin line everywhere; a second, wider ring adds weight to near shapes only
                float2 nearUv, nearUvW;
                float nearD, nearDW;
                float edge = SilhouetteAt(uv, px, d, nearUv, nearD);
                float wide = SilhouetteAt(uv, px * _NearBoost, d, nearUvW, nearDW);
                float nearW = 1.0 - smoothstep(_NearDistance, _NearDistance * 2.5, nearDW);
                if (wide * nearW > edge) { edge = wide * nearW; nearUv = nearUvW; nearD = nearDW; }

                // faint lines on really sharp corners only (most low poly creases are well under this)
                if (_CreaseStrength > 0.001)
                {
                    float3 n = SampleSceneNormals(uv);
                    float3 nr = SampleSceneNormals(uv + float2(px.x, 0)), nu = SampleSceneNormals(uv + float2(0, px.y));
                    float c = cos(radians(_CreaseAngle));
                    float crease = max(smoothstep(c, c - 0.15, dot(n, nr)), smoothstep(c, c - 0.15, dot(n, nu)));
                    if (crease * _CreaseStrength > edge) { edge = crease * _CreaseStrength; nearUv = uv; }
                }

                // fade out in the distance so far geometry doesn't turn to mush
                edge *= 1.0 - saturate((nearD - _FadeStart) / max(0.001, _FadeEnd - _FadeStart));

                // coloured ink: a deep, richer version of the outlined shape's own colour
                half3 surface = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, nearUv).rgb;
                half3 tinted = InkSaturate(surface, 1.6h) * (1.0h - _InkDarkness);
                half3 ink = lerp(_OutlineColor.rgb, tinted * 0.6h + _OutlineColor.rgb * 0.4h, _TintFromSurface);

                col.rgb = lerp(col.rgb, ink, saturate(edge) * _OutlineColor.a);
                return col;
            }
            ENDHLSL
        }
    }
}
