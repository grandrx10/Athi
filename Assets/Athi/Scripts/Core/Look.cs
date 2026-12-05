using UnityEngine;
using UnityEngine.Rendering;

namespace Athi
{
    /// <summary>Cartoony sky, ambient light, fog and sun.</summary>
    public static class Look
    {
        public static readonly Color Sky = new(0.6f, 0.8f, 0.98f);

        public static void Apply(Camera cam)
        {
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Sky;

            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.66f, 0.76f, 0.95f);
            RenderSettings.ambientEquatorColor = new Color(0.62f, 0.64f, 0.7f);
            RenderSettings.ambientGroundColor = new Color(0.45f, 0.48f, 0.42f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = Sky;
            RenderSettings.fogStartDistance = 45f;
            RenderSettings.fogEndDistance = 160f;

            Light sun = null;
            foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (l.type == LightType.Directional) { sun = l; break; }
            if (sun == null)
            {
                sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
            }
            sun.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
            sun.color = new Color(1f, 0.95f, 0.86f);
            sun.intensity = 1.25f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.75f;
        }
    }
}
