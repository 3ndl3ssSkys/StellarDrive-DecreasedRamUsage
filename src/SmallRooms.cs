// The game's room classes on the small grid (RoomGrid).
//
// The game's objects stay: ShipRoomsVoxelsTree (its root node is a SmallTree, which holds the grid and keeps Coord and Bounds right, so the game's
// LowerBounds/UpperBounds still work), ShipRoomsVoxelUpdater with its steps and lists, ShipRoomsGases. Their work is done on the grid instead:
//
//   ShipRooms.Add/RemoveHullPart (and the ...Relative ones, for docked ships)   which 25 cm cells a part fills was written out cell by cell into two
//       hash sets and a list, ~75 cells a part, kept (empty, but at full size) for good: 378 MB for a 120,000 part ship. Here: one 20-byte note a part,
//       worked out when the rooms are.
//   ShipRoomsVoxelUpdater.ClearRoomsVoxels, CreateRooms, ShipRoomsVoxelsTree.AddWalls, RemoveWalls: on the grid. Same cells, same rooms in the same order
//       with the same numbers and the same seed cells (which are saved).
//   ShipRoomsVoxelsTree.GetLeaf, GetLeaves, SampleRoomAtPosition: answered from the grid.
//
// Other mods (MelonLoader's HarmonyX runs every prefix, also after one has said no): DedicatedServer's FastRooms replaces ClearRoomsVoxels and CreateRoomFromSeed
// on the game's own objects. Its clearing finds nothing to do here, and CreateRoomFromSeed is not called at all. What GameTweaks and DedicatedServer do after
// that one (the air of docked ships, air where a wall was) is called from here, with cells that add up to the same - those inside a docked ship exactly, the rest
// put together (List).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Core.Utils;
using HarmonyLib;
using Items.Model;
using Ships;
using Ships.Interface.Model;
using Ships.Interface.Model.Gases;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Placement;
using Ships.Interface.Model.State;
using Ships.Interface.Values;
using Ships.Rooms;
using Ships.Rooms.Model;
using UnityEngine;
using WorldProvision.Interface.Services;

namespace DecreasedRamUsage
{
    /// <summary>A ship's whole room grid, in the place of the game's root node.</summary>
    internal sealed class SmallTree : ShipRoomsVoxelsTreeNode
    {
        public readonly RoomGrid Grid = new RoomGrid();
        public SmallTree() : base(Vector3Int.zero, 1) { }

        /// <summary>A change to the hull waiting for the next room update.</summary>
        public struct Change { public int X, Y, Z; public ushort Shape, Turn; public bool Add; }
        public struct Turned { public Vector3 Offset; public Quaternion Rotation; }
        public sealed class GivenCells { public Vector3Int[] Walls, Scan; }
        public const ushort ByCell = ushort.MaxValue;       // (Shape: cells given one by one, in Given[X])

        public List<Change> Queue = new List<Change>();
        public List<Turned> Turns;                          // (a docked ship's place; Turn is one more than its number, 0: this ship's own)
        public List<GivenCells> Given;
        public bool Told;
    }

    internal static class SmallRooms
    {
        private static AccessTools.FieldRef<ShipRoomsVoxelsTree, ShipRoomsVoxelsTreeNode> _root;
        private static AccessTools.FieldRef<ShipRoomsVoxelsTreeNode, Vector3Int> _coord;
        private static AccessTools.FieldRef<ShipRoomsVoxelsTreeNode, int> _bounds;
        private static AccessTools.FieldRef<ShipRoomsVoxelsTreeNode, byte> _wallCount;
        private static AccessTools.FieldRef<ShipRooms, ShipRoomsVoxelUpdater> _updater;
        private static AccessTools.FieldRef<ShipRooms, ShipHullPartsVoxelsCache> _cache;
        private static AccessTools.FieldRef<ShipRooms, Dictionary<uint, ChildShipRoomListener>> _docked;
        private static AccessTools.FieldRef<ChildShipRoomListener, Vector3> _dockedOffset;
        private static AccessTools.FieldRef<ChildShipRoomListener, Quaternion> _dockedRotation;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, HashSet<Vector3Int>> _createScan;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, List<Vector3Int>> _removeWalls, _addWalls;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, List<ShipRoomsVoxelsTreeNode>> _seedVisited;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, HashSet<ushort>> _prevRooms;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, ShipRoomsVoxelsTree> _tree;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, ShipRoomsGases> _gases;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, IWorldEnvironmentProvider> _env;
        private static AccessTools.FieldRef<ShipRoomsVoxelUpdater, IShipStateRead> _ship;
        private static Func<TrackedShip, ShipRooms> _roomsOf;
        private static MethodInfo _fromSeed;

