// Only with the TestCommands setting on when the game starts: how much memory each step of loading a ship takes, measured around the step itself.
//   layers         each step since the start: how often, how long, and what it added (this process's private memory, Unity's own count, the managed heap)
//   parts          what each kind of part on the ships near you is made of, and what building one cost
//   hitches        each step Performance+ and GameTweaks do every frame: how long in all, and the longest one (to find what makes frames stutter)
// A step inside another is counted in both. The managed numbers include garbage not collected yet.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Ships.Interface.Model.Parts;
using Ships.Visuals;
using UnityEngine;
using UnityEngine.Profiling;
using Object = UnityEngine.Object;

namespace DecreasedRamUsage
{
    internal static class Layers
    {
        private sealed class Step { public string Name; public long Count, Private, Unity, Managed, Ticks; }
        private struct Now { public Step S; public long Private, Unity, Managed, Ticks; }
        private static readonly Dictionary<MethodBase, Step> _steps = new Dictionary<MethodBase, Step>();
        private static readonly Dictionary<string, Step> _parts = new Dictionary<string, Step>();
        private static readonly Stack<Now> _open = new Stack<Now>();

        public static void Init(HarmonyLib.Harmony h)
        {
            int n = 0;
            foreach (string m in new[]
            {
                "Saving.Services.IO.SaveFileReader:ReadGame", "Managers.Server.Saving.ServerStateLoader:LoadWorldFromFileEntry", "Ships.Services.ShipsServerTracker:LoadShip", "Ships.Physics.ShipServerPhysics:CreateColliderObject",
                "Managers.Server.Network.MasterSync:WriteFull", "Managers.Server.Network.MasterSync:Read", "Ships.Services.ShipsClientTracker:TrackShip",
                "Ships.TrackedShipClient:LoadRigidbody", "Ships.TrackedShipClient:LoadVisuals", "Ships.TrackedShip:CreateInteriorColliderObject",
                "Ships.Visuals.ShipHullVisuals:UpdateHull", "Ships.Services.HullMeshBuilder:BuildChunkMesh", "Ships.Physics.Collision.ShipHullColliders:UpdateColliders", "Ships.Rooms.ShipRoomsVoxelUpdater:UpdateRooms",
                "Ships.Physics.ShipInteractionColliders:AddStatefulPart", "Ships.Physics.Collision.ShipStatefulColliders:AddStatefulPart", "Ships.Visuals.ShipPartVisuals:AddStatefulPart", "Ships.Visuals.ShipPartVisuals:InitializeStatefulPart",
                "Ships.Cables.CablesVisuals:LoadCableVisual", "Ships.Cables.CablesVisuals:UpdateLoadedCables",
            })
                try
                {
                    string[] p = m.Split(':');
                    MethodInfo mi = AccessTools.Method(AccessTools.TypeByName(p[0]), p[1]);
                    if (mi == null) { Log.Msg("  layers: no " + m); continue; }
                    _steps[mi] = new Step { Name = p[0].Substring(p[0].LastIndexOf('.') + 1) + "." + p[1] };
                    h.Patch(mi, prefix: new HarmonyMethod(typeof(Layers), nameof(Enter)) { priority = Priority.First }, finalizer: new HarmonyMethod(typeof(Layers), nameof(Leave)));
                    n++;
                }
                catch (Exception e) { Log.Msg("  layers: " + m + " not measured (" + e.Message + ")"); }
            h.Patch(AccessTools.Method(typeof(ShipPartVisuals), "AddStatefulPart"), prefix: new HarmonyMethod(typeof(Layers), nameof(PartEnter)), finalizer: new HarmonyMethod(typeof(Layers), nameof(Leave)));
            Log.Msg("  layers: measuring " + n + " steps (TestCommands is on)");
        }

        // ---- other mods' steps every frame (time only)

        private sealed class Beat { public string Name; public long Count, Ticks, Worst, Over20; }
        private static readonly Dictionary<MethodBase, Beat> _beats = new Dictionary<MethodBase, Beat>();

