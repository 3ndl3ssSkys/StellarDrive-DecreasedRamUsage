// The small texts on a ship's parts (sockets, gauges, displays: about 7,500 texts and 2,800 turning labels on a 100 m ship).
//
// Base game, every frame, near or far, seen or not:
//   texts     TextMeshPro asks every text how big it is now, in case it has to be drawn sharper: 8 ms a frame there. A part's text does not change size, so those are
//             asked in turns, all of them within 16 frames; a new one every frame for its first second. Every other text (menus, the HUD) is asked each frame as before.
//   labels    each socket's label turns so that it is never upside down for you: 3.5 ms a frame, and since it is turned anew each time the game also draws it up
//             again. There are only two ways it can stand (four for some), so here it is turned when the way changes. All of them are still done the game's own way
//             in turns, within 16 frames, so nothing can stay wrong.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Players.Utils;
using Ships.Visuals;
using TMPro;
using UnityEngine;

namespace DecreasedRamUsage
{
    internal static class FastTexts
    {
        private sealed class Entry { public TMP_Text T; public int Id, At, Frames; }
        private static readonly Dictionary<int, Entry> _mine = new Dictionary<int, Entry>();
        private static readonly List<Entry> _new = new List<Entry>(), _parts = new List<Entry>();
        private static Action<TMP_Text> _update; private static AccessTools.FieldRef<TMP_Text, bool> _animated;
        private static MethodInfo _register, _unregister; private static TMP_UpdateManager _manager; private static bool _handing; private static int _next; private static readonly HashSet<int> _known = new HashSet<int>();
        public static int Parts { get { return _parts.Count; } }

        public static void Init(HarmonyLib.Harmony h)
        {
            MethodInfo up = AccessTools.Method(typeof(TMP_Text), "InternalUpdate"), re = AccessTools.Method(typeof(TMP_UpdateManager), "DoRebuilds");
            _register = AccessTools.Method(typeof(TMP_UpdateManager), "InternalRegisterTextObjectForUpdate"); _unregister = AccessTools.Method(typeof(TMP_UpdateManager), "InternalUnRegisterTextObjectForUpdate");
            if (up == null || re == null || _register == null || _unregister == null) throw new Exception("this game's TextMeshPro works another way");
            _update = AccessTools.MethodDelegate<Action<TMP_Text>>(up, null, true);
            _animated = AccessTools.FieldRefAccess<TMP_Text, bool>("m_isUsingLegacyAnimationComponent");
            h.Patch(_register, prefix: new HarmonyMethod(typeof(FastTexts), nameof(Register)));
            h.Patch(_unregister, prefix: new HarmonyMethod(typeof(FastTexts), nameof(Unregister)));
            h.Patch(re, prefix: new HarmonyMethod(typeof(FastTexts), nameof(Frame)));
        }

        private static bool Register(TMP_UpdateManager __instance, TMP_Text textObject)
        {
            if (_handing) return true;
            _manager = __instance; int id = textObject.GetInstanceID();
            if (_mine.ContainsKey(id)) return false;
            // (a part's text seen before comes back when its label is switched on again: it is the same size as it was)
            if (_known.Contains(id)) { var k = new Entry { T = textObject, Id = id, At = _parts.Count, Frames = -1 }; _mine[id] = k; _parts.Add(k); return false; }
            var e = new Entry { T = textObject, Id = id, At = _new.Count }; _mine[id] = e; _new.Add(e);
            return false;
        }

        private static bool Unregister(TMP_Text textObject)
        {
            Entry e; int id = textObject.GetInstanceID();
            if (!_mine.TryGetValue(id, out e)) return true;
            _mine.Remove(id); Out(e.Frames < 0 ? _parts : _new, e);
            return false;
        }

        private static void Out(List<Entry> l, Entry e) { Entry last = l[l.Count - 1]; l[e.At] = last; last.At = e.At; l.RemoveAt(l.Count - 1); }