        public static void Init(HarmonyLib.Harmony h)
        {
            Type tree = typeof(ShipRoomsVoxelsTree), upd = typeof(ShipRoomsVoxelUpdater), rooms = typeof(ShipRooms);
            _root = AccessTools.FieldRefAccess<ShipRoomsVoxelsTree, ShipRoomsVoxelsTreeNode>("_root");
            _coord = AccessTools.FieldRefAccess<ShipRoomsVoxelsTreeNode, Vector3Int>("<Coord>k__BackingField");
            _bounds = AccessTools.FieldRefAccess<ShipRoomsVoxelsTreeNode, int>("<Bounds>k__BackingField");
            _wallCount = AccessTools.FieldRefAccess<ShipRoomsVoxelsTreeNode, byte>("<WallCount>k__BackingField");
            _updater = AccessTools.FieldRefAccess<ShipRooms, ShipRoomsVoxelUpdater>("_voxelUpdater");
            _cache = AccessTools.FieldRefAccess<ShipRooms, ShipHullPartsVoxelsCache>("_voxelCache");
            _docked = AccessTools.FieldRefAccess<ShipRooms, Dictionary<uint, ChildShipRoomListener>>("_connectedShipRooms");
            _dockedOffset = AccessTools.FieldRefAccess<ChildShipRoomListener, Vector3>("_offset");
            _dockedRotation = AccessTools.FieldRefAccess<ChildShipRoomListener, Quaternion>("_rotation");
            _createScan = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, HashSet<Vector3Int>>("_createRoomsVoxelsToScan");
            _removeWalls = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, List<Vector3Int>>("_removeWallsVoxels");
            _addWalls = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, List<Vector3Int>>("_addWallsVoxels");
            _seedVisited = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, List<ShipRoomsVoxelsTreeNode>>("_seedVisitedNodes");
            _prevRooms = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, HashSet<ushort>>("_previousRooms");
            _tree = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, ShipRoomsVoxelsTree>("_tree");
            _gases = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, ShipRoomsGases>("_gases");
            _env = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, IWorldEnvironmentProvider>("_envProvider");
            _ship = AccessTools.FieldRefAccess<ShipRoomsVoxelUpdater, IShipStateRead>("_ship");
            MethodInfo g = AccessTools.PropertyGetter(typeof(TrackedShip), "Rooms");
            if (g == null) throw new Exception("the game has no TrackedShip.Rooms any more");
            _roomsOf = (Func<TrackedShip, ShipRooms>)Delegate.CreateDelegate(typeof(Func<TrackedShip, ShipRooms>), g);
            _fromSeed = AccessTools.Method(upd, "CreateRoomFromSeed");
            ConstructorInfo made = AccessTools.Constructor(tree, new Type[0]);

            // everything is found first, then patched, and if one patch fails they all come off again: half of this would be a broken grid
            var what = new List<KeyValuePair<MethodBase, string>>();
            Action<Type, string, string> add = (type, method, mine) =>
            {
                MethodInfo m = AccessTools.Method(type, method);
                if (m == null) throw new Exception("the game has no " + type.Name + "." + method + " any more");
                what.Add(new KeyValuePair<MethodBase, string>(m, mine));
            };
            add(rooms, "AddHullPart", nameof(AddPart)); add(rooms, "RemoveHullPart", nameof(RemovePart));
            add(rooms, "AddRelativeHullPart", nameof(AddTurnedPart)); add(rooms, "RemoveRelativeHullPart", nameof(RemoveTurnedPart));
            add(upd, "AddHullVoxel", nameof(AddCells)); add(upd, "RemoveHullVoxel", nameof(RemoveCells));
            add(upd, "ClearRoomsVoxels", nameof(Clear)); add(tree, "RemoveWalls", nameof(WallsOut)); add(tree, "AddWalls", nameof(WallsIn)); add(upd, "CreateRooms", nameof(MakeRooms));
            add(tree, "GetLeaf", nameof(GetLeaf)); add(tree, "GetLeaves", nameof(GetLeaves)); add(tree, "SampleRoomAtPosition", nameof(Sample));
            MethodInfo cleanup = AccessTools.Method(upd, "Cleanup");
            if (made == null || cleanup == null || _fromSeed == null) throw new Exception("the game's room classes are not what they were");
            try
            {
                // (last of all prefixes: DedicatedServer's timing of slow room updates starts its clock in one, and this work belongs inside it)
                foreach (var w in what) h.Patch(w.Key, prefix: new HarmonyMethod(typeof(SmallRooms), w.Value) { priority = Priority.Last });
                h.Patch(cleanup, postfix: new HarmonyMethod(typeof(SmallRooms), nameof(CleanedUp)));
                h.Patch(made, postfix: new HarmonyMethod(typeof(SmallRooms), nameof(TreeMade)));       // (last: from here on new ships have small grids)
            }
            catch
            {
                foreach (var w in what) try { h.Unpatch(w.Key, AccessTools.Method(typeof(SmallRooms), w.Value)); } catch { }
                try { h.Unpatch(cleanup, AccessTools.Method(typeof(SmallRooms), nameof(CleanedUp))); } catch { }
                throw;
            }
        }