        /// <summary>Once every mod is loaded.</summary>
        public static void InitMods(HarmonyLib.Harmony h)
        {
            var todo = new List<MethodInfo>();
            const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.GetName().Name;
                if (!n.StartsWith("Performance") && !n.StartsWith("GameTweaks")) continue;
                Type[] types; try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
                foreach (Type t in types)
                {
                    if (t == null || t.ContainsGenericParameters || t.IsInterface) continue;
                    foreach (string m in new[] { "Update", "LateUpdate", "OnUpdate", "OnLateUpdate", "Tick", "Scan", "TakeNew", "MeasurePool", "WatchBodies", "WatchCables", "WatchCarried", "WatchSmall", "Rebuild" })
                        foreach (MethodInfo mi in t.GetMethods(any)) if (mi.Name == m && !mi.IsAbstract && !mi.ContainsGenericParameters) todo.Add(mi);
                }
            }
            foreach (MethodInfo mi in todo)
                try
                {
                    _beats[mi] = new Beat { Name = mi.DeclaringType.FullName + "." + mi.Name };
                    h.Patch(mi, prefix: new HarmonyMethod(typeof(Layers), nameof(BeatIn)) { priority = Priority.First }, postfix: new HarmonyMethod(typeof(Layers), nameof(BeatOut)) { priority = Priority.Last });
                }
                catch { _beats.Remove(mi); }
            Log.Msg("  hitches: timing " + _beats.Count + " steps of Performance+ and GameTweaks (TestCommands is on)");
        }

        private static void BeatIn(out long __state) { __state = Stopwatch.GetTimestamp(); }
        private static void BeatOut(MethodBase __originalMethod, long __state)
        {
            Beat b;
            if (!_beats.TryGetValue(__originalMethod, out b)) return;
            long t = Stopwatch.GetTimestamp() - __state;
            b.Count++; b.Ticks += t; if (t > b.Worst) b.Worst = t; if (t * 50 > Stopwatch.Frequency) b.Over20++;
        }

        /// <summary>What was timed since the last time this was asked.</summary>
        public static void Hitches()
        {
            double ms = 1000.0 / Stopwatch.Frequency;
            Report.Out("other mods' steps since the last `hitches`, the longest single ones first:");
            foreach (Beat b in _beats.Values.Where(x => x.Count > 0).OrderByDescending(x => x.Worst).Take(30))
                Report.Out("  " + b.Name + ": longest " + (b.Worst * ms).ToString("N1", CultureInfo.InvariantCulture) + " ms, over 20 ms " + b.Over20 + " times, " + (b.Ticks * ms).ToString("N0", CultureInfo.InvariantCulture) + " ms in " + b.Count.ToString("N0") + " calls (" + (b.Ticks * ms / b.Count).ToString("N3", CultureInfo.InvariantCulture) + " each)");
            foreach (Beat b in _beats.Values) { b.Count = b.Ticks = b.Worst = b.Over20 = 0; }
        }

        private static void Open(Step s)
        {
            _open.Push(new Now { S = s, Private = Report.Private(), Unity = Profiler.GetTotalAllocatedMemoryLong(), Managed = GC.GetTotalMemory(false), Ticks = Stopwatch.GetTimestamp() });
        }
        private static void Enter(MethodBase __originalMethod) { Open(_steps[__originalMethod]); }
        private static void PartEnter(StatefulPart part)
        {
            Step s; string k = part.Settings.id + " " + part.Settings.name;
            if (!_parts.TryGetValue(k, out s)) _parts[k] = s = new Step { Name = k };
            Open(s);
        }
        private static void Leave()
        {
            if (_open.Count == 0) return;
            Now n = _open.Pop();
            n.S.Count++;
            n.S.Ticks += Stopwatch.GetTimestamp() - n.Ticks;
            n.S.Private += Report.Private() - n.Private;
            n.S.Unity += Profiler.GetTotalAllocatedMemoryLong() - n.Unity;
            n.S.Managed += GC.GetTotalMemory(false) - n.Managed;
        }

