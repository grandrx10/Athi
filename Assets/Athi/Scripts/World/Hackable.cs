using System.Collections.Generic;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Base for anything the AI can hack. The AI hovers it (red glow), clicks, zooms over and takes control.
    /// Subclasses decide what "control" means (a camera: look through it).
    /// </summary>
    public abstract class Hackable : MonoBehaviour
    {
        public static readonly List<Hackable> All = new();
        static readonly int HackGlowId = Shader.PropertyToID("_HackGlow");

        public int Id { get; set; }
        /// <summary>Possessed by the AI (on either machine).</summary>
        public bool Possessed { get; set; }

        /// <summary>Where the AI's view sits while in control.</summary>
        public abstract Transform ViewPoint { get; }
        /// <summary>Called on the AI's machine each frame while possessed, with the mouse delta (degrees).</summary>
        public virtual void Control(Vector2 look) { }
        /// <summary>Remote control state (the human's machine sees the device move).</summary>
        public virtual void SetControlState(float a, float b) { }
        public virtual void GetControlState(out float a, out float b) { a = b = 0; }
        public virtual float ViewFov => 70f;

        Renderer[] _renderers;
        MaterialPropertyBlock _mpb;
        float _glow, _glowTarget;

        protected virtual void OnEnable() { if (!All.Contains(this)) All.Add(this); }
        protected virtual void OnDisable() => All.Remove(this);


        public void Highlight(bool on) => _glowTarget = on ? 1f : 0f;

        /// <summary>Hide/show this device's own model on the possessing player's screen (so the lens doesn't block the view).</summary>
        public void SetOwnModelVisible(bool visible)
        {
            CacheRenderers();
            foreach (var r in _renderers)
                if (r != null) r.shadowCastingMode = visible ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        }

        protected void CacheRenderers()
        {
            if (_renderers == null || _renderers.Length == 0) _renderers = GetComponentsInChildren<Renderer>(true);
        }

        protected virtual void LateUpdate()
        {
            if (Mathf.Approximately(_glow, _glowTarget)) return;
            _glow = Mathf.MoveTowards(_glow, _glowTarget, Time.deltaTime * 6f);
            CacheRenderers();
            _mpb ??= new MaterialPropertyBlock();
            foreach (var r in _renderers)
            {
                if (r == null) continue;
                r.GetPropertyBlock(_mpb);
                _mpb.SetFloat(HackGlowId, _glow);
                r.SetPropertyBlock(_mpb);
            }
        }

        public virtual void ResetDevice() { Possessed = false; Highlight(false); }

        public static Hackable Find(int id)
        {
            foreach (var h in All) if (h.Id == id) return h;
            return null;
        }

        public static void PrepareAll()
        {
            All.Sort((a, b) => WorldIds.Compare(a.transform.position, b.transform.position));
            for (int i = 0; i < All.Count; i++)
            {
                All[i].Id = i;
                All[i].ResetDevice();
            }
        }
    }
}