        private static void TreeMade(ShipRoomsVoxelsTree __instance) { _root(__instance) = new SmallTree(); }
        private static SmallTree Of(ShipRoomsVoxelsTree t) { return t == null ? null : _root(t) as SmallTree; }

        // ---- the hull changes

        private sealed class Shape { public Vector3Int[] Walls, Scan; }
        private static readonly List<Shape> _shapes = new List<Shape>();
        private static readonly Dictionary<int, ushort> _shapeNo = new Dictionary<int, ushort>();

        /// <summary>The cells a kind of part turned some way fills and touches, worked out once by the game's own code.</summary>
        private static ushort ShapeOf(ShipRooms rooms, HullPart part)
        {
            HullPartPlacement p = part.HullPlacement;
            int key = (int)part.SegmentType | (int)p.Position.Type << 4 | (int)p.ForwardOrientation << 8 | (int)p.UpOrientation << 16;
            ushort no;
            if (_shapeNo.TryGetValue(key, out no)) return no;
            ShipHullPartsVoxelsCache c = _cache(rooms);
            Shape s = new Shape
            {
                Walls = c.GetBlockedOutVoxels(part.SegmentType, Vector3.zero, p),
                Scan = c.GetBlockedOutVoxels(part.SegmentType, Vector3.forward, p).Concat(c.GetBlockedOutVoxels(part.SegmentType, Vector3.back, p)).ToArray()
            };
            no = (ushort)_shapes.Count;
            _shapes.Add(s);
            _shapeNo[key] = no;
            return no;
        }

        private static bool Note(ShipRooms rooms, HullPart part, bool add, bool turned, Vector3 offset, Quaternion rotation)
        {
            SmallTree t = Of(rooms.Tree);
            if (t == null) return true;
            SmallTree.Change c = new SmallTree.Change { Add = add, Shape = ShapeOf(rooms, part) };
            if (turned)
            {
                if (t.Turns == null) t.Turns = new List<SmallTree.Turned>();
                int n = t.Turns.Count;
                if (n == 0 || !Same(t.Turns[n - 1], offset, rotation)) { t.Turns.Add(new SmallTree.Turned { Offset = offset, Rotation = rotation }); n++; }
                c.Turn = (ushort)n;
            }
            Begin(_updater(rooms), t);
            if (Vector3Int.RoundToInt(part.HullSettings.size - Vector3.one) == Vector3Int.zero) Put(t, c, part.HullPlacement.Coord);
            else foreach (Vector3Int at in part.GetLargePartCoords()) Put(t, c, at);
            return false;
        }

        // (exactly the same, not Unity's "about the same")
        private static bool Same(SmallTree.Turned t, Vector3 o, Quaternion r)
        {
            return t.Offset.x == o.x && t.Offset.y == o.y && t.Offset.z == o.z && t.Rotation.x == r.x && t.Rotation.y == r.y && t.Rotation.z == r.z && t.Rotation.w == r.w;
        }

        private static void Put(SmallTree t, SmallTree.Change c, Vector3Int at) { c.X = at.x; c.Y = at.y; c.Z = at.z; t.Queue.Add(c); }

        /// <summary>The game updates rooms when one of its own lists has something in it.</summary>
        private static void Begin(ShipRoomsVoxelUpdater u, SmallTree t) { if (t.Queue.Count == 0) _createScan(u).Add(Vector3Int.zero); }

        private static bool AddPart(ShipRooms __instance, HullPart part) { return Note(__instance, part, true, false, Vector3.zero, Quaternion.identity); }
        private static bool RemovePart(ShipRooms __instance, HullPart part) { return Note(__instance, part, false, false, Vector3.zero, Quaternion.identity); }
        private static bool AddTurnedPart(ShipRooms __instance, HullPart part, Vector3 offset, Quaternion rotation) { return Note(__instance, part, true, true, offset, rotation); }
        private static bool RemoveTurnedPart(ShipRooms __instance, HullPart part, Vector3 offset, Quaternion rotation) { return Note(__instance, part, false, true, offset, rotation); }

        // Cells given one by one: GameTweaks' walls around docked doors. It takes walls that were not worked in yet back out of the game's own list, so they go there.
        private static bool AddCells(ShipRoomsVoxelUpdater __instance, Vector3Int[] hullVoxels, Vector3Int[] scanVoxels) { return Give(__instance, hullVoxels, scanVoxels, true); }
        private static bool RemoveCells(ShipRoomsVoxelUpdater __instance, Vector3Int[] hullVoxels, Vector3Int[] scanVoxels) { return Give(__instance, hullVoxels, scanVoxels, false); }
        private static bool Give(ShipRoomsVoxelUpdater u, Vector3Int[] walls, Vector3Int[] scan, bool add)
        {
            SmallTree t = Of(_tree(u));
            if (t == null) return true;
            Begin(u, t);
            if (t.Given == null) t.Given = new List<SmallTree.GivenCells>();
            t.Given.Add(new SmallTree.GivenCells { Walls = walls, Scan = scan });
            t.Queue.Add(new SmallTree.Change { Add = add, Shape = SmallTree.ByCell, X = t.Given.Count - 1 });
            (add ? _addWalls(u) : _removeWalls(u)).AddRange(walls);
            return false;
        }

