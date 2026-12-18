// PLAYER'S SIDE ONLY (a server draws nothing). What you can't see, or what stands still, isn't worked on in every frame.
//
// Base game, every frame, seen or not (a 100 m ship with 269 pilot seats, 724 tanks and a few thousand labels):
//   seats     each seat's hologram is placed and its speed written out anew, its sticks and its gyroscope are turned, also when they stand still
//   tanks     each tank's window gets its level and its moving bubbles
//   labels    each socket label and each small screen on a part is a drawing board of its own, gathered up also when it is behind you
// Here:
//   - sticks and gyroscopes rest when they have come to a stop and go on when their ship moves them (seen or not: nothing would have changed)
//   - holograms and tank windows out of view rest; before they come into view they are worked out again, in that same frame
//   - labels out of view for a few seconds are switched off, and on again before they come into view
// "Out of view" is generous: a cone that reaches 12 degrees past the corners of the picture (more while you turn), with everything 3 m bigger than it is.
// Performance+ switches labels off that are too small to read: those are left to it. Labels of other mods' parts are left alone, except GameTweaks'
// sign boards (1.2.2: plain text, never switched by GameTweaks itself; a big ship has hundreds).
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Parts.BasicPilotSeat;
using Ships.Parts.Common;
using Ships.Parts.Common.Model.Reactions;
using Ships.Parts.FuelTank;
using Ships.Parts.Gyroscope;
using Ships.Parts.MainControl.Hologram;
using Ships.Visuals;
using UI.Common;
using UnityEngine;
using UnityEngine.EventSystems;

namespace DecreasedRamUsage
{
    /// <summary>Sticks and gyroscopes that have come to a stop.</summary>
    internal static class Resting
    {
        private static AccessTools.FieldRef<GyroscopeAnimator, float> _bar, _wheel; private static AccessTools.FieldRef<GyroscopeAnimator, Vector3> _target;
        private static AccessTools.FieldRef<GyroscopeVisuals, GyroscopeAnimator> _ofGyro; private static AccessTools.FieldRef<BasicPilotSeatVisuals, GyroscopeAnimator> _ofSeat;
        private static AccessTools.FieldRef<FlightSticksAnimator, Transform> _left, _right; private static AccessTools.FieldRef<FlightSticksAnimator, Vector3> _toPos; private static AccessTools.FieldRef<FlightSticksAnimator, Quaternion> _toLeft, _toRight;

        public static void Init(HarmonyLib.Harmony h)
        {
            _bar = AccessTools.FieldRefAccess<GyroscopeAnimator, float>("_currentBarRotationSpeed"); _wheel = AccessTools.FieldRefAccess<GyroscopeAnimator, float>("_currentWheelRotationSpeed"); _target = AccessTools.FieldRefAccess<GyroscopeAnimator, Vector3>("_animationTarget");
            _ofGyro = AccessTools.FieldRefAccess<GyroscopeVisuals, GyroscopeAnimator>("_animator"); _ofSeat = AccessTools.FieldRefAccess<BasicPilotSeatVisuals, GyroscopeAnimator>("_gyroscopeAnimator");
            _left = AccessTools.FieldRefAccess<FlightSticksAnimator, Transform>("leftStick"); _right = AccessTools.FieldRefAccess<FlightSticksAnimator, Transform>("rightStick");
            _toPos = AccessTools.FieldRefAccess<FlightSticksAnimator, Vector3>("_targetLeftStickPos"); _toLeft = AccessTools.FieldRefAccess<FlightSticksAnimator, Quaternion>("_targetLeftStickRot"); _toRight = AccessTools.FieldRefAccess<FlightSticksAnimator, Quaternion>("_targetRightStickRot");
            // (waking up first: nothing may rest that can't be woken)
            Post(h, typeof(GyroscopeAnimator), "SetAnimationTarget", nameof(WakeGyro)); Post(h, typeof(FlightSticksAnimator), "UpdateSticks", nameof(WakeSticks));
            Post(h, typeof(GyroscopeVisuals), "Update", nameof(GyroDone)); Post(h, typeof(BasicPilotSeatVisuals), "Update", nameof(SeatDone)); Post(h, typeof(FlightSticksAnimator), "Update", nameof(SticksDone));
        }

