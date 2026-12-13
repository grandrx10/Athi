using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Something that moves and can be stood on (the forklift's body and forks). The human standing on any collider
    /// under it is carried along: moved and turned with it. Remembers where it was at the end of the last frame;
    /// whatever moves it does so before the human's motor runs.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class Rideable : MonoBehaviour
    {
        Matrix4x4 _last;
        bool _has;

        void OnEnable() => Mark();
        void LateUpdate() => Mark();

        void Mark()
        {
            _last = transform.localToWorldMatrix;
            _has = true;
        }

        /// <summary>Where a point that was riding on this at the end of last frame is now.</summary>
        public Vector3 Carry(Vector3 p)
        {
            if (!_has) return p;
            return transform.localToWorldMatrix.MultiplyPoint3x4(_last.inverse.MultiplyPoint3x4(p));
        }

        /// <summary>How far it turned (about the vertical) since the end of last frame, in degrees.</summary>
        public float YawDelta
        {
            get
            {
                if (!_has) return 0f;
                Vector3 before = _last.MultiplyVector(Vector3.forward);
                Vector3 now = transform.forward;
                before.y = now.y = 0f;
                if (before.sqrMagnitude < 1e-6f || now.sqrMagnitude < 1e-6f) return 0f;
                return Vector3.SignedAngle(before, now, Vector3.up);
            }
        }
    }
}
