// Searches through every object in the game.
//
// "Give me every object of this kind" makes Unity walk over everything that exists. With a very big ship drawn that is 800,000 objects and 30 to 45 ms for one
// search, and a few mods ask again and again: Demo Unlock All every frame, others once or twice a second (measured beside the Death Star: 43 % of all the time).
//
// This keeps the list itself: every object of those few kinds is written down when it is made (its constructor), and the mods' searches named below are answered
// from that list. The answer is the same one: what is gone, switched off, or only a template is left out just as Unity does. It checks itself against the real
// search (the first times, and every ten minutes) and goes back to the real search for good if it ever differs.
//
// No mod's file is changed; a mod that is not there, or searches another way, is left alone. What nobody keeps a list for goes the old way.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DecreasedRamUsage
{
    internal static class FastSearch
    {
        // (type, method): where the repeated searches are
        private static readonly string[][] Where =
        {
            new[] { "DemoUnlockAll.UnlockAllMod", "ServeEndNodes" },            // every frame
            new[] { "ShipSecurity.TerminalUi", "Idle" }, new[] { "ShipSecurity.PadlockPad", "Find" }, new[] { "ShipSecurity.CorePulse", "Update" },      // each once a second
            new[] { "DedicatedServer.HostPanel", "PauseOpen" },                 // twice a second
            new[] { "PerformancePlus.ZoomDetail", "Update" }, new[] { "PerformancePlus.ZoomDetail", "MeasurePool" },      // every two seconds
            new[] { "FunctionalBatteries.ResearchNode", "KeepBatteries" },      // every two seconds
        };

        internal sealed class Kept
        {
            public Type T; public bool Off; public int Asked, Checked; public long NextCheck;
            public readonly List<Object> All = new List<Object>(); public readonly List<long> Since = new List<long>();
        }
        private static readonly Dictionary<Type, Kept> _kept = new Dictionary<Type, Kept>();
        private static readonly List<MethodInfo> _calls = new List<MethodInfo>();

        /// <summary>Once every mod is loaded and before any world is. How many places.</summary>
        public static int Init(HarmonyLib.Harmony h)
        {
            var places = new List<MethodInfo>();
            foreach (string[] w in Where)
            {
                Type t = AccessTools.TypeByName(w[0]); MethodInfo m = t != null ? AccessTools.Method(t, w[1]) : null;
                if (m != null && !m.ContainsGenericParameters) places.Add(m);
            }
            int n = 0;
            foreach (MethodInfo m in places)
                try
                {
                    // first what it looks for: each kind has to be one whose making can be seen
                    var kinds = PatchProcessor.GetOriginalInstructions(m).Select(i => Kind(i.operand as MethodInfo)).Where(k => k != null).Distinct().ToList();
                    if (kinds.Count == 0) continue;
                    foreach (Type k in kinds) Keep(h, k);
                    h.Patch(m, transpiler: new HarmonyMethod(typeof(FastSearch), nameof(Swap)));
                    n++;
                }
                catch (Exception e) { Log.Msg("  FastSearch: " + m.DeclaringType.FullName + "." + m.Name + " keeps searching as before (" + e.Message + ")"); }
            return n;
        }

        /// <summary>The kind one of Unity's searches looks for (null: not such a search, or a kind made by Unity itself).</summary>
        private static Type Kind(MethodInfo c)
        {
            if (c == null || !c.IsGenericMethod || (c.DeclaringType != typeof(Object) && c.DeclaringType != typeof(Resources))) return null;
            if (Ours(c) == null) return null;
            Type t = c.GetGenericArguments()[0];
            return typeof(MonoBehaviour).IsAssignableFrom(t) || typeof(ScriptableObject).IsAssignableFrom(t) ? t : null;
        }

        private static MethodInfo Ours(MethodInfo c)
        {
            Type[] p = c.GetParameters().Select(x => x.ParameterType).ToArray(); string mine = null;
            if (c.DeclaringType == typeof(Resources) && c.Name == "FindObjectsOfTypeAll" && p.Length == 0) mine = nameof(Everything);
            else if (c.DeclaringType == typeof(Object) && c.Name == "FindObjectsByType" && p.Length == 1 && p[0] == typeof(FindObjectsSortMode)) mine = nameof(Active);
            else if (c.DeclaringType == typeof(Object) && c.Name == "FindFirstObjectByType" && p.Length == 0) mine = nameof(First);
            else if (c.DeclaringType == typeof(Object) && c.Name == "FindFirstObjectByType" && p.Length == 1 && p[0] == typeof(FindObjectsInactive)) mine = nameof(FirstOf);
            return mine == null ? null : typeof(FastSearch).GetMethod(mine, BindingFlags.Static | BindingFlags.Public);
        }

        private static void Keep(HarmonyLib.Harmony h, Type t)
        {
            if (_kept.ContainsKey(t)) return;
            ConstructorInfo c = t.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (c == null || t.ContainsGenericParameters) throw new Exception(t.Name + " has no plain constructor");
            _kept[t] = new Kept { T = t };
            try { h.Patch(c, postfix: new HarmonyMethod(typeof(FastSearch), nameof(Made)) { priority = Priority.Last }); }
            catch { _kept.Remove(t); throw; }
        }

        private static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code)
        {
            foreach (CodeInstruction i in code)
            {
                MethodInfo c = i.operand as MethodInfo; Type k = Kind(c);
                if (k != null && _kept.ContainsKey(k)) { i.opcode = OpCodes.Call; i.operand = Ours(c).MakeGenericMethod(k); }
                yield return i;
            }
        }

        // (also runs on Unity's loading thread, and before the object is wired up: only written down here)
        private static void Made(object __instance, MethodBase __originalMethod)
        {
            Kept k; if (!_kept.TryGetValue(__originalMethod.DeclaringType, out k)) return;
            lock (k) { k.All.Add((Object)__instance); k.Since.Add(Stopwatch.GetTimestamp()); }
        }

        private static List<T> Living<T>(Kept k) where T : Object
        {
            var l = new List<T>(); long now = Stopwatch.GetTimestamp(), old = now - 60 * Stopwatch.Frequency; int to = 0;
            lock (k)
            {
                for (int i = 0; i < k.All.Count; i++)
                {
                    Object o = k.All[i]; bool here = o != null;
                    if (here && Whole(o)) l.Add((T)o);
                    if (!here && k.Since[i] < old) continue;        // (gone; one just being made is looked at again)
                    k.All[to] = o; k.Since[to] = k.Since[i]; to++;
                }
                k.All.RemoveRange(to, k.All.Count - to); k.Since.RemoveRange(to, k.Since.Count - to);
            }
            return l;
        }

        // (one that is just being loaded, or taken apart as a world closes, can be there for a moment without its game object: Unity's search does not give that out)
        private static bool Whole(Object o) { Component c = o as Component; return ReferenceEquals(c, null) || !ReferenceEquals(c.gameObject, null); }

        private static bool InScene(Object o, bool inactiveToo)
        {
            Component c = o as Component;
            if (c == null || (o.hideFlags & HideFlags.DontSave) == HideFlags.DontSave) return false;
            GameObject g = c.gameObject;
            return g != null && g.scene.IsValid() && (inactiveToo || g.activeInHierarchy);
        }

        // ---- what the mods call instead

        // (should anything go wrong with the list, that one search is done the real way: a mod never gets an error it would not have had)

        public static T[] Everything<T>() where T : Object
        {
            Kept k = _kept[typeof(T)]; if (k.Off) return Resources.FindObjectsOfTypeAll<T>();
            List<T> l; try { l = Living<T>(k); } catch (Exception e) { Wrong(k, e); return Resources.FindObjectsOfTypeAll<T>(); }
            return Sure(k, l, () => Resources.FindObjectsOfTypeAll<T>());
        }

        public static T[] Active<T>(FindObjectsSortMode sort) where T : Object
        {
            Kept k = _kept[typeof(T)]; if (k.Off) return Object.FindObjectsByType<T>(sort);
            List<T> l;
            try { l = Living<T>(k); l.RemoveAll(o => !InScene(o, false)); if (sort == FindObjectsSortMode.InstanceID) l.Sort((a, b) => a.GetInstanceID().CompareTo(b.GetInstanceID())); }
            catch (Exception e) { Wrong(k, e); return Object.FindObjectsByType<T>(sort); }
            return Sure(k, l, () => Object.FindObjectsByType<T>(sort));
        }

        public static T First<T>() where T : Object { return FirstOf<T>(FindObjectsInactive.Exclude); }
        public static T FirstOf<T>(FindObjectsInactive which) where T : Object
        {
            Kept k = _kept[typeof(T)]; if (k.Off) return Object.FindFirstObjectByType<T>(which);
            List<T> l; try { l = Living<T>(k); l.RemoveAll(o => !InScene(o, which == FindObjectsInactive.Include)); } catch (Exception e) { Wrong(k, e); return Object.FindFirstObjectByType<T>(which); }
            T[] a = Sure(k, l, () => Object.FindObjectsByType<T>(which, FindObjectsSortMode.InstanceID));
            T best = null; foreach (T o in a) if (best == null || o.GetInstanceID() < best.GetInstanceID()) best = o;
            return best;
        }

        private static void Wrong(Kept k, Exception e) { Log.Once("search-error-" + k.T.FullName, "FastSearch: " + k.T.Name + " was searched for the old way once: " + e); }

        /// <summary>Now and then the real search too: the same ones, or never from the list again.</summary>
        private static T[] Sure<T>(Kept k, List<T> mine, Func<T[]> real) where T : Object
        {
            long now = Stopwatch.GetTimestamp(); k.Asked++;
            if (k.Asked == 1)
            {
                // those made before this was listening (what the game's first scene holds)
                Object[] there = Resources.FindObjectsOfTypeAll(k.T); lock (k) { var has = new HashSet<Object>(k.All); foreach (Object o in there) if (has.Add(o)) { k.All.Add(o); k.Since.Add(now); } }
                k.Checked++; return real();
            }
            if (k.Asked > 4 && now < k.NextCheck) return mine.ToArray();
            k.NextCheck = now + (DecreasedRamUsageMod.TestCommands.Value ? 15 : 600) * Stopwatch.Frequency; k.Checked++;
            T[] r = real();
            if (r.Length == mine.Count && new HashSet<T>(mine).SetEquals(r)) return r;
            k.Off = true; lock (k) { k.All.Clear(); k.Since.Clear(); }
            Log.Once("search-" + k.T.FullName, "FastSearch: the list of " + k.T.Name + " had " + mine.Count + " where Unity finds " + r.Length + "; it is searched for the old way from now on");
            return r;
        }

        public static string Say()
        {
            return "searches answered from a list: " + (_kept.Count == 0 ? "none" : string.Join(", ", _kept.Values.Select(k => k.T.Name + " " + k.Asked.ToString("N0", CultureInfo.InvariantCulture) + " times (" + k.All.Count + " kept, checked " + k.Checked + " times" + (k.Off ? ", DIFFERED: off" : "") + ")").ToArray()));
        }
    }
}
