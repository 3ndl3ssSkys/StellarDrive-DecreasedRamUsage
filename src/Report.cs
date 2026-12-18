// Only with the TestCommands setting on: UserData\DecreasedRamUsage\commands.txt, read every second, answers in out.txt next to it.
//   mem            memory in short (this process, the managed heap, Unity)
//   gc             a full garbage collection, then mem
//   report         mem, and what Unity's side holds: objects by kind, meshes by name
//   census         a full collection, then what the managed heap holds: every object that can be reached, by type, with one way to it
//   hitches        which of Performance+'s and GameTweaks' steps make a frame stutter (Layers.cs)
//   layers, parts  what each step of loading a ship took, and what the parts are made of (Layers.cs)
//   proof          every ship's rooms, air and hull map as one line of numbers each, the same with the mod on and off
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Core.Services;
using Ships;
using Ships.Grid.Model;
using Ships.Interface.Model.Gases;
using Ships.Interface.Model.Parts;
using Ships.Rooms;
using Ships.Services;
using UnityEngine;
using UnityEngine.Profiling;
using Object = UnityEngine.Object;

namespace DecreasedRamUsage
{
    internal static class Report
    {
        private static string Dir { get { return Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "DecreasedRamUsage"); } }
        public static void Out(string s) { Log.Msg(s); File.AppendAllText(Path.Combine(Dir, "out.txt"), DateTime.Now.ToString("HH:mm:ss ") + s + "\r\n"); }
        public static string Mb(long b) { return (b / 1048576.0).ToString("N1", CultureInfo.InvariantCulture) + " MB"; }

        public static void Commands()
        {
            string f = Path.Combine(Dir, "commands.txt");
            if (!File.Exists(f)) { Directory.CreateDirectory(Dir); return; }
            string[] lines;
            try { lines = File.ReadAllLines(f); File.Delete(f); } catch { return; }
            foreach (string l in lines)
                try
                {
                    switch (l.Trim())
                    {
                        case "mem": Mem(); break;
                        case "gc": Collect(); Mem(); break;
                        case "report": Mem(); Unity(); break;
                        case "census": Collect(); Mem(); Census(); break;
                        case "proof": Proof(); break;
                        case "layers": Layers.Write(); break;
                        case "parts": Layers.Parts(); break;
                        case "hitches": Layers.Hitches(); break;
                    }
                }
                catch (Exception e) { Out("ERROR " + l + ": " + e); }
        }

