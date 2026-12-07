using UnityEngine;

namespace Athi
{
    /// <summary>What the hands are doing when they aren't on a ledge / block (HumanBody poses them).</summary>
    public enum HandPose : byte
    {
        /// <summary>Arms swing at the sides while walking and hang relaxed when still.</summary>
        Free = 0,
        /// <summary>Right hand carries a small item in front of the chest (a cola can).</summary>
        Carry = 1,
        /// <summary>Both hands on a long gun pointed along the view (guards).</summary>
        Rifle = 2,
    }

    /// <summary>
    /// The pose state HumanBody animates from: shared by the human player and the guards, so both
    /// use the same procedural rig.
    /// </summary>
    public abstract class Biped : MonoBehaviour
    {
        public HumanMode Mode;
        public float BodyYaw, ViewYaw, ViewPitch;
        public Vector3 Velocity;
        /// <summary>Out of the wall / block face the hands are on (hang, climb, push).</summary>
        public Vector3 WallNormal = Vector3.back;
        public Vector3 HandL, HandR;
        /// <summary>0 = free hands, 1 = hands on HandL/HandR.</summary>
        public float HandWeight;
        /// <summary>0 = standing, 1 = crouched.</summary>
        public float Crouch;
        public HandPose Hands;
        /// <summary>Counts down from 1 to 0 right after throwing (drives the throw swing).</summary>
        public float ThrowT;

        public HumanBody Body { get; protected set; }

        public Quaternion ViewRotation => Quaternion.Euler(ViewPitch, ViewYaw, 0);
        public Vector3 EyePosition => Body != null ? Body.EyePosition : transform.position + Vector3.up * 0.86f;
    }
}
