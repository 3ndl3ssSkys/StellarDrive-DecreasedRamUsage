// PLAYER'S SIDE ONLY. The speed written over each pilot seat.
//
// Base game: every seat writes the ship's speed out anew in each frame, and while the ship speeds up that is another number each time, so each text is made anew: with 75 of a big ship's
// seats in view 40 ms a frame (12-04, EndlessSkys: walking goes on after he has stopped - his feet only hear of it in the next frame).
// Here: the seats within 6 m, and the one the player sits in, as ever. The others write it ten times a second, in turns. Where the text and the arrow are is worked out in every frame as before.
using System;
using System.Collections.Generic;
using HarmonyLib;
using Ships.Parts.MainControl.Hologram;
using TMPro;
using UnityEngine;

namespace DecreasedRamUsage
{
    internal static class SeatSpeeds
    {
        private const float Close = 6f, Every = 0.1f;
        private sealed class Seat { public float Next; public string Text; }
        private static readonly Dictionary<VelocityHologram, Seat> _seats = new Dictionary<VelocityHologram, Seat>();
        private static AccessTools.FieldRef<VelocityHologram, TMP_Text> _label; private static Camera _cam; private static int _frame = -1, _turn; private static Vector3 _eye; private static float _now, _clean; private static VelocityHologram _at;
        public static long Kept, Written;

        public static void Init(HarmonyLib.Harmony h)
        {
            _label = AccessTools.FieldRefAccess<VelocityHologram, TMP_Text>("_speedLabel"); var m = AccessTools.Method(typeof(VelocityHologram), "UpdateVelocityText"); var f = AccessTools.Method(typeof(Core.Services.UnitFormatsProvider), "FormatSpeed");
            if (m == null || f == null) throw new Exception("the seats write their speed another way");
            h.Patch(m, prefix: new HarmonyMethod(typeof(SeatSpeeds), nameof(In)), finalizer: new HarmonyMethod(typeof(SeatSpeeds), nameof(Out)));
            h.Patch(f, prefix: new HarmonyMethod(typeof(SeatSpeeds), nameof(Say)) { priority = Priority.First });
        }

        private static void In(VelocityHologram __instance) { _at = __instance; }
        private static void Out() { _at = null; }

        // (asked for the words only from in there: a seat that isn't due says what it said, and the same words cost nothing)
        private static bool Say(ref string __result)
        {
            VelocityHologram v = _at; if (v == null) return true;
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount; _now = Time.unscaledTime; if (_cam == null) _cam = Camera.main; _eye = _cam != null ? _cam.transform.position : Vector3.zero;
                if (_now > _clean) { _clean = _now + 30f; List<VelocityHologram> gone = null; foreach (VelocityHologram k in _seats.Keys) if (k == null) (gone ?? (gone = new List<VelocityHologram>())).Add(k); if (gone != null) foreach (VelocityHologram k in gone) _seats.Remove(k); }
            }
            if (_cam == null || (v.transform.position - _eye).sqrMagnitude < Close * Close) return true;
            Seat s; if (!_seats.TryGetValue(v, out s)) _seats[v] = s = new Seat { Next = _now + (_turn++ % 10) * Every * 0.1f };
            TMP_Text t = _label(v); if (_now >= s.Next || t == null || string.IsNullOrEmpty(t.text)) { s.Next = Mathf.Max(s.Next + Every, _now + Every * 0.5f); Written++; return true; }
            __result = t.text; Kept++; return false;
        }
    }
}