        internal static void Post(HarmonyLib.Harmony h, Type t, string m, string mine, Type from = null)
        {
            MethodInfo a = AccessTools.Method(t, m); if (a == null || a.DeclaringType != t) throw new Exception("this game has no " + t.Name + "." + m);
            h.Patch(a, postfix: new HarmonyMethod(from ?? typeof(Resting), mine));
        }

        private static bool Still(GyroscopeAnimator a) { return a != null && _target(a) == Vector3.zero && Math.Abs(_bar(a)) < 1e-4f && Math.Abs(_wheel(a)) < 1e-4f; }
        private static void GyroDone(GyroscopeVisuals __instance) { if (Still(_ofGyro(__instance))) __instance.enabled = false; }
        private static void SeatDone(BasicPilotSeatVisuals __instance) { if (Still(_ofSeat(__instance))) __instance.enabled = false; }
        private static void WakeGyro(GyroscopeAnimator __instance, Vector3 animationTarget)
        {
            if (animationTarget == Vector3.zero) return;
            DefaultShipPartVisuals v; if (__instance.TryGetComponent(out v) && !v.enabled && (v is GyroscopeVisuals || v is BasicPilotSeatVisuals)) v.enabled = true;
        }

        private static void SticksDone(FlightSticksAnimator __instance)
        {
            Transform l = _left(__instance), r = _right(__instance); Vector3 p = _toPos(__instance); Quaternion ql = _toLeft(__instance), qr = _toRight(__instance);
            if ((l.localPosition - p).sqrMagnitude > 1e-10f || Math.Abs(Quaternion.Dot(l.localRotation, ql)) < 0.9999999f || Math.Abs(Quaternion.Dot(r.localRotation, qr)) < 0.9999999f) return;
            l.localPosition = p; l.localRotation = ql; r.localRotation = qr; __instance.enabled = false;
        }
        private static void WakeSticks(FlightSticksAnimator __instance) { if (!__instance.enabled) __instance.enabled = true; }
    }

    /// <summary>The Chess mod works out the rocking and falling of every piece on every table in each frame (a ship with 48 of them that has flown: 12-17 ms). Nobody but this game
    /// sees those: tables behind the player or more than 30 m away wait, and go on from where they were when they are looked at again. The game of chess itself is elsewhere.</summary>
    internal static class ChessTables
    {
        private static Camera _cam; private static Transform _eye; private static int _frame; private static Vector3 _p, _f; public static long Waited;
        public static void Init(HarmonyLib.Harmony h)
        {
            Type t = AccessTools.TypeByName("Chess.ChessTableVisual"); if (t == null) return; System.Reflection.MethodInfo u = AccessTools.Method(t, "Update"); if (u == null) return;
            h.Patch(u, prefix: new HarmonyMethod(typeof(ChessTables).GetMethod(nameof(Looked), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)));
        }
        private static bool Looked(MonoBehaviour __instance)
        {
            if (_frame != Time.frameCount) { _frame = Time.frameCount; if (_cam == null) { _cam = Camera.main; _eye = _cam != null ? _cam.transform : null; } if (_eye != null) { _p = _eye.position; _f = _eye.forward; } }
            if (_eye == null) return true; Vector3 d = __instance.transform.position - _p; if (d.sqrMagnitude < 900f && Vector3.Dot(d, _f) > -2f) return true;
            Waited++; return false;
        }
    }

    internal static class OutOfSight
    {
        private enum Kind : byte { Hologram, Tank, Label }
        private sealed class Thing { public Behaviour B, B2; public Transform T; public Vector3 P; public Kind K; public bool Off; public float Last; }
        private sealed class Group { public Transform Root; public readonly List<Thing> On = new List<Thing>(), Off = new List<Thing>(); public int Next, NextOff; }
        private struct New { public GameObject G; public Transform Root; public float At; }
        private struct Eye { public Vector3 From, Along; public float Cos2; public bool All; }

        private static readonly Dictionary<Transform, Group> _by = new Dictionary<Transform, Group>(); private static readonly List<Group> _groups = new List<Group>(); private static readonly Queue<New> _new = new Queue<New>();
        private static Camera[] _cams = new Camera[8]; private static readonly Eye[] _eyes = new Eye[8]; private static int _eyeCount; private static readonly Quaternion[] _was = new Quaternion[8]; private static readonly int[] _wasOf = new int[8]; private static int _seen;
        private static AccessTools.FieldRef<FluidTankVisuals, float> _wanted, _shown; private static Action<FluidTankVisuals> _tank; private static Action<VelocityHologram> _holo; private static Action<AutomaticVelocityHologram> _auto;
        private static bool _labels; private const float Pad = 3f, Margin = 12f, LabelWait = 3f;
        public static long Shown, Hidden; public static double ShowMs, Longest;
        public static bool Paused;        // (tests: everything on and left alone)