        private static Vector3Int[] _cells = new Vector3Int[256];

        /// <summary>The cells of one change (its walls, or the cells on both sides of them), in the game's order. Good until the next call.</summary>
        private static Vector3Int[] CellsOf(SmallTree t, SmallTree.Change c, bool scan, out int count)
        {
            if (c.Shape == SmallTree.ByCell)
            {
                Vector3Int[] g = scan ? t.Given[c.X].Scan : t.Given[c.X].Walls;
                count = g.Length;
                return g;
            }
            Vector3Int[] s = scan ? _shapes[c.Shape].Scan : _shapes[c.Shape].Walls;
            count = s.Length;
            if (_cells.Length < count) _cells = new Vector3Int[count];
            int res = ShipRoomsConstants.RoomVoxelResolution;
            Vector3Int at = new Vector3Int(c.X * res, c.Y * res, c.Z * res);
            for (int i = 0; i < count; i++) _cells[i] = s[i] + at;
            if (c.Turn > 0)
            {
                // (ShipRooms.ConvertRelativeVoxel)
                SmallTree.Turned turn = t.Turns[c.Turn - 1];
                Vector3 half = Vector3.one * res / 2f;
                for (int i = 0; i < count; i++)
                {
                    Vector3 v = _cells[i] - half;
                    _cells[i] = VectorUtils.Vector3RoundToInt(turn.Rotation * v + turn.Offset + half);
                }
            }
            return _cells;
        }

        // ---- the steps of an update (ShipRoomsVoxelUpdater.UpdateRooms: ClearRoomsVoxels, RemoveWalls, AddWalls, CreateRooms, Cleanup)

        /// <summary>Room updates that had something to do, since the start.</summary>
        public static long Updates, Changes, UpdatesWithSeams; public static double UpdateMs, WorstMs;
        private static readonly System.Diagnostics.Stopwatch _sw = new System.Diagnostics.Stopwatch();

        private static bool Clear(ShipRoomsVoxelUpdater __instance)
        {
            SmallTree t = Of(_tree(__instance));
            if (t == null) return true;
            _sw.Reset(); _sw.Start();
            RoomGrid g = t.Grid;
            g.OutsideAir = _env(__instance).GetAtmosphereDensityAtPosition(_ship(__instance).RelativeSpaceId, Vector3.zero);
            bool empty = g.Pristine;
            HashSet<ushort> prev = _prevRooms(__instance);
            ShipRoomsGases gases = _gases(__instance);
            RoomGrid.RoomAir air = (ushort room, out float density, out bool oxygen) =>
            {
                GasState s;
                if (room == ShipRoomsConstants.NoRoomId) { density = g.OutsideAir; oxygen = true; }
                else if (gases.TryGetRoomGasContent(room, out s)) { density = s.GasDensity; oxygen = s.GasItemId != 0u; }
                else { density = 0f; oxygen = false; }
            };
            if (Doors && IsSmall(__instance, t)) { foreach (ushort r in _touched) prev.Add(r); g.SmallStart(_touched, air); return false; }
            g.ClearStart();
            for (int i = 0; i < t.Queue.Count; i++)
            {
                int n;
                Vector3Int[] c = CellsOf(t, t.Queue[i], !t.Queue[i].Add, out n);       // (a wall coming: where it goes; a wall going: both its sides)
                for (int k = 0; k < n; k++) g.ClearFrom(c[k].x, c[k].y, c[k].z, prev, air);
                if (empty && n > 0) break;                                              // (an empty grid is one cell)
            }
            g.ClearEnd(prev);
            return false;
        }

        // ---- a door, a plate (RoomDoors.cs)

        public static bool Doors = true; private const int MostSmall = 64;
        private static readonly HashSet<ushort> _touched = new HashSet<ushort>(); private static readonly List<long> _places = new List<long>();

