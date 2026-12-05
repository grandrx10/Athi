using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Drives the full-screen Athi/ScreenFx pass (installed on the URP renderer by the editor setup).
    /// Hack = zooming through the network, Cam = security camera look, Static = a burst of noise.
    /// </summary>
    public class ScreenFx : MonoBehaviour
    {
        static readonly int HackId = Shader.PropertyToID("_AthiHackFx");
        static readonly int CamId = Shader.PropertyToID("_AthiCamFx");
        static readonly int StaticId = Shader.PropertyToID("_AthiStatic");

        public static float Hack;
        public static float CamTarget;
        public static float Static;
        static float _cam;

        public static void Clear()
        {
            Hack = CamTarget = Static = _cam = 0f;
            Apply();
        }

        public static void Burst(float amount) => Static = Mathf.Max(Static, amount);

        void Update()
        {
            float dt = Time.deltaTime;
            _cam = Mathf.MoveTowards(_cam, CamTarget, dt * 4f);
            Static = Mathf.MoveTowards(Static, 0f, dt * 3.5f);
            Apply();
        }

        static void Apply()
        {
            Shader.SetGlobalFloat(HackId, Hack);
            Shader.SetGlobalFloat(CamId, _cam);
            Shader.SetGlobalFloat(StaticId, Static);
        }

        void OnDestroy() => Clear();
    }
}