        public static void Init(HarmonyLib.Harmony h, bool parts, bool labels)
        {
            _labels = labels;
            if (parts)
            {
                _wanted = AccessTools.FieldRefAccess<FluidTankVisuals, float>("_targetDensity"); _shown = AccessTools.FieldRefAccess<FluidTankVisuals, float>("_animatedDensity");
                _tank = AccessTools.MethodDelegate<Action<FluidTankVisuals>>(AccessTools.Method(typeof(FluidTankVisuals), "Update")); _holo = AccessTools.MethodDelegate<Action<VelocityHologram>>(AccessTools.Method(typeof(VelocityHologram), "Update"));
                _auto = AccessTools.MethodDelegate<Action<AutomaticVelocityHologram>>(AccessTools.Method(typeof(AutomaticVelocityHologram), "Update"));
            }
            _partsToo = parts; Resting.Post(h, typeof(ShipPartVisuals), "AddStatefulPart", nameof(Added), typeof(OutOfSight));
        }
        private static bool _partsToo; private static GameObject _typing; private static Canvas _typingOn;

        private static void Added(ShipPartVisuals __instance, StatefulPart part)
        {
            try { IShipPartVisual v; if (__instance.TryGetFloatingPartVisual(part.Id, out v) && v != null && v.GameObject != null) _new.Enqueue(new New { G = v.GameObject, Root = __instance.transform, At = Time.realtimeSinceStartup + 2f }); }
            catch (Exception e) { Log.Once("sight-add", "out of sight: " + e); }
        }

        // two seconds after it was made, so that everything on it is there
        private static void Take(New n)
        {
            if (n.G == null || n.Root == null) return;
            Group g; if (!_by.TryGetValue(n.Root, out g)) { _by[n.Root] = g = new Group { Root = n.Root }; _groups.Add(g); }
            if (_partsToo)
            {
                foreach (VelocityHologram v in n.G.GetComponentsInChildren<VelocityHologram>(true)) if (v.enabled) Put(g, new Thing { B = v, B2 = Auto(n.G, v), T = v.transform, K = Kind.Hologram });
                FluidTankVisuals t; if (n.G.TryGetComponent(out t) && t.enabled) Put(g, new Thing { B = t, T = t.transform, K = Kind.Tank });
            }
            if (_labels)
                foreach (Canvas c in n.G.GetComponentsInChildren<Canvas>(true))
                    if (c.renderMode == RenderMode.WorldSpace && c.isRootCanvas && GamesOwn(c, n.G.transform)) Put(g, new Thing { B = c, T = c.transform, K = Kind.Label });
        }

        private static void Put(Group g, Thing t) { t.P = g.Root.InverseTransformPoint(t.T.position); t.Last = Time.realtimeSinceStartup; g.On.Add(t); }

        private static FieldInfo _ofAuto;
        private static AutomaticVelocityHologram Auto(GameObject part, VelocityHologram v)
        {
            if (_ofAuto == null) _ofAuto = AccessTools.Field(typeof(AutomaticVelocityHologram), "hologram");
            foreach (AutomaticVelocityHologram a in part.GetComponentsInChildren<AutomaticVelocityHologram>(true)) if (ReferenceEquals(_ofAuto.GetValue(a), v) && a.enabled) return a;
            return null;
        }

        private static HashSet<Assembly> _mods;
        private static bool GamesOwn(Canvas c, Transform part)
        {
            if (_mods == null) { _mods = new HashSet<Assembly>(); foreach (MelonBase m in MelonBase.RegisteredMelons) _mods.Add(m.MelonAssembly.Assembly); }
            if (Sign(c, part)) return true;
            if (c.GetComponentInParent<HideableCanvas>(true) != null || c.GetComponentInChildren<HideableCanvas>(true) != null) return false;
            foreach (MonoBehaviour m in c.GetComponentsInChildren<MonoBehaviour>(true)) if (m == null || _mods.Contains(m.GetType().Assembly)) return false;
            for (Transform t = c.transform.parent; t != null; t = t.parent) { foreach (MonoBehaviour m in t.GetComponents<MonoBehaviour>()) if (m == null || _mods.Contains(m.GetType().Assembly)) return false; if (t == part) break; }
            return true;
        }

