using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Owns Camera.main every frame: a slow fly-around in the menus, the human's eyes for the human,
    /// and the AI controller's view for the AI. Runs after the body is posed.
    /// </summary>
    [DefaultExecutionOrder(300)]
    public class CameraDirector : MonoBehaviour
    {
        public float humanFov = 90f; // horizontal, at 16:9

        Camera _cam;

        void Awake() => _cam = GetComponent<Camera>();

        void LateUpdate()
        {
            var g = Game.I;
            if (g == null) return;
            float dt = Time.deltaTime;

            if (g.Phase != Phase.Playing || g.Human == null)
            {
                float a = Time.time * 0.05f;
                Vector3 center = new(0, 1.5f, 6f);
                Vector3 pos = center + new Vector3(Mathf.Sin(a) * 24f, 10f, Mathf.Cos(a) * 24f);
                transform.SetPositionAndRotation(pos, Quaternion.LookRotation(center - pos));
                _cam.fieldOfView = 55f;
                return;
            }

            if (g.LocalRole == Role.Human)
            {
                transform.SetPositionAndRotation(g.Human.EyePosition, g.Human.ViewRotation);
                _cam.fieldOfView = HorizontalToVertical(humanFov, _cam.aspect);
            }
            else g.AI.Tick(dt);
        }

        /// <summary>The vertical field of view of the human's eyes (what their screen shows).</summary>
        public static float HumanVerticalFov(Camera cam, float aspect)
        {
            var d = cam != null ? cam.GetComponent<CameraDirector>() : null;
            return HorizontalToVertical(d != null ? d.humanFov : 90f, aspect);
        }

        static float HorizontalToVertical(float hFov, float aspect)
        {
            float h = hFov * Mathf.Deg2Rad;
            return 2f * Mathf.Atan(Mathf.Tan(h / 2f) / (16f / 9f)) * Mathf.Rad2Deg;
        }
    }
}
