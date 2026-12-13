using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Athi
{
    /// <summary>
    /// The AI player's view and hacking.
    ///   Orbit:   third-person view of the human with a free mouse cursor. Hold right mouse to orbit, scroll to zoom.
    ///            Every hackable device in view has a marker (circle + icon); hover it (or the device) to highlight,
    ///            left click to hack it.
    ///   Transit: the view zooms along a curve to the device, leaving 0s/1s and red afterimages.
    ///   Possess: first person through the device: the mouse is locked in the middle and turns the view. Aim the
    ///            crosshair at another device (or its marker) and click to jump to it.
    ///            R returns to the human (also mid-zoom).
    ///   Devices that aren't possessable (vending machines, doors) are triggered on the spot instead of zoomed into.
    ///   A device with several hacks (a door: open/close, lock) shows one marker per hack, side by side.
    ///   Devices behind walls within xrayRange show a faded marker that can't be clicked.
    ///   Vehicles (the forklift) are possessed in third person: WASD drives, E / Q raise / lower.
    /// </summary>
    public class AIController : MonoBehaviour
    {
        public const string Msg = "athi.ai";

        [Tooltip("Hover radius of a marker, in pixels at 1080p.")]
        public float markerRadius = 38f;
        [Tooltip("Devices behind walls still show a faded marker (that can't be clicked) this close to the AI's view.")]
        public float xrayRange = 25f;
        /// <summary>Distance between the markers of a device with several hacks, in pixels at 1080p (before distance scaling).</summary>
        public const float ActionSpacing = 66f;

        enum State { Orbit, Transit, Possess }

        State _state;
        HumanPlayer _human;
        Camera _cam;
        float _orbitYaw, _orbitPitch = 16f, _dist = 3.8f, _distTarget = 3.8f;
        float _sinceManualOrbit = 10f;

        Hackable _hover, _current, _target;
        int _hoverAction;
        Vector3 _from, _ctrl;
        Quaternion _fromRot;
        float _fromFov, _t, _dur;
        bool _toPlayer;
        float _sendTimer;

        public bool Active { get; private set; }
        public bool HoveringDevice => _hover != null;
        public bool InDevice => _state == State.Possess;
        public Hackable Hovered => _hover;
        /// <summary>Which of the hovered device's hacks is under the cursor.</summary>
        public int HoveredAction => _hoverAction;
        /// <summary>Cursor hidden and locked mid-zoom; free (and kept in the window while in a device) otherwise.</summary>
        public CursorLockMode CursorMode => _state == State.Orbit ? CursorLockMode.None : CursorLockMode.Locked;
        public bool CursorVisible => _state == State.Orbit;

        /// <summary>Devices with an on-screen marker this frame, and where (screen pixels).</summary>
        public readonly List<Hackable> Markers = new();
        public readonly List<Vector2> MarkerScreen = new();
        /// <summary>Which hack each marker is (devices with several hacks have one marker per hack).</summary>
        public readonly List<int> MarkerAction = new();
        /// <summary>Behind a wall: drawn faded, can't be clicked.</summary>
        public readonly List<bool> MarkerOccluded = new();
        public bool ShowMarkers => Active && _state != State.Transit;

        public void Begin(HumanPlayer human, Camera cam)
        {
            _human = human;
            _cam = cam;
            Active = true;
            _state = State.Orbit;
            _orbitYaw = human != null ? human.ViewYaw : 0f;
            _orbitPitch = 16f;
            _sinceManualOrbit = 10f;
            ScreenFx.Clear();
        }

        /// <summary>Single player: the AI is parked (swapped to the human) but keeps its device and view.</summary>
        public bool Suspended { get; private set; }

        public void Suspend()
        {
            if (!Active) return;
            if (_state == State.Transit)
            {
                // finish the zoom instantly so the AI is somewhere sensible while parked
                if (_toPlayer || _target == null) _state = State.Orbit;
                else Arrive();
            }
            SetHover(null);
            ClearMarkers();
            HudCursor.Set(false);
            ScreenFx.Hack = 0f;
            ScreenFx.CamTarget = 0f;
            Active = false;
            Suspended = true;
            // the human can see the device the AI is parked in (and a parked forklift stops)
            if (_current != null)
            {
                _current.SetOwnModelVisible(true);
                _current.Drive(Vector2.zero, 0f);
            }
        }

        public void Resume()
        {
            if (!Suspended) return;
            Suspended = false;
            Active = true;
            if (_state == State.Possess && _current != null)
            {
                ScreenFx.CamTarget = 1f;
                if (_current.HideModelWhenPossessed) _current.SetOwnModelVisible(false); // looking through it again
            }
        }

        public void End()
        {
            Active = false;
            Suspended = false;
            Release(_current);
            _current = null;
            _target = null;
            SetHover(null);
            ScreenFx.Clear();
            HudCursor.Set(false);
            _state = State.Orbit;
            SendNow();
        }

        // ------------------------------------------------------------------ per frame (called by CameraDirector)

        public void Tick(float dt)
        {
            if (!Active || _human == null || _cam == null) return;
            bool r = Inp.Down(Key.R);
            switch (_state)
            {
                case State.Orbit: TickOrbit(dt); break;
                case State.Transit: TickTransit(dt, r); break;
                case State.Possess: TickPossess(r); break;
            }
            if (_state == State.Transit) ClearMarkers();
            HudCursor.Set(_state == State.Orbit && _hover != null); // in a device the crosshair aims

            _sendTimer -= dt;
            if (_sendTimer <= 0f) { _sendTimer = 1f / 20f; SendNow(); }
        }

        void TickOrbit(float dt)
        {
            if (Inp.RightHeld)
            {
                var d = Inp.LookDelta;
                _orbitYaw += d.x;
                _orbitPitch = Mathf.Clamp(_orbitPitch - d.y, -25f, 75f);
                _sinceManualOrbit = 0f;
            }
            else
            {
                _sinceManualOrbit += dt;
                // drift back behind the human while they move, unless the AI orbited recently
                Vector3 hv = _human.Velocity; hv.y = 0;
                if (_sinceManualOrbit > 2f && hv.sqrMagnitude > 1f)
                    _orbitYaw = Mathf.MoveTowardsAngle(_orbitYaw, _human.BodyYaw, 50f * dt);
            }
            float sc = Inp.Scroll;
            if (Mathf.Abs(sc) > 0.01f) _distTarget = Mathf.Clamp(_distTarget - Mathf.Sign(sc) * 0.6f, 1.6f, 10f);
            _dist = Mathf.Lerp(_dist, _distTarget, 1f - Mathf.Exp(-10f * dt));

            Vector3 pos = OrbitPose(out var rot);
            _cam.transform.SetPositionAndRotation(pos, rot);
            _cam.fieldOfView = Mathf.Lerp(_cam.fieldOfView, 70f, 1f - Mathf.Exp(-8f * dt));

            bool canHover = !Inp.RightHeld && MouseInWindow();
            UpdateMarkers(null);
            UpdateHover(canHover, null);
            if (_hover != null && Inp.LeftDown) Hack(_hover, _hoverAction);
        }

        void TickTransit(float dt, bool r)
        {
            if (r && !_toPlayer) { BeginTransit(null, true); return; }

            _t = Mathf.Min(1f, _t + dt / _dur);
            float s = _t * _t * _t * (_t * (_t * 6f - 15f) + 10f); // smootherstep

            Vector3 to;
            Quaternion toRot;
            float toFov;
            if (_toPlayer) { to = OrbitPose(out toRot); toFov = 70f; }
            else { to = _target.ViewPoint.position; toRot = _target.ViewPoint.rotation; toFov = _target.ViewFov; }

            Vector3 pos = DataTrail.Bezier(_from, _ctrl, to, s);
            Vector3 ahead = DataTrail.Bezier(_from, _ctrl, to, Mathf.Min(1f, s + 0.05f)) - pos;
            Quaternion along = ahead.sqrMagnitude > 1e-5f ? Quaternion.LookRotation(ahead) : toRot;
            Quaternion rot = s < 0.5f ? Quaternion.Slerp(_fromRot, along, s * 2f) : Quaternion.Slerp(along, toRot, (s - 0.5f) * 2f);
            _cam.transform.SetPositionAndRotation(pos, rot);
            _cam.fieldOfView = Mathf.Lerp(_fromFov, toFov, s) + Mathf.Sin(Mathf.PI * _t) * 28f;
            ScreenFx.Hack = Mathf.Sin(Mathf.PI * _t);

            if (_t >= 1f) Arrive();
        }

        void TickPossess(bool r)
        {
            if (_current == null) { BeginTransit(null, true); return; }
            if (r) { BeginTransit(null, true); return; }

            // classic first person: the cursor is locked in the middle, moving the mouse turns the view
            bool locked = Cursor.lockState == CursorLockMode.Locked;
            if (locked)
            {
                _current.Control(Inp.LookDelta);
                // vehicles: WASD to drive, E / Q up and down
                _current.Drive(Inp.Move, (Inp.Held(Key.E) ? 1f : 0f) - (Inp.Held(Key.Q) ? 1f : 0f));
            }
            else _current.Drive(Vector2.zero, 0f);

            var vp = _current.ViewPoint;
            _cam.transform.SetPositionAndRotation(vp.position, vp.rotation);
            _cam.fieldOfView = _current.ViewFov;

            // aim with the crosshair (the middle of the screen)
            UpdateMarkers(_current);
            UpdateHover(locked, _current, new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
            if (_hover != null && Inp.LeftDown) Hack(_hover, _hoverAction);
        }

        /// <summary>Click on a device: zoom into it, or trigger it (hack number 'action') from here.</summary>
        void Hack(Hackable h, int action)
        {
            if (h.Possessable)
            {
                BeginTransit(h, false);
                return;
            }
            if (!h.ActionAvailable(action)) return;
            // a burst of data flies from the AI's eye to the device, which goes off
            Vector3 from = _cam.transform.position, to = h.MarkerPoint;
            float dist = Vector3.Distance(from, to);
            Vector3 ctrl = (from + to) * 0.5f + Vector3.up * Mathf.Min(dist * 0.2f, 4f);
            DataTrail.Spawn(from, ctrl, to, Mathf.Clamp(0.3f + dist * 0.02f, 0.35f, 0.8f), broadcast: true);
            ScreenFx.Burst(0.2f);
            h.Flash();
            h.RequestActivate(action);
        }

        // ------------------------------------------------------------------ transitions

        void BeginTransit(Hackable target, bool toPlayer)
        {
            _from = _cam.transform.position;
            _fromRot = _cam.transform.rotation;
            _fromFov = _cam.fieldOfView;
            Vector3 to = toPlayer ? OrbitPose(out _) : target.ViewPoint.position;
            float dist = Vector3.Distance(_from, to);
            _dur = Mathf.Clamp(0.35f + dist * 0.025f, 0.45f, 1.1f);
            _ctrl = (_from + to) * 0.5f + Vector3.up * Mathf.Min(dist * 0.2f, 4f);

            Release(_current);
            _current = null;
            _target = target;
            _toPlayer = toPlayer;
            _t = 0f;
            _state = State.Transit;
            SetHover(null);
            if (toPlayer)
            {
                // continue the orbit from where the human is facing
                _orbitYaw = _human.BodyYaw;
                _orbitPitch = 16f;
            }

            DataTrail.Spawn(_from, _ctrl, to, _dur, broadcast: true);
            ScreenFx.CamTarget = 0f;
            ScreenFx.Burst(0.3f);
            SendNow();
        }

        void Arrive()
        {
            ScreenFx.Hack = 0f;
            ScreenFx.Burst(0.85f);
            if (_toPlayer || _target == null)
            {
                _state = State.Orbit;
                return;
            }
            _current = _target;
            _target = null;
            _current.Possessed = true;
            if (_current is HackableCamera hc) hc.LocallyControlled = true;
            if (_current.HideModelWhenPossessed) _current.SetOwnModelVisible(false);
            ScreenFx.CamTarget = 1f;
            _state = State.Possess;
            SendNow();
        }

        static void Release(Hackable h)
        {
            if (h == null) return;
            h.Drive(Vector2.zero, 0f);
            h.Possessed = false;
            if (h is HackableCamera hc) hc.LocallyControlled = false;
            h.SetOwnModelVisible(true);
        }

        // ------------------------------------------------------------------ helpers

        Vector3 OrbitPose(out Quaternion rot)
        {
            Vector3 focus = _human.transform.position + Vector3.up * 0.75f;
            rot = Quaternion.Euler(_orbitPitch, _orbitYaw, 0);
            Vector3 back = rot * Vector3.back;
            float d = _dist;
            if (Physics.SphereCast(focus, 0.2f, back, out var hit, _dist, Layers.World, QueryTriggerInteraction.Ignore))
                d = Mathf.Max(0.3f, hit.distance - 0.05f);
            return focus + back * d;
        }

        readonly RaycastHit[] _hits = new RaycastHit[16];

        void ClearMarkers()
        {
            Markers.Clear();
            MarkerScreen.Clear();
            MarkerAction.Clear();
            MarkerOccluded.Clear();
        }

        /// <summary>Marker size from distance (the HUD draws them at this scale too).</summary>
        public static float MarkerScale(float dist) => Mathf.Lerp(1f, 0.7f, Mathf.InverseLerp(6f, 40f, dist));

        /// <summary>
        /// Finds every device in front of the camera. Ones hidden behind something are still listed (faded, not
        /// clickable) when they're within xrayRange. A device with several hacks gets a marker per hack, side by side.
        /// </summary>
        void UpdateMarkers(Hackable exclude)
        {
            ClearMarkers();
            Vector3 eye = _cam.transform.position;
            float px = Screen.height / 1080f;
            foreach (var h in Hackable.All)
            {
                if (h == null || h == exclude) continue;
                Vector3 p = h.MarkerPoint;
                Vector3 sp = _cam.WorldToScreenPoint(p);
                if (sp.z < 0.2f || sp.x < 0 || sp.y < 0 || sp.x > Screen.width || sp.y > Screen.height) continue;
                bool occluded = Blocked(eye, p, h, exclude);
                if (occluded && sp.z > xrayRange) continue;
                int n = Mathf.Max(1, h.ActionCount);
                float spacing = ActionSpacing * px * MarkerScale(sp.z);
                for (int a = 0; a < n; a++)
                {
                    Markers.Add(h);
                    MarkerScreen.Add(new Vector2(sp.x + (a - (n - 1) * 0.5f) * spacing, sp.y));
                    MarkerAction.Add(a);
                    MarkerOccluded.Add(occluded);
                }
            }
        }

        /// <summary>Something other than the device itself (or the one we're in) is between the eye and it.</summary>
        bool Blocked(Vector3 eye, Vector3 p, Hackable h, Hackable exclude)
        {
            Vector3 d = p - eye;
            float dist = d.magnitude;
            if (dist < 0.01f) return false;
            int n = Physics.RaycastNonAlloc(eye, d / dist, _hits, dist - 0.05f, Layers.World, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var t = _hits[i].collider.transform;
                if (t.IsChildOf(h.transform)) continue;
                if (exclude != null && t.IsChildOf(exclude.transform)) continue;
                return true;
            }
            return false;
        }

        /// <summary>Hovered device: the marker under the cursor, else the device the cursor is on.</summary>
        void UpdateHover(bool canHover, Hackable exclude, Vector2? point = null)
        {
            Hackable found = null;
            int action = 0;
            if (canHover)
            {
                Vector2 m = point ?? Inp.MousePosition;
                float r = markerRadius * Screen.height / 1080f;
                float best = r * r;
                for (int i = 0; i < Markers.Count; i++)
                {
                    if (MarkerOccluded[i]) continue; // seen through a wall: can't be hacked from here
                    float d2 = (MarkerScreen[i] - m).sqrMagnitude;
                    if (d2 <= best) { best = d2; found = Markers[i]; action = MarkerAction[i]; }
                }
                if (found == null)
                {
                    var ray = _cam.ScreenPointToRay(m);
                    int n = Physics.RaycastNonAlloc(ray, _hits, 400f, Layers.World, QueryTriggerInteraction.Ignore);
                    float bestDist = float.MaxValue;
                    RaycastHit? nearest = null;
                    for (int i = 0; i < n; i++)
                    {
                        var h = _hits[i];
                        if (exclude != null && h.collider.transform.IsChildOf(exclude.transform)) continue;
                        if (h.distance < bestDist) { bestDist = h.distance; nearest = h; }
                    }
                    if (nearest.HasValue) found = nearest.Value.collider.GetComponentInParent<Hackable>();
                    if (found == exclude) found = null;
                }
            }
            SetHover(found, action);
        }

        void SetHover(Hackable h, int action = 0)
        {
            _hoverAction = h != null ? action : 0;
            if (h == _hover) return;
            if (_hover != null) _hover.Highlight(false);
            _hover = h;
            if (_hover != null) _hover.Highlight(true);
        }

        static bool MouseInWindow()
        {
            var p = Inp.MousePosition;
            return p.x >= 0 && p.y >= 0 && p.x <= Screen.width && p.y <= Screen.height;
        }

        // ------------------------------------------------------------------ network

        void SendNow()
        {
            if (!Net.Online) return;
            int id = _current != null ? _current.Id : -1;
            float a = 0, b = 0, c = 0;
            _current?.GetControlState(out a, out b, out c);
            using var w = Net.Writer(20);
            w.WriteValueSafe(id);
            w.WriteValueSafe(a);
            w.WriteValueSafe(b);
            w.WriteValueSafe(c);
            Net.Send(Msg, w, reliable: false);
        }

        /// <summary>On the human's machine: show which device the AI is in and where it's looking (or how it's driving).</summary>
        public static void Receive(FastBufferReader r)
        {
            r.ReadValueSafe(out int id);
            r.ReadValueSafe(out float a);
            r.ReadValueSafe(out float b);
            r.ReadValueSafe(out float c);
            foreach (var h in Hackable.All)
            {
                bool mine = h.Id == id;
                h.Possessed = mine;
                if (mine) h.SetControlState(a, b, c);
            }
        }
    }
}
