using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Athi
{
    /// <summary>
    /// Base for anything the AI can hack. The AI hovers it (red glow, or its on-screen marker), clicks, and either
    /// zooms over and takes control (Possessable: a camera you look through) or triggers it from where it is
    /// (a vending machine spitting out cans).
    /// </summary>
    public abstract class Hackable : MonoBehaviour
    {
        public const string ActivateMsg = "athi.hak";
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
        public virtual void SetControlState(float a, float b, float c) { }
        public virtual void GetControlState(out float a, out float b, out float c) { a = b = c = 0; }
        /// <summary>Called on the AI's machine each frame while possessed: WASD, and E (+1) / Q (-1). Vehicles drive with it.</summary>
        public virtual void Drive(Vector2 move, float lift) { }
        /// <summary>Hide the model on the AI's screen while inside it (a camera lens). False for third-person devices.</summary>
        public virtual bool HideModelWhenPossessed => true;
        public virtual float ViewFov => 70f;

        /// <summary>True: the AI moves into it. False: clicking it just triggers Activate().</summary>
        public virtual bool Possessable => true;
        /// <summary>Icon on the AI's marker.</summary>
        public virtual Sprite Icon => Icons.CameraIcon;
        /// <summary>Where the AI's on-screen marker sits.</summary>
        public virtual Vector3 MarkerPoint => ViewPoint.position;
        /// <summary>Can it be hacked right now (not empty / cooling down)?</summary>
        public virtual bool Available => true;
        /// <summary>1 = just used, 0 = ready (drawn on the marker ring).</summary>
        public virtual float Cooldown01 => 0f;
        /// <summary>Non-possessable devices: do the thing. Runs on the human's machine (it simulates the world).</summary>
        public virtual void Activate() { }

        // ---- several hacks on one device (a door: open/close and lock): each gets its own marker, side by side
        public virtual int ActionCount => 1;
        public virtual Sprite ActionIcon(int action) => Icon;
        public virtual bool ActionAvailable(int action) => Available;
        public virtual float ActionCooldown01(int action) => Cooldown01;
        /// <summary>Do hack number 'action'. Runs on the human's machine.</summary>
        public virtual void Activate(int action) => Activate();

        /// <summary>From the AI: trigger this device here or on the human's machine.</summary>
        public void RequestActivate(int action = 0)
        {
            if (Game.I == null || Game.I.HumanAuthority) { Activate(action); return; }
            using var w = Net.Writer(8);
            w.WriteValueSafe(Id);
            w.WriteValueSafe((byte)action);
            Net.Send(ActivateMsg, w);
        }

        public static void ReceiveActivate(FastBufferReader r)
        {
            r.ReadValueSafe(out int id);
            r.ReadValueSafe(out byte action);
            if (Game.I != null && !Game.I.HumanAuthority) return;
            Find(id)?.Activate(action);
        }

        /// <summary>World bounds of everything drawn for this device.</summary>
        public Bounds RenderBounds()
        {
            CacheRenderers();
            bool any = false;
            var b = new Bounds(transform.position, Vector3.zero);
            foreach (var r in _renderers)
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            return b;
        }

        /// <summary>A quick glow pulse (it fades back by itself).</summary>
        public void Flash() => _glow = 1.6f;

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