        // GameTweaks' signs (1.2.x): a plain text board ("SignCanvas" on the sign's visual, a GameTweaks.SignVisual). GameTweaks never switches the board
        // on or off itself and sets its text whether it is on or not, so it can rest out of view like the game's own labels (a big ship has hundreds).
        // While someone types on one it stays on (the typing check below).
        private static bool Sign(Canvas c, Transform part)
        {
            if (c.name != "SignCanvas" || c.transform.parent == null) return false;
            foreach (MonoBehaviour m in c.transform.parent.GetComponents<MonoBehaviour>())
                if (m != null && m.GetType().FullName == "GameTweaks.SignVisual" && m.GetType().Assembly.GetName().Name == "GameTweaks") return true;
            return false;
        }

        private static void Look()
        {
            int n = Camera.allCamerasCount; if (n > _cams.Length) _cams = new Camera[n + 4]; n = Camera.GetAllCameras(_cams); _eyeCount = 0; _seen = 0;
            for (int i = 0; i < n; i++)
            {
                Camera c = _cams[i]; _cams[i] = null; if (c.orthographic || _seen >= _was.Length) { if (!c.orthographic) _eyes[0].All = true; continue; }
                Transform t = c.transform; Quaternion q = t.rotation; int id = c.GetInstanceID(), k = _seen++;
                float turned = _wasOf[k] == id ? Quaternion.Angle(_was[k], q) : 0f; _wasOf[k] = id; _was[k] = q;
                float up = Mathf.Tan(c.fieldOfView * 0.5f * Mathf.Deg2Rad), side = up * c.aspect, half = Mathf.Atan(Mathf.Sqrt(up * up + side * side)) * Mathf.Rad2Deg + Margin + Mathf.Min(turned * 1.5f, 60f);
                Eye e = new Eye { All = half > 84f }; Vector3 f = q * Vector3.forward;
                if (!e.All) { float a = half * Mathf.Deg2Rad, cos = Mathf.Cos(a); e.Cos2 = cos * cos; e.Along = f; e.From = t.position - f * (Pad / Mathf.Sin(a)); }
                bool same = false; for (int j = 0; j < _eyeCount && !same; j++) same = _eyes[j].All == e.All && Math.Abs(_eyes[j].Cos2 - e.Cos2) < 1e-4f && (_eyes[j].From - e.From).sqrMagnitude < 1e-4f && Vector3.Dot(_eyes[j].Along, e.Along) > 0.99999f;
                if (!same) _eyes[_eyeCount++] = e;
            }
        }

        private static readonly Eye[] _in = new Eye[8];
        private static bool Seen(ref Vector3 p)
        {
            for (int i = 0; i < _eyeCount; i++)
            {
                if (_in[i].All) return true;
                float x = p.x - _in[i].From.x, y = p.y - _in[i].From.y, z = p.z - _in[i].From.z, d = x * _in[i].Along.x + y * _in[i].Along.y + z * _in[i].Along.z;
                if (d > 0f && d * d > _in[i].Cos2 * (x * x + y * y + z * z)) return true;
            }
            return false;
        }