        /// <summary>Only a few parts, and only between real rooms?</summary>
        private static bool IsSmall(ShipRoomsVoxelUpdater u, SmallTree t)
        {
            RoomGrid g = t.Grid; if (t.Queue.Count > MostSmall || g.Pristine || g.Seams > 0) return false;
            _touched.Clear(); FindAfterRoom();
            if (_after.Count > 0 && DockedRooms(u)) return false;        // (other mods want to see each cell in docked ships' rooms)
            for (int i = 0; i < t.Queue.Count; i++)
                for (int scan = 0; scan < 2; scan++)
                {
                    int n; bool clears = (scan == 1) != t.Queue[i].Add; Vector3Int[] c = CellsOf(t, t.Queue[i], scan == 1, out n);
                    for (int k = 0; k < n; k++) if ((clears || scan == 1) && !g.Fits(c[k].x, c[k].y, c[k].z, clears ? _touched : null)) return false;
                }
            if (_touched.Count > 60) return false;
            for (int i = 0; i < t.Queue.Count; i++)
            {
                if (t.Queue[i].Add) continue;
                int n; Vector3Int[] c = CellsOf(t, t.Queue[i], false, out n);
                for (int k = 0; k < n; k++) if (!g.FitsOut(c[k].x, c[k].y, c[k].z, _touched)) return false;
            }
            foreach (ushort r in _touched) if (!g.KnowsRoom(r)) return false;
            return true;
        }

        private static bool DockedRooms(ShipRoomsVoxelUpdater u)
        {
            TrackedShip ship = _ship(u) as TrackedShip; ShipRooms rooms = ship != null ? _roomsOf(ship) : null; Dictionary<uint, ChildShipRoomListener> docked = rooms != null ? _docked(rooms) : null;
            if (docked != null) foreach (ChildShipRoomListener d in docked.Values) { ShipRooms r = d.Ship != null ? _roomsOf(d.Ship) : null; if (r != null && r.RoomGases.Count > 0) return true; }
            return false;
        }

        private struct Made { public ushort Room; public Vector3Int Seed; public long V, FreshV; public double Gas, FreshGas; }
        private static readonly List<Made> _made = new List<Made>();

        private static void MakeSmall(ShipRoomsVoxelUpdater u, SmallTree t, ShipRoomsVoxelsTree tree, ShipRoomsGases gases)
        {
            RoomGrid g = t.Grid; _places.Clear(); _made.Clear();
            for (int i = 0; i < t.Queue.Count; i++) { int n; Vector3Int[] c = CellsOf(t, t.Queue[i], true, out n); for (int k = 0; k < n; k++) _places.Add(RoomGrid.Pack(c[k].x, c[k].y, c[k].z)); }
            g.SmallSides(_places);
            for (int i = 0; i < t.Queue.Count; i++)
            {
                int n; Vector3Int[] c = CellsOf(t, t.Queue[i], true, out n);
                for (int k = 0; k < n; k++)
                {
                    int side = g.SideAt(c[k].x, c[k].y, c[k].z); if (side < 0) continue;
                    Made m = new Made { Seed = c[k] }; g.SideSum(side, out m.V, out m.Gas, out m.FreshV, out m.FreshGas);
                    m.Room = tree.RegisterNewRoomId(); g.SideRoom(side, m.Room);
                    gases.SetRoomGasContent(m.Room, new RoomGasState
                    {
                        RoomVolume = (float)m.V * ShipRoomsConstants.GasVolumeCapacityPerVoxel, RoomScanSeedCoord = m.Seed,
                        GasState = new GasState { GasItemId = ItemsConstants.OxygenItemId, GasDensity = (float)(m.Gas / m.V) }
                    });
                    _made.Add(m);
                }
            }
            g.SmallEnd();
            if (_after.Count == 0) return;
            RoomGrid.ForgetDone();
            for (int i = 0; i < _made.Count; i++) { Made m = _made[i]; List(u, t, m.Room, m.V, m.Gas, m.FreshV, m.FreshGas); RunAfterRoom(u, m.Seed); _seedVisited(u).Clear(); }
        }

        private static bool WallsOut(ShipRoomsVoxelsTree __instance, IEnumerable<Vector3Int> wallCoords)
        {
            SmallTree t = Of(__instance);
            if (t == null) return true;
            if (__instance.OnUpdate != null) __instance.OnUpdate();
            for (int i = 0; i < t.Queue.Count; i++)
            {
                if (t.Queue[i].Add || t.Queue[i].Shape == SmallTree.ByCell) continue;
                int n;
                Vector3Int[] c = CellsOf(t, t.Queue[i], false, out n);
                for (int k = 0; k < n; k++) WallOut(t, c[k]);
            }
            foreach (Vector3Int w in wallCoords) WallOut(t, w);
            return false;
        }

        private static void WallOut(SmallTree t, Vector3Int w)
        {
            if (Near(w) && !t.Grid.RemoveWall(w.x, w.y, w.z)) Debug.LogWarning("We have reached wrong leaf somehow");
        }

