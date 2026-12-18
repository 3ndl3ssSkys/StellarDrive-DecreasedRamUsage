// The text boxes on a ship's parts (about 2,200 on a 100 m ship: every constant, transmitter, display ... has one).
//
// Base game (Unity's UI): each frame it works out again which part of every text box can be seen, and tells each text in it: 8 ms a frame there, also for boxes far too
// small to read. A part's box does not change its shape, so those are done in turns, all of them within 16 frames; at once when something is put in or taken out, or
// the box is new, and every frame for the one you are typing in. Menus and the HUD are done each frame as before.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Ships.Visuals;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DecreasedRamUsage
{
    internal static class FastMasks
    {
        private static FieldInfo _set, _listOf; private static AccessTools.FieldRef<object, int> _enabled; private static AccessTools.FieldRef<RectMask2D, bool> _again, _force;
        private static readonly HashSet<RectMask2D> _parts = new HashSet<RectMask2D>(), _others = new HashSet<RectMask2D>();
        private static object _clippers; private static List<IClipper> _list; private static int _turn, _cleanAt; private static GameObject _typing; private static RectMask2D _typingIn;
        public static int Parts { get { return _parts.Count; } }

        public static void Init(HarmonyLib.Harmony h)
        {
            MethodInfo cull = AccessTools.Method(typeof(ClipperRegistry), "Cull"); _set = AccessTools.Field(typeof(ClipperRegistry), "m_Clippers");
            if (cull == null || _set == null) throw new Exception("this game's text boxes work another way");
            _listOf = AccessTools.Field(_set.FieldType, "m_List"); _enabled = AccessTools.FieldRefAccess<int>(_set.FieldType, "m_EnabledObjectCount");
            _again = AccessTools.FieldRefAccess<RectMask2D, bool>("m_ShouldRecalculateClipRects"); _force = AccessTools.FieldRefAccess<RectMask2D, bool>("m_ForceClip");
            if (_listOf == null || _listOf.FieldType != typeof(List<IClipper>)) throw new Exception("this game's text boxes are listed another way");
            h.Patch(cull, prefix: new HarmonyMethod(typeof(FastMasks), nameof(Cull)));
        }

        private static bool Cull(ClipperRegistry __instance)
        {
            object set = _set.GetValue(__instance); if (!ReferenceEquals(set, _clippers)) { _clippers = set; _list = (List<IClipper>)_listOf.GetValue(set); }
            int count = _enabled(set); if (count < 100) return true;
            _turn = (_turn + 1) & 15;
            GameObject typing = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (!ReferenceEquals(typing, _typing)) { _typing = typing; _typingIn = typing != null ? typing.GetComponentInChildren<RectMask2D>() : null; }
            for (int i = 0; i < count && i < _list.Count; i++)
            {
                IClipper c = _list[i]; RectMask2D m;
                if (((i + _turn) & 15) != 0 && (m = c as RectMask2D) != null)
                {
                    if (_parts.Contains(m)) { if (!_again(m) && !_force(m) && !ReferenceEquals(m, _typingIn)) continue; }
                    else if (!_others.Contains(m)) (m != null && m.GetComponentInParent<ShipPartVisuals>(true) != null ? _parts : _others).Add(m);
                }
                c.PerformClipping();
            }
            if (++_cleanAt > 2000) { _cleanAt = 0; _parts.RemoveWhere(x => x == null); _others.RemoveWhere(x => x == null); }
            return false;
        }
    }
}