        /// <summary>Every frame, after the camera has been moved and before anything is drawn.</summary>
        public static void LateUpdate()
        {
            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < 200 && _new.Count > 0 && _new.Peek().At <= now; i++) Take(_new.Dequeue());
            if (_groups.Count == 0) return;
            Look(); if (_eyeCount == 0) return;
            GameObject typing = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (!ReferenceEquals(typing, _typing)) { _typing = typing; Canvas c = typing != null ? typing.GetComponentInParent<Canvas>(true) : null; _typingOn = c != null ? c.rootCanvas : null; }
            int hide = 40;        // (labels switched off a frame at most: that is work too)
            for (int gi = _groups.Count - 1; gi >= 0; gi--)
            {
                Group g = _groups[gi]; if (g.Root == null) { _groups.RemoveAt(gi); Forget(g); continue; }
                Quaternion inv = Quaternion.Inverse(g.Root.rotation); Vector3 o = g.Root.position;
                for (int i = 0; i < _eyeCount; i++) { _in[i] = _eyes[i]; _in[i].From = inv * (_eyes[i].From - o); _in[i].Along = inv * _eyes[i].Along; }
                // what rests: is any of it about to be seen? (each one, each frame)
                List<Thing> off = g.Off; long t0 = 0;
                for (int i = off.Count - 1; i >= 0; i--)
                {
                    Thing t = off[i]; if (!Paused && !Seen(ref t.P)) continue;
                    if (t0 == 0) t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    off[i] = off[off.Count - 1]; off.RemoveAt(off.Count - 1); if (t.B == null) continue;
                    bool long1 = now - t.Last > 0.5f; t.Last = now; t.Off = false; g.On.Add(t); Show(t, long1); Shown++;
                }
                if (t0 != 0) { double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; ShowMs += ms; if (ms > Longest) Longest = ms; }
                // in turns: where they are now (a part can be carried)
                for (int k = (off.Count + 31) / 32; k > 0 && off.Count > 0; k--)
                {
                    if (g.NextOff >= off.Count) g.NextOff = 0; Thing t = off[g.NextOff];
                    if (t.T == null) { off[g.NextOff] = off[off.Count - 1]; off.RemoveAt(off.Count - 1); continue; }
                    t.P = inv * (t.T.position - o); g.NextOff++;
                }
                if (Paused) continue;
                List<Thing> on = g.On;
                for (int k = (on.Count + 15) / 16; k > 0 && on.Count > 0; k--)
                {
                    if (g.Next >= on.Count) g.Next = 0; Thing t = on[g.Next];
                    if (t.T == null || t.B == null) { on[g.Next] = on[on.Count - 1]; on.RemoveAt(on.Count - 1); continue; }
                    t.P = inv * (t.T.position - o);
                    if (Seen(ref t.P)) { t.Last = now; g.Next++; continue; }
                    if (t.K == Kind.Label ? (hide <= 0 || now - t.Last < LabelWait || !t.B.enabled || ReferenceEquals(t.B, _typingOn)) : !t.B.enabled) { g.Next++; continue; }        // (off already: that is Performance+'s doing, or the game's)
                    if (t.K == Kind.Label) hide--;
                    t.B.enabled = false; if (t.B2 != null) t.B2.enabled = false; t.Off = true; t.Last = now; Hidden++;
                    on[g.Next] = on[on.Count - 1]; on.RemoveAt(on.Count - 1); off.Add(t);
                }
            }
        }

        private static void Show(Thing t, bool longAgo)
        {
            try
            {
                t.B.enabled = true; if (t.B2 != null) t.B2.enabled = true;
                if (t.K == Kind.Hologram) { if (t.B2 != null) _auto((AutomaticVelocityHologram)t.B2); _holo((VelocityHologram)t.B); }
                else if (t.K == Kind.Tank) { var v = (FluidTankVisuals)t.B; if (longAgo) _shown(v) = _wanted(v); _tank(v); }
            }
            catch (Exception e) { Log.Once("sight-show", "out of sight: " + e); }
        }

        /// <summary>Something went wrong: everything is on again and left to the game for the rest of the session.</summary>
        public static void GiveUp()
        {
            _new.Clear();
            foreach (Group g in _groups) foreach (Thing t in g.Off) { if (t.B != null) t.B.enabled = true; if (t.B2 != null) t.B2.enabled = true; }
            _groups.Clear(); _by.Clear();
        }

        private static void Forget(Group g) { foreach (KeyValuePair<Transform, Group> k in _by) if (ReferenceEquals(k.Value, g)) { _by.Remove(k.Key); return; } }

        public static string Count()
        {
            int[] on = new int[3], off = new int[3]; foreach (Group g in _groups) { foreach (Thing t in g.On) on[(int)t.K]++; foreach (Thing t in g.Off) off[(int)t.K]++; }
            return "resting out of view: holograms " + off[0] + " of " + (on[0] + off[0]) + ", tanks " + off[1] + " of " + (on[1] + off[1]) + ", labels " + off[2] + " of " + (on[2] + off[2]) + "; switched off " + Hidden + ", on " + Shown + " (" + ShowMs.ToString("0") + " ms in all, longest " + Longest.ToString("0.0") + " ms in a frame)";
        }
    }
}