        private static bool WallsIn(ShipRoomsVoxelsTree __instance, IEnumerable<Vector3Int> voxelCoords)
        {
            SmallTree t = Of(__instance);
            if (t == null) return true;
            if (t.Grid.Small) t.Grid.SmallBetween();
            for (int i = 0; i < t.Queue.Count; i++)
            {
                if (!t.Queue[i].Add || t.Queue[i].Shape == SmallTree.ByCell) continue;
                int n;
                Vector3Int[] c = CellsOf(t, t.Queue[i], false, out n);
                for (int k = 0; k < n; k++) if (Near(c[k])) t.Grid.AddWall(c[k].x, c[k].y, c[k].z);
            }
            foreach (Vector3Int w in voxelCoords) if (Near(w)) t.Grid.AddWall(w.x, w.y, w.z);
            _coord(t) = new Vector3Int(t.Grid.X, t.Grid.Y, t.Grid.Z);
            _bounds(t) = t.Grid.Size;
            if (__instance.OnUpdate != null) __instance.OnUpdate();
            return false;
        }

        // (a part at a NaN place makes cells 2 billion away, and the game's grid then doubles until the memory is gone; NecessaryFixes and DedicatedServer have
        // this same limit, 262 km, on the game's own AddWall)
        private const int Far = 1 << 20;
        private static bool Near(Vector3Int c)
        {
            if (c.x > -Far && c.x < Far && c.y > -Far && c.y < Far && c.z > -Far && c.z < Far) return true;
            Log.Once("far", "a ship part is somewhere impossible (" + c + "): its walls are left out of the ship's rooms");
            return false;
        }

        private static bool MakeRooms(ShipRoomsVoxelUpdater __instance)
        {
            ShipRoomsVoxelsTree tree = _tree(__instance);
            SmallTree t = Of(tree);
            if (t == null) return true;
            RoomGrid g = t.Grid;
            ShipRoomsGases gases = _gases(__instance);
            FindAfterRoom();
            if (g.Small) { MakeSmall(__instance, t, tree, gases); return false; }
            for (int i = 0; i < t.Queue.Count; i++)
            {
                int n;
                Vector3Int[] c = CellsOf(t, t.Queue[i], true, out n);
                for (int k = 0; k < n; k++)
                {
                    Vector3Int seed = c[k];
                    int leaf = g.Leaf(seed.x, seed.y, seed.z);
                    if (!g.WouldStart(leaf)) continue;
                    long volume, freshVolume; double gas, freshGas;
                    if (!g.Explore(leaf, out volume, out gas, out freshVolume, out freshGas)) continue;        // (open to the outside: no room)
                    ushort room = tree.RegisterNewRoomId();
                    gases.SetRoomGasContent(room, new RoomGasState
                    {
                        RoomVolume = (float)volume * ShipRoomsConstants.GasVolumeCapacityPerVoxel,
                        RoomScanSeedCoord = seed,
                        GasState = new GasState { GasItemId = ItemsConstants.OxygenItemId, GasDensity = (float)(gas / volume) }
                    });
                    if (_after.Count > 0) List(__instance, t, room, volume, gas, freshVolume, freshGas);
                    g.GiveRoom(room);
                    if (_after.Count > 0) { RunAfterRoom(__instance, seed); _seedVisited(__instance).Clear(); }
                }
            }
            return false;
        }

        private static void CleanedUp(ShipRoomsVoxelUpdater __instance)
        {
            SmallTree t = Of(_tree(__instance));
            if (t == null) return;
            RoomGrid g = t.Grid;
            g.UpdateEnd();
            int changes = t.Queue.Count;
            t.Queue.Clear(); t.Given = null; t.Turns = null;
            if (t.Queue.Capacity > 1024) t.Queue = new List<SmallTree.Change>();
            if (changes > 1000) RoomGrid.Trim();
            if (_pool.Count > 4096) { _pool.RemoveRange(4096, _pool.Count - 4096); _pool.TrimExcess(); _seedVisited(__instance).Clear(); _seedVisited(__instance).TrimExcess(); }
            _sw.Stop();
            Updates++; Changes += changes; UpdateMs += _sw.Elapsed.TotalMilliseconds; WorstMs = Math.Max(WorstMs, _sw.Elapsed.TotalMilliseconds);
            if (g.Seams > 0) UpdatesWithSeams++;
            if (t.Told || g.Cells < 100000) return;
            t.Told = true;
            IShipStateRead s = _ship(__instance);
            // (the game's own: 790 bytes a cell, and 98 more for its working lists, which stay at the size of the biggest update; measured with the game's classes)
            Log.Msg("ship #" + (s != null ? s.Id.ToString() : "?") + (s is TrackedShipClient ? " (this game's copy)" : " (the host's)") + ": its rooms take " + Mb(g.Bytes) + " instead of about " + Mb(g.Cells * 888L)
                + " (" + g.Cells.ToString("N0") + " cells, worked out in " + _sw.ElapsedMilliseconds + " ms)");
        }

        public static string Mb(long b) { return (b / 1048576.0).ToString(b < 10485760 ? "0.0" : "N0", System.Globalization.CultureInfo.InvariantCulture) + " MB"; }

        // ---- what other mods do after each new room (postfixes on CreateRoomFromSeed)

        private static readonly List<MethodInfo> _after = new List<MethodInfo>();
        private static int _afterCount = -1;