        private static void Frame()
        {
            try
            {
                for (int i = _new.Count - 1; i >= 0; i--)
                {
                    if (i >= _new.Count) continue;
                    Entry e = _new[i];
                    if (e.T == null) { _mine.Remove(e.Id); Out(_new, e); continue; }
                    _update(e.T);
                    if (++e.Frames < 60) continue;
                    Out(_new, e);
                    if (!_animated(e.T) && e.T.GetComponentInParent<ShipPartVisuals>(true) != null) { e.Frames = -1; e.At = _parts.Count; _parts.Add(e); _known.Add(e.Id); }
                    else { _mine.Remove(e.Id); _handing = true; try { _register.Invoke(_manager, new object[] { e.T }); } finally { _handing = false; } }
                }
                int n = (_parts.Count + 15) / 16;
                for (int k = 0; k < n && _parts.Count > 0; k++)
                {
                    if (_next >= _parts.Count) _next = 0;
                    Entry e = _parts[_next];
                    if (e.T == null) { _mine.Remove(e.Id); Out(_parts, e); continue; }
                    _next++; _update(e.T);
                }
            }
            catch (Exception e) { Log.Once("texts", "part texts: " + e); }
        }
    }

    internal static class FastLabels
    {
        private sealed class Label { public MonoBehaviour B; public Transform T, Surface, Cam; public Vector3 A, C; public int Way; public bool Four; }
        private sealed class Group { public Transform Root; public readonly List<Label> L = new List<Label>(); public int Next; }
        private static readonly Dictionary<Transform, Group> _by = new Dictionary<Transform, Group>(); private static readonly List<Group> _groups = new List<Group>();
        private static AccessTools.FieldRef<LookAtPlayerFlat2Sides, Transform> _s2, _c2; private static AccessTools.FieldRef<LookAtPlayerFlat2Sides, Vector3> _up2; private static AccessTools.FieldRef<LookAtPlayerFlat4Sides, Transform> _s4, _c4;
        public static int Count { get { return _groups.Sum(g => g.L.Count); } }
        public static long Turned;

        public static void Init(HarmonyLib.Harmony h)
        {
            _s2 = AccessTools.FieldRefAccess<LookAtPlayerFlat2Sides, Transform>("surface"); _c2 = AccessTools.FieldRefAccess<LookAtPlayerFlat2Sides, Transform>("_cameraTransform"); _up2 = AccessTools.FieldRefAccess<LookAtPlayerFlat2Sides, Vector3>("_canvasInitialLocalUp");
            _s4 = AccessTools.FieldRefAccess<LookAtPlayerFlat4Sides, Transform>("surface"); _c4 = AccessTools.FieldRefAccess<LookAtPlayerFlat4Sides, Transform>("_cameraTransform");
            if (AccessTools.Method(typeof(LookAtPlayerFlat2Sides), "UpdateRotation") == null || AccessTools.Method(typeof(LookAtPlayerFlat4Sides), "UpdateRotation") == null) throw new Exception("the game's labels turn another way");
            MethodInfo a = AccessTools.Method(typeof(LookAtPlayerFlat2Sides), "Start"), b = AccessTools.Method(typeof(LookAtPlayerFlat4Sides), "Start");
            if (a == null || b == null) throw new Exception("the game's labels work another way");
            h.Patch(a, postfix: new HarmonyMethod(typeof(FastLabels), nameof(Started2))); h.Patch(b, postfix: new HarmonyMethod(typeof(FastLabels), nameof(Started4)));
        }

        private static void Started2(LookAtPlayerFlat2Sides __instance) { Take(__instance, _s2(__instance), _c2(__instance), false); }
        private static void Started4(LookAtPlayerFlat4Sides __instance) { Take(__instance, _s4(__instance), _c4(__instance), true); }

        // only a label that moves with the surface it stands on, on a ship's part; any other keeps turning itself
        private static void Take(MonoBehaviour b, Transform surface, Transform cam, bool four)
        {
            try
            {
                if (surface == null || cam == null || !b.transform.IsChildOf(surface) || b.transform == surface) return;
                ShipPartVisuals v = b.GetComponentInParent<ShipPartVisuals>(true); if (v == null) return;
                Group g; if (!_by.TryGetValue(v.transform, out g)) { _by[v.transform] = g = new Group { Root = v.transform }; _groups.Add(g); }
                var l = new Label { B = b, T = b.transform, Surface = surface, Cam = cam, Four = four }; Where(l, Quaternion.Inverse(g.Root.rotation)); l.Way = Way(l, Quaternion.Inverse(g.Root.rotation) * cam.up);
                g.L.Add(l); b.enabled = false;
            }
            catch (Exception e) { Log.Once("labels-take", "labels: " + e); }
        }