        private static void Collect()
        {
            UnityEngine.Scripting.GarbageCollector.Mode m = UnityEngine.Scripting.GarbageCollector.GCMode;
            if (m != UnityEngine.Scripting.GarbageCollector.Mode.Enabled) UnityEngine.Scripting.GarbageCollector.GCMode = UnityEngine.Scripting.GarbageCollector.Mode.Enabled;
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            if (m != UnityEngine.Scripting.GarbageCollector.Mode.Enabled) UnityEngine.Scripting.GarbageCollector.GCMode = m;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Counters { public uint cb, PageFaultCount; public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage; }
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")] private static extern bool GetProcessMemoryInfo(IntPtr p, out Counters c, uint size);

        public static long Private()
        {
            Counters c; GetProcessMemoryInfo(GetCurrentProcess(), out c, (uint)Marshal.SizeOf(typeof(Counters)));
            return (long)c.PrivateUsage;
        }

        private static void Mem()
        {
            Counters c; GetProcessMemoryInfo(GetCurrentProcess(), out c, (uint)Marshal.SizeOf(typeof(Counters)));
            Out("memory: in RAM " + Mb((long)c.WorkingSetSize) + " (most so far " + Mb((long)c.PeakWorkingSetSize) + "), private " + Mb((long)c.PrivateUsage) + " (most " + Mb((long)c.PeakPagefileUsage) + ") | managed heap " + Mb(GC.GetTotalMemory(false)) + " used of " + Mb(Profiler.GetMonoHeapSizeLong())
                + " | Unity " + Mb(Profiler.GetTotalAllocatedMemoryLong()) + " used of " + Mb(Profiler.GetTotalReservedMemoryLong()) + ", graphics " + Mb(Profiler.GetAllocatedMemoryForGraphicsDriver()));
        }

        private static void Unity()
        {
            var kinds = new Dictionary<string, long[]>();
            var meshes = new Dictionary<string, long[]>();
            long readable = 0, all = 0;
            foreach (Object o in Resources.FindObjectsOfTypeAll(typeof(Object)))
            {
                if (o == null) continue;
                long size = 0; try { size = Profiler.GetRuntimeMemorySizeLong(o); } catch { }
                long[] k; if (!kinds.TryGetValue(o.GetType().Name, out k)) kinds[o.GetType().Name] = k = new long[2];
                k[0]++; k[1] += size;
                Mesh m = o as Mesh;
                if (m == null) continue;
                long b = 0;
                for (int s = 0; s < m.vertexBufferCount; s++) b += (long)m.vertexCount * m.GetVertexBufferStride(s);
                for (int s = 0; s < m.subMeshCount; s++) b += (long)m.GetIndexCount(s) * (m.indexFormat == UnityEngine.Rendering.IndexFormat.UInt32 ? 4 : 2);
                all += b; if (m.isReadable) readable += b;
                MeshKey(m, b, meshes);
            }
            Out("Unity's objects: " + kinds.Values.Sum(k => k[0]).ToString("N0") + ", by kind (count, Unity's own size):");
            foreach (var k in kinds.OrderByDescending(x => x.Value[1]).Take(22).Union(kinds.OrderByDescending(x => x.Value[0]).Take(18))) Out("  " + k.Key + ": " + k.Value[0].ToString("N0") + ", " + Mb(k.Value[1]));
            Out("meshes: " + Mb(all) + " of vertices and triangles on the graphics side, and " + Mb(readable) + " of it a second time in RAM (readable); by name (count, bytes, vertices):");
            foreach (var k in meshes.OrderByDescending(x => x.Value[1]).Take(20)) Out("  \"" + k.Key + "\": " + k.Value[0].ToString("N0") + ", " + Mb(k.Value[1]) + ", " + k.Value[2].ToString("N0"));
            // pictures, and how big each is on the graphics side
            var tex = new Dictionary<string, long[]>(); long texAll = 0;
            foreach (Texture x in Resources.FindObjectsOfTypeAll(typeof(Texture)))
            {
                if (x == null) continue;
                long size = 0; try { size = Profiler.GetRuntimeMemorySizeLong(x); } catch { }
                texAll += size;
                string key = x.GetType().Name + " " + x.width + " x " + x.height + " " + x.graphicsFormat + (x is RenderTexture ? " \"" + x.name + "\"" : "") + (x.isReadable ? " (readable)" : "");
                long[] k; if (!tex.TryGetValue(key, out k)) tex[key] = k = new long[2];
                k[0]++; k[1] += size;
            }
            Out("pictures: " + Mb(texAll) + "; the biggest kinds (count, bytes):");
            foreach (var k in tex.OrderByDescending(x => x.Value[1]).Take(25)) Out("  " + k.Key + ": " + k.Value[0].ToString("N0") + ", " + Mb(k.Value[1]));
            // where the game objects are
            var roots = new Dictionary<string, long>();
            foreach (Transform x in Resources.FindObjectsOfTypeAll(typeof(Transform)))
            {
                if (x == null) continue;
                string key = System.Text.RegularExpressions.Regex.Replace(x.root.name, "[0-9]+", "#");
                long k; roots.TryGetValue(key, out k); roots[key] = k + 1;
            }
            Out("game objects by what they hang under:");
            foreach (var k in roots.OrderByDescending(x => x.Value).Take(15)) Out("  " + k.Key + ": " + k.Value.ToString("N0"));
            int ps = 0, most = 0, live = 0;
            foreach (ParticleSystem p in Resources.FindObjectsOfTypeAll(typeof(ParticleSystem))) { if (p == null) continue; ps++; most += p.main.maxParticles; live += p.particleCount; }
            Out("particle effects: " + ps.ToString("N0") + ", room for " + most.ToString("N0") + " particles, " + live.ToString("N0") + " now");
            // the hull's own meshes, by layer
            var hull = new Dictionary<string, long[]>();
            foreach (Ships.Visuals.ShipHullVisualChunk c in Object.FindObjectsByType<Ships.Visuals.ShipHullVisualChunk>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                foreach (MeshFilter f in c.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh m = f.sharedMesh; if (m == null) continue;
                    long b = 0; for (int s = 0; s < m.vertexBufferCount; s++) b += (long)m.vertexCount * m.GetVertexBufferStride(s);
                    for (int s = 0; s < m.subMeshCount; s++) b += (long)m.GetIndexCount(s) * (m.indexFormat == UnityEngine.Rendering.IndexFormat.UInt32 ? 4 : 2);
                    MeshKeyed(f.name + (m.isReadable ? "" : " (not readable)"), m, b, hull);
                }
            Out("ships' hull meshes (count, bytes, vertices):");
            foreach (var k in hull.OrderByDescending(x => x.Value[1])) Out("  " + k.Key + ": " + k.Value[0].ToString("N0") + ", " + Mb(k.Value[1]) + ", " + k.Value[2].ToString("N0"));
        }

        private static void MeshKey(Mesh m, long b, Dictionary<string, long[]> into) { MeshKeyed(m.name, m, b, into); }
        private static void MeshKeyed(string name, Mesh m, long b, Dictionary<string, long[]> into)
        {
            long[] k; if (!into.TryGetValue(name, out k)) into[name] = k = new long[3];
            k[0]++; k[1] += b; k[2] += m.vertexCount;
        }

        // ---- proof

        private static void Proof()
        {
            ShipsServerTracker server = null; ShipsClientTracker client = null;
            try { server = ServiceLocator.GetService<ShipsServerTracker>(); } catch { }
            try { client = ServiceLocator.GetService<ShipsClientTracker>(); } catch { }
            if (server != null) foreach (TrackedShipServer s in server.Ships.OrderBy(x => x.Id)) Proof("host", s);
            if (client != null) foreach (TrackedShipClient s in client.Ships.OrderBy(x => x.Id)) Proof("this game", s);
            Out("proof done");
        }

        private static readonly PropertyInfo _rooms = typeof(TrackedShip).GetProperty("Rooms", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static long Mix(long h, long v) { unchecked { return (h ^ v) * 1099511628211L; } }

        private static void Proof(string side, TrackedShip s)
        {
            ShipRooms r = (ShipRooms)_rooms.GetValue(s, null);
            // the rooms the save holds: where each starts, how big, how much air
            long hr = 17; double vol = 0, gas = 0; int rooms = 0;
            foreach (RoomGasState g in r.RoomGases.OrderBy(x => x.RoomScanSeedCoord.x).ThenBy(x => x.RoomScanSeedCoord.y).ThenBy(x => x.RoomScanSeedCoord.z))
            {
                rooms++; vol += g.RoomVolume; gas += (double)g.RoomVolume * g.GasState.GasDensity;
                hr = Mix(Mix(Mix(Mix(hr, g.RoomScanSeedCoord.x), g.RoomScanSeedCoord.y), g.RoomScanSeedCoord.z), BitConverter.ToInt32(BitConverter.GetBytes(g.RoomVolume), 0));
                hr = Mix(hr, (long)Math.Round(g.GasState.GasDensity * 10000.0));
            }
            // every cell: its room, its walls, its size, in order
            long hc = 17, hs = 17; int cells = 0, walls = 0;
            // (and once more with the rooms numbered as they come: which number a room gets depends on how many times the rooms were worked out, so server and player differ)
            var order = new Dictionary<ushort, int> { { 0, 0 } };
            foreach (var n in r.Tree.GetLeaves()) { cells++; if (n.WallCount > 0) walls++; hc = Mix(Mix(Mix(hc, n.RoomId), n.WallCount), n.Bounds); int no; if (!order.TryGetValue(n.RoomId, out no)) order[n.RoomId] = no = order.Count; hs = Mix(Mix(Mix(hs, no), n.WallCount), n.Bounds); }
            // every place of the hull map
            long hv = 17; int hull = 0;
            CoordBounds b = s.GetHullCoordBounds();
            for (int x = b.LowerCoord.x - 1; x <= b.UpperCoord.x + 1; x++)
                for (int y = b.LowerCoord.y - 1; y <= b.UpperCoord.y + 1; y++)
                    for (int z = b.LowerCoord.z - 1; z <= b.UpperCoord.z + 1; z++)
                    {
                        ShipVoxel v = s.GetVoxel(new Vector3Int(x, y, z));
                        if (v == null || !v.HasPart) continue;
                        hv = Part(Part(Part(Part(Mix(Mix(Mix(hv, x), y), z), v.Floor, ref hull), v.ForwardWall, ref hull), v.RightWall, ref hull), v.InteriorPart, ref hull);
                    }
            Out("ship #" + s.Id + " (" + side + "), " + s.PartCount + " parts: " + rooms + " rooms, volume " + vol.ToString("0.000", CultureInfo.InvariantCulture) + ", air " + gas.ToString("0.00", CultureInfo.InvariantCulture) + ", sign " + hr.ToString("X16")
                + " | " + cells + " cells, " + walls + " wall, sign " + hc.ToString("X16") + ", whatever the rooms' numbers " + hs.ToString("X16") + " | hull map " + b.LowerCoord + " to " + b.UpperCoord + ", " + hull + " parts, sign " + hv.ToString("X16")
                + " | mass " + s.HullAndPartsMass.ToString("R", CultureInfo.InvariantCulture));
        }

        private static long Part(long h, HullPart? p, ref int n)
        {
            if (!p.HasValue) return Mix(h, 1);
            n++;
            HullPart q = p.Value;
            return Mix(Mix(Mix(Mix(Mix(h, q.HullSettings.id), (int)q.ForwardOrientation), (int)q.UpOrientation), q.HullPlacement.Coord.x * 1000003L + q.HullPlacement.Coord.y * 1009L + q.HullPlacement.Coord.z), (long)(q.Color.Front.x | q.Color.Front.y << 8 | q.Color.Front.z << 16) << 24 | (long)(q.Color.Back.x | q.Color.Back.y << 8 | q.Color.Back.z << 16));
        }

        // ---- what the managed heap holds

        private sealed class ByRef : IEqualityComparer<object>
        {
            bool IEqualityComparer<object>.Equals(object a, object b) { return ReferenceEquals(a, b); }
            int IEqualityComparer<object>.GetHashCode(object o) { return RuntimeHelpers.GetHashCode(o); }
        }
        private sealed class Kind { public string Name; public long Count, Bytes; public string Way; public long Size; public FieldInfo[] Refs; public bool Array, RefArray, StructArray; public long Each; }
        private static Dictionary<Type, Kind> _kinds;
        private static Dictionary<Type, bool> _holds;

        private static readonly string[] _notRead = { "UnityEngine", "Unity.", "System", "mscorlib", "Mono", "netstandard", "MelonLoader", "0Harmony", "Tomlet", "AssetRipper", "WebSocket", "Semver", "bHaptics", "com.rlabrecque", "FMOD" };
        private static void Census()
        {
            _kinds = new Dictionary<Type, Kind>(); _holds = new Dictionary<Type, bool>();
            var seen = new HashSet<object>(new ByRef());
            int bad = 0;
            var todo = new Stack<KeyValuePair<object, string>>();
            Action<object, string> push = (o, way) => { try { if (o != null && !(o is Pointer) && o.GetType() != null && seen.Add(o)) todo.Push(new KeyValuePair<object, string>(o, way)); } catch (NullReferenceException) { bad++; } };
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                // (the game's, FishNet's, the json reader's and mods' only: reading a static starts its class, which Unity's and .NET's need not like)
                string name = a.GetName().Name;
                if (_notRead.Any(n => name.StartsWith(n, StringComparison.Ordinal))) continue;
                Type[] types; try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; } catch { continue; }
                foreach (Type t in types)
                {
                    if (t == null || t.ContainsGenericParameters || t.Namespace == "DecreasedRamUsage" && t.Name == "Report") continue;
                    FieldInfo[] fs; try { fs = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); } catch { continue; }
                    foreach (FieldInfo f in fs)
                    {
                        if (f.IsLiteral || !Holds(f.FieldType)) continue;
                        object v; try { v = f.GetValue(null); } catch { continue; }
                        if (v == null) continue;
                        string way = t.Name + "." + f.Name;
                        if (f.FieldType.IsValueType) Inside(v, v.GetType(), way, push); else push(v, way);
                    }
                }
            }
            foreach (Object o in Resources.FindObjectsOfTypeAll(typeof(MonoBehaviour))) push(o, "scene");
            foreach (Object o in Resources.FindObjectsOfTypeAll(typeof(ScriptableObject))) push(o, "asset");
            while (todo.Count > 0)
            {
                KeyValuePair<object, string> x = todo.Pop();
                Type t = x.Key.GetType();
                Kind k = KindOf(t);
                k.Count++;
                if (k.Way == null) k.Way = x.Value;
                if (x.Key is string) { k.Bytes += 22 + ((string)x.Key).Length * 2; continue; }
                if (k.Array)
                {
                    Array arr = (Array)x.Key;
                    k.Bytes += 32 + k.Each * arr.LongLength;
                    if (!k.RefArray && !k.StructArray) continue;
                    string way = Way(x.Value, "[]");
                    Type el = t.GetElementType();
                    foreach (object e in arr) { if (e == null) continue; if (k.RefArray) push(e, way); else Inside(e, el, way, push); }
                    continue;
                }
                k.Bytes += k.Size;
                foreach (FieldInfo f in k.Refs)
                {
                    object v; try { v = f.GetValue(x.Key); } catch { continue; }
                    if (v == null) continue;
                    string way = Way(x.Value, t.Name + "." + f.Name);
                    if (f.FieldType.IsValueType) Inside(v, v.GetType(), way, push); else push(v, way);
                }
            }
            Out("managed heap: " + seen.Count.ToString("N0") + " objects found in " + sw.ElapsedMilliseconds + " ms, about " + Mb(_kinds.Values.Sum(k => k.Bytes)) + "; by type (count, bytes, one way to it)" + (bad > 0 ? " - " + bad + " could not be looked at" : "") + ":");
            foreach (Kind k in _kinds.Values.OrderByDescending(k => k.Bytes).Take(45)) Out("  " + k.Name + ": " + k.Count.ToString("N0") + ", " + Mb(k.Bytes) + "  <- " + k.Way);
            _kinds = null; _holds = null;
        }