        private static void FindAfterRoom()
        {
            Patches p = HarmonyLib.Harmony.GetPatchInfo(_fromSeed);
            int n = p == null ? 0 : p.Postfixes.Count;
            if (n == _afterCount) return;
            _afterCount = n;
            _after.Clear();
            if (p == null) return;
            foreach (Patch x in p.Postfixes.OrderByDescending(q => q.priority).ThenBy(q => q.index))
            {
                if (x.PatchMethod.IsStatic && x.PatchMethod.GetParameters().All(a => a.Name == "__instance" || a.Name == "seed")) _after.Add(x.PatchMethod);
                else Log.Once("after-" + x.owner, "the mod " + x.owner + " wants something from new rooms that this mod can't give it (" + x.PatchMethod.Name + "): it is left out");
            }
        }

        private static void RunAfterRoom(ShipRoomsVoxelUpdater u, Vector3Int seed)
        {
            foreach (MethodInfo m in _after)
                try { m.Invoke(null, m.GetParameters().Select(a => a.Name == "seed" ? (object)seed : u).ToArray()); }
                catch (Exception e) { Log.Once("after-" + m.Name, m.DeclaringType + "." + m.Name + " after a new room: " + (e.InnerException ?? e).Message); }
        }

        private struct Docked { public ShipRooms Rooms; public Bounds Box; public Vector3 Off; public Quaternion Back; }

        /// <summary>The new room's cells for those mods (the game's _seedVisitedNodes): cells inside a docked ship's own room as they are (that is what
        /// DedicatedServer looks for), all others put together into as few as add up to the same volume and air, at a place that is in no ship. Space with no known
        /// air (where a wall was) stays apart. (Every cell of a docked ship's box, as it first was, came to 350 MB on the Death Star with 19 docked ships - none of
        /// which has a room.)</summary>
        private static void List(ShipRoomsVoxelUpdater u, SmallTree t, ushort room, long volume, double gas, long freshVolume, double freshGas)
        {
            List<ShipRoomsVoxelsTreeNode> list = _seedVisited(u);
            list.Clear();
            _lent = 0;
            TrackedShip ship = _ship(u) as TrackedShip;
            ShipRooms rooms = ship != null ? _roomsOf(ship) : null;
            Dictionary<uint, ChildShipRoomListener> docked = rooms != null ? _docked(rooms) : null;
            if (docked != null && docked.Count > 0)
            {
                List<Docked> boxes = new List<Docked>();
                float res = ShipRoomsConstants.RoomVoxelResolution;
                foreach (ChildShipRoomListener d in docked.Values)
                {
                    ShipRooms r = d.Ship != null ? _roomsOf(d.Ship) : null;
                    if (r == null || r.RoomGases.Count == 0) continue;
                    Vector3 lo = (Vector3)r.Tree.LowerBounds / res - Vector3.one * 0.5f, hi = (Vector3)(r.Tree.UpperBounds + Vector3Int.one) / res - Vector3.one * 0.5f, off = _dockedOffset(d) / res;
                    Bounds b = new Bounds(_dockedRotation(d) * lo + off, Vector3.zero);
                    for (int i = 1; i < 8; i++) b.Encapsulate(_dockedRotation(d) * new Vector3((i & 1) == 0 ? lo.x : hi.x, (i & 2) == 0 ? lo.y : hi.y, (i & 4) == 0 ? lo.z : hi.z) + off);
                    b.Expand(1.5f);
                    boxes.Add(new Docked { Rooms = r, Box = b, Off = off, Back = Inverse(_dockedRotation(d)) });
                }
                for (int k = 0; boxes.Count > 0 && k < RoomGrid.DoneCount; k++)
                {
                    int n = RoomGrid.DoneAt(k), x, y, z, size;
                    t.Grid.Place(n, out x, out y, out z, out size);
                    Vector3 p = (new Vector3(x, y, z) + Vector3.one * (size * 0.5f - 0.5f)) / res - Vector3.one * 0.5f;
                    bool inside = false;
                    for (int i = 0; i < boxes.Count && !inside; i++) inside = boxes[i].Box.Contains(p) && boxes[i].Rooms.SampleRoomAtPosition(boxes[i].Back * (p - boxes[i].Off)).IsRoom;
                    if (!inside) continue;
                    float density; bool oxygen;
                    t.Grid.AirOf(n, out density, out oxygen);
                    long v = (long)size * size * size;
                    volume -= v; gas -= (double)density * v;
                    if (!oxygen) { freshVolume -= v; freshGas -= (double)density * v; }
                    list.Add(Lend(new Vector3Int(x, y, z), size, room, density, oxygen));
                }
            }
            Sum(list, room, volume - freshVolume, gas - freshGas, true);
            Sum(list, room, freshVolume, freshGas, false);
            if (list.Count == 0) list.Add(Lend(Nowhere, 1, room, 0f, true));
        }