        /// <summary>The ways it can stand, as seen from the ship.</summary>
        private static void Where(Label l, Quaternion toShip)
        {
            Quaternion r = toShip * l.Surface.rotation;
            if (l.Four) { l.A = r * Vector3.forward; l.C = r * Vector3.right; } else l.A = r * _up2((LookAtPlayerFlat2Sides)l.B);
        }

        private static int Way(Label l, Vector3 camUp)
        {
            float a = l.A.x * camUp.x + l.A.y * camUp.y + l.A.z * camUp.z; if (!l.Four) return a > 0f ? 1 : 0;
            float c = l.C.x * camUp.x + l.C.y * camUp.y + l.C.z * camUp.z;
            return Math.Abs(a) > Math.Abs(c) ? (a > 0f ? 0 : 1) : (c > 0f ? 2 : 3);
        }

        // (the game's own turning, for the way worked out here. Left to work it out again itself, it came to the other one when a label stood exactly across your view, and then the
        // label was upside down for up to 16 frames after you looked on)
        private static void Turn(Label l)
        {
            Quaternion s = l.Surface.rotation; Vector3 up = l.Four ? (l.Way == 0 ? Vector3.forward : l.Way == 1 ? Vector3.back : l.Way == 2 ? Vector3.right : Vector3.left) : (l.Way == 1 ? _up2((LookAtPlayerFlat2Sides)l.B) : -_up2((LookAtPlayerFlat2Sides)l.B));
            l.T.rotation = Quaternion.LookRotation(-(s * Vector3.up), s * up); Turned++;
        }

        /// <summary>Every frame.</summary>
        public static void Update()
        {
            for (int gi = _groups.Count - 1; gi >= 0; gi--)
            {
                Group g = _groups[gi];
                if (g.Root == null) { _groups.RemoveAt(gi); foreach (Transform k in _by.Where(x => x.Value == g).Select(x => x.Key).ToList()) _by.Remove(k); continue; }
                List<Label> all = g.L; if (all.Count == 0) continue;
                Quaternion toShip = Quaternion.Inverse(g.Root.rotation); Transform cam = null; Vector3 up = Vector3.zero; bool ok = false;
                // in turns, the game's own way (that also finds out where a moved part's label now is)
                for (int k = (all.Count + 15) / 16; k > 0 && all.Count > 0; k--)
                {
                    if (g.Next >= all.Count) g.Next = 0;
                    Label l = all[g.Next];
                    if (l.B == null || l.Cam == null || l.Surface == null) { if (l.B != null) l.B.enabled = true; all[g.Next] = all[all.Count - 1]; all.RemoveAt(all.Count - 1); continue; }
                    g.Next++; Where(l, toShip); int w = Way(l, toShip * l.Cam.up);
                    if (w != l.Way) { l.Way = w; Turn(l); continue; }
                    // standing as it should? then it is not touched (turning it, even to the same, has the game draw it up again)
                    Vector3 stand = l.Four ? (w == 0 ? l.A : w == 1 ? -l.A : w == 2 ? l.C : -l.C) : (w == 1 ? l.A : -l.A);
                    if (Vector3.Dot(toShip * l.T.up, stand) < 0.9999f) Turn(l);
                }
                for (int i = 0; i < all.Count; i++)
                {
                    Label l = all[i];
                    if (!ReferenceEquals(l.Cam, cam)) { cam = l.Cam; ok = cam != null; if (ok) up = toShip * cam.up; }
                    if (!ok) continue;
                    int w = Way(l, up); if (w == l.Way) continue;
                    if (l.B == null) continue;
                    l.Way = w; Turn(l);
                }
            }
        }
    }
}