        private static string Line(Step s)
        {
            return "  " + s.Name + ": " + s.Count.ToString("N0") + " times, " + (s.Ticks * 1000 / Stopwatch.Frequency).ToString("N0") + " ms, private " + Report.Mb(s.Private) + ", Unity " + Report.Mb(s.Unity) + ", managed with garbage " + Report.Mb(s.Managed);
        }

        public static void Write()
        {
            Report.Out("steps of loading, since the start:");
            foreach (Step s in _steps.Values.Where(x => x.Count > 0).OrderByDescending(x => x.Private)) Report.Out(Line(s));
            Report.Out("room updates with something to do: " + SmallRooms.Updates.ToString("N0") + ", " + SmallRooms.Changes.ToString("N0") + " changes, " + SmallRooms.UpdateMs.ToString("N0") + " ms in all, worst " + SmallRooms.WorstMs.ToString("N0") + " ms, "
                + SmallRooms.UpdatesWithSeams + " left with seams; meshes of gone cables freed: " + CableMeshes.Freed.ToString("N0") + "; Performance+'s merged meshes let go of in RAM: " + MergedMeshes.Meshes.ToString("N0") + ", " + Report.Mb(MergedMeshes.Freed) + " (all rebuilds counted)");
            Report.Out(FastSearch.Say()); Report.Out(QuietShips.Say()); Report.Out(FreeFlight.Say()); Report.Out(StillShip.Say()); Report.Out(StillPicture.Say()); Report.Out(OutOfSight.Count()); Report.Out("part texts checked in turns: " + FastTexts.Parts + ", text boxes " + FastMasks.Parts + "; labels: " + FastLabels.Count + ", turned " + FastLabels.Turned.ToString("N0") + " times");
            Report.Out("building each kind of part's looks (AddStatefulPart), the biggest 30:");
            foreach (Step s in _parts.Values.OrderByDescending(x => x.Unity).Take(30)) Report.Out(Line(s) + " = " + (s.Unity / 1024.0 / Math.Max(1, s.Count)).ToString("N1", CultureInfo.InvariantCulture) + " KB of Unity's each");
        }

        private sealed class Made { public int Parts; public readonly Dictionary<string, int> Has = new Dictionary<string, int>(); }

        public static void Parts()
        {
            var kinds = new Dictionary<string, Made>(); var all = new Made();
            foreach (ShipPartVisuals v in Object.FindObjectsByType<ShipPartVisuals>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                foreach (Transform t in v.transform)
                {
                    if (t.GetComponent<ShipHullVisualChunk>() != null) continue;
                    int u = t.name.LastIndexOf('_');
                    string k = u > 0 ? t.name.Substring(0, u) : t.name;
                    Made m; if (!kinds.TryGetValue(k, out m)) kinds[k] = m = new Made();
                    m.Parts++; all.Parts++;
                    foreach (Component c in t.GetComponentsInChildren<Component>(true))
                    {
                        if (c == null) continue;
                        Count(m, all, c is Transform ? "GameObject" : c.GetType().Name);
                        MeshRenderer r = c as MeshRenderer;
                        if (r != null) foreach (Material mat in r.sharedMaterials) if (mat != null && mat.name.EndsWith("(Instance)")) Count(m, all, "own material");
                    }
                }
            Report.Out("parts drawn near here: " + all.Parts.ToString("N0") + ", made of: " + Text(all, 1));
            foreach (var k in kinds.OrderByDescending(x => x.Value.Has.Values.Sum()).Take(30)) Report.Out("  " + k.Key + " x " + k.Value.Parts + ", each: " + Text(k.Value, k.Value.Parts));
        }

        private static void Count(Made a, Made b, string what)
        {
            int n; a.Has.TryGetValue(what, out n); a.Has[what] = n + 1;
            b.Has.TryGetValue(what, out n); b.Has[what] = n + 1;
        }

        private static string Text(Made m, int per)
        {
            return string.Join(", ", m.Has.OrderByDescending(x => x.Value).Take(14).Select(x => (x.Value / (double)per).ToString("0.#", CultureInfo.InvariantCulture) + " " + x.Key).ToArray());
        }
    }
}