        // (a step of its own: Unity's own code, which the tests outside the game don't have)
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static Quaternion Inverse(Quaternion q) { return Quaternion.Inverse(q); }

        private static readonly Vector3Int Nowhere = Vector3Int.one * (1 << 26);
        private static void Sum(List<ShipRoomsVoxelsTreeNode> list, ushort room, long volume, double gas, bool oxygen)
        {
            if (volume <= 0) return;
            float density = (float)Math.Max(0.0, gas / volume);
            for (int size = 1024; size > 0; size /= 2)
                for (long v = (long)size * size * size; volume >= v; volume -= v) list.Add(Lend(Nowhere, size, room, density, oxygen));
        }

        // The cells shown to those mods are looked at once, right after the room is made, so the same objects are used again for the next room. (Made new each time,
        // the rooms of a ship with others docked in it were hundreds of MB of garbage: a cell of the game's has six lists of its own.)
        private static readonly List<ShipRoomsVoxelsTreeNode> _pool = new List<ShipRoomsVoxelsTreeNode>();
        private static int _lent;
        private static ShipRoomsVoxelsTreeNode Lend(Vector3Int at, int size, ushort room, float density, bool oxygen)
        {
            if (_lent == _pool.Count) _pool.Add(new ShipRoomsVoxelsTreeNode(at, size));
            ShipRoomsVoxelsTreeNode n = _pool[_lent++];
            _coord(n) = at; _bounds(n) = size; _wallCount(n) = 0;
            n.RoomId = room; n.Visited = false;
            n.TmpGasContent = new GasState { GasItemId = oxygen ? ItemsConstants.OxygenItemId : 0u, GasDensity = density };
            return n;
        }

        private static ShipRoomsVoxelsTreeNode Cell(Vector3Int at, int size, ushort room, byte walls, float density, bool oxygen)
        {
            ShipRoomsVoxelsTreeNode n = new ShipRoomsVoxelsTreeNode(at, size) { RoomId = room, TmpGasContent = new GasState { GasItemId = oxygen ? ItemsConstants.OxygenItemId : 0u, GasDensity = density } };
            _wallCount(n) = walls;
            return n;
        }

        // ---- questions

        private static bool Sample(ShipRoomsVoxelsTree __instance, Vector3 position, ref RoomSampleResult __result)
        {
            SmallTree t = _root(__instance) as SmallTree;
            if (t == null) return true;
            Vector3Int c = Vector3Int.RoundToInt((position + Vector3.one * 0.5f) * ShipRoomsConstants.RoomVoxelResolution);
            RoomGrid.Node n = t.Grid.At(t.Grid.Leaf(c.x, c.y, c.z));
            __result = new RoomSampleResult { IsWall = n.Walls > 0, RoomId = n.Room };
            return false;
        }

        private static bool GetLeaf(ShipRoomsVoxelsTree __instance, Vector3Int coord, ref ShipRoomsVoxelsTreeNode __result)
        {
            SmallTree t = Of(__instance);
            if (t == null) return true;
            int l = t.Grid.Leaf(coord.x, coord.y, coord.z), x, y, z, size;
            t.Grid.Place(l, out x, out y, out z, out size);
            RoomGrid.Node n = t.Grid.At(l);
            __result = Cell(new Vector3Int(x, y, z), size, n.Room, n.Walls, n.Gas, (n.Flags & RoomGrid.Oxygen) != 0);
            return false;
        }

        /// <summary>Every cell as an object, as the game gives them. (Nothing in the game asks; ShipSecurity does, for one room's cells.) On a very big ship that would
        /// be gigabytes for a moment, so there the cells of no room - walls and outside - are told apart only by size and wall count, not by place.</summary>
        private static bool GetLeaves(ShipRoomsVoxelsTree __instance, ref ShipRoomsVoxelsTreeNode[] __result)
        {
            SmallTree t = Of(__instance);
            if (t == null) return true;
            bool exact = t.Grid.Cells < 200000;
            ShipRoomsVoxelsTreeNode[] list = new ShipRoomsVoxelsTreeNode[t.Grid.Cells - t.Grid.Cells / 8];       // (of g groups of 8 and the root, g have children)
            Dictionary<long, ShipRoomsVoxelsTreeNode> shared = new Dictionary<long, ShipRoomsVoxelsTreeNode>();
            int at = 0;
            t.Grid.Leaves((x, y, z, size, n) =>
            {
                ShipRoomsVoxelsTreeNode c;
                if (exact || n.Room > 0) c = Cell(new Vector3Int(x, y, z), size, n.Room, n.Walls, n.Gas, (n.Flags & RoomGrid.Oxygen) != 0);
                else
                {
                    long key = (long)size << 8 | n.Walls;
                    if (!shared.TryGetValue(key, out c)) shared[key] = c = Cell(Nowhere, size, 0, n.Walls, 0f, false);
                }
                list[at++] = c;
            });
            __result = list;
            return false;
        }
    }
}