        private static string Way(string a, string b) { string s = a + " > " + b; return s.Length > 220 ? s.Substring(0, 70) + " ... " + s.Substring(s.Length - 140) : s; }

        private static void Inside(object boxed, Type t, string way, Action<object, string> push)
        {
            foreach (FieldInfo f in KindOf(t).Refs)
            {
                object v; try { v = f.GetValue(boxed); } catch { continue; }
                if (v == null) continue;
                if (f.FieldType.IsValueType) Inside(v, v.GetType(), way, push); else push(v, way);
            }
        }

        private static Kind KindOf(Type t)
        {
            Kind k;
            if (_kinds.TryGetValue(t, out k)) return k;
            k = new Kind { Name = NameOf(t) };
            _kinds[t] = k;
            if (t.IsArray)
            {
                Type e = t.GetElementType();
                k.Array = true; k.RefArray = !e.IsValueType && !e.IsPointer; k.StructArray = e.IsValueType && Holds(e);
                k.Each = e.IsValueType ? SizeOf(e) : 8; k.Refs = new FieldInfo[0];
                return k;
            }
            List<FieldInfo> refs = new List<FieldInfo>();
            long size = t.IsValueType ? 0 : 16;
            for (Type b = t; b != null && b != typeof(object) && b != typeof(ValueType); b = b.BaseType)
                foreach (FieldInfo f in b.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    long s = f.FieldType.IsValueType ? SizeOf(f.FieldType) : 8, al = Math.Min(8, Math.Max(1, s >= 8 ? 8 : s >= 4 ? 4 : s >= 2 ? 2 : 1));
                    size = (size + al - 1) / al * al + s;
                    if (Holds(f.FieldType)) refs.Add(f);
                }
            k.Size = (size + 15) / 16 * 16;
            k.Refs = refs.ToArray();
            return k;
        }

        private static string NameOf(Type t)
        {
            if (t.IsArray) return NameOf(t.GetElementType()) + "[]";
            if (!t.IsGenericType) return t.IsNested ? t.DeclaringType.Name + "." + t.Name : t.Name;
            return t.Name.Split('`')[0] + "<" + string.Join(",", t.GetGenericArguments().Select(NameOf).ToArray()) + ">";
        }

        private static bool Holds(Type t)
        {
            if (t.IsPointer || t.IsPrimitive || t.IsEnum || t.IsByRef) return false;
            if (!t.IsValueType) return true;
            if (t.IsExplicitLayout || t == typeof(TypedReference)) return false;       // (fields on top of each other: what looks like an object there may be a number)
            bool h;
            if (_holds.TryGetValue(t, out h)) return h;
            _holds[t] = false;
            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) if (Holds(f.FieldType)) { h = true; break; }
            _holds[t] = h;
            return h;
        }

        private static readonly Dictionary<Type, long> _sizes = new Dictionary<Type, long>();
        private static long SizeOf(Type t)
        {
            if (!t.IsValueType || t.IsPointer) return 8;
            if (t.IsEnum) t = Enum.GetUnderlyingType(t);
            if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(bool)) return 1;
            if (t == typeof(short) || t == typeof(ushort) || t == typeof(char)) return 2;
            if (t == typeof(int) || t == typeof(uint) || t == typeof(float)) return 4;
            if (t.IsPrimitive) return 8;
            long n;
            if (_sizes.TryGetValue(t, out n)) return n;
            long size = 0, most = 1;
            StructLayoutAttribute l = t.StructLayoutAttribute;
            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                long s = SizeOf(f.FieldType), al = s >= 8 ? 8 : s >= 4 ? 4 : s >= 2 ? 2 : 1;
                if (f.FieldType.IsValueType && !f.FieldType.IsPrimitive && !f.FieldType.IsEnum && !Holds(f.FieldType)) al = Math.Min(al, 4);
                most = Math.Max(most, al);
                size = (size + al - 1) / al * al + s;
            }
            size = Math.Max(1, (size + most - 1) / most * most);
            if (l != null && l.Value == LayoutKind.Explicit && l.Size > 0) size = l.Size;
            _sizes[t] = size;
            return size;
        }
    }
}
