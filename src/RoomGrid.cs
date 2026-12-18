// A ship's room grid, small.
//
// Base game: a ship's rooms are kept in an octree of 25 cm cells (ShipRoomsVoxelsTree). Every cell is an object of its own with 8 child
// links, 6 List objects for its neighbours and an array in each list: about 800 bytes a cell, and 4 million cells for a 100 m ship.
// Every ship has one on the server and a second one on the client.
//
// This is the same octree - the same cells, split, merged and grown at the same moments - in plain arrays: 8 bytes a cell. Neighbours are
// not stored but found through the tree when they are needed. No Unity or Harmony code in here (the offline test uses this very file).
//
//   A cell ("node") is a number. Cells come in groups of 8 siblings; a cell's place in its group is x*4 + y*2 + z, the game's order
//   (LeftBottomBack, LeftBottomForward, LeftTopBack, ... RightTopForward). Cell 0 is the root.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DecreasedRamUsage
{
    public sealed partial class RoomGrid
    {
        [StructLayout(LayoutKind.Explicit, Size = 8)]
        public struct Node
        {
            [FieldOffset(0)] public int Child;      // first of its 8 children (only when it has any)
            [FieldOffset(0)] public float Gas;      // air density (cells without children), as the game's TmpGasContent
            [FieldOffset(4)] public ushort Room;
            [FieldOffset(6)] public byte Walls;
            [FieldOffset(7)] public byte Flags;
        }

        // Known: its air was set in this update (Gas, Oxygen). An open cell without a room that is not Known is outside: it holds the air out there.
        public const byte Split = 1, Seen = 2, Open = 4, Oxygen = 8, Known = 16;

        /// <summary>The air outside the ship, for this update.</summary>
        public float OutsideAir;

        private const int PageBits = 12, PageSize = 1 << PageBits, PageMask = PageSize - 1;
        private Node[][] _pages = new Node[1][];
        private int[][] _parents = new int[1][];        // a group's parent cell, by group (cell / 8)
        private int _groups = 1;                        // groups handed out (group 0 holds only the root)
        private int _free;                              // first free group's first cell (chained through Child), 0: none
        private int _freeLater;                         // the same, for groups given up in this update: not used again before it is over
        private int _used;                              // cells in use

        // the root's place and size, as the game's root cell
        public int X, Y, Z, Size = 1;

        public RoomGrid() { _pages[0] = new Node[8]; _parents[0] = new int[1]; _used = 1; }

        public int Cells { get { return _used; } }
        public bool Pristine { get { return (_pages[0][0].Flags & Split) == 0 && _pages[0][0].Walls == 0; } }

        /// <summary>Bytes this grid's arrays take.</summary>
        public long Bytes
        {
            get
            {
                long b = 0;
                for (int i = 0; i < _pages.Length; i++) { if (_pages[i] != null) b += _pages[i].Length * 8L + 32; if (_parents[i] != null) b += _parents[i].Length * 4L + 32; }
                return b + _pages.Length * 16L;
            }
        }

        // ---- groups

        private int NewGroup(int parent)
        {
            int first;
            if (_free != 0)
            {
                first = _free;
                _free = _pages[first >> PageBits][first & PageMask].Child;
            }
            else
            {
                first = _groups * 8;
                _groups++;
                int page = first >> PageBits, need = (first & PageMask) + 8;
                if (page >= _pages.Length)
                {
                    int n = _pages.Length < 4 ? 4 : _pages.Length * 3 / 2;
                    Array.Resize(ref _pages, n);
                    Array.Resize(ref _parents, n);
                }
                // (the first page grows with the ship, so a small ship's grid stays small; the others are made whole)
                int have = _pages[page] == null ? 0 : _pages[page].Length;
                if (have < need)
                {
                    int size = page > 0 ? PageSize : Math.Max(need, Math.Min(PageSize, Math.Max(64, have * 2)));
                    Array.Resize(ref _pages[page], size);
                    Array.Resize(ref _parents[page], size / 8);
                }
            }
            Node[] p = _pages[first >> PageBits];
            int at = first & PageMask;
            for (int i = 0; i < 8; i++) p[at + i] = default(Node);
            _parents[first >> PageBits][at >> 3] = parent;
            _used += 8;
            return first;
        }

        private void DropGroup(int first)
        {
            Node[] p = _pages[first >> PageBits];
            int at = first & PageMask;
            for (int i = 0; i < 8; i++) { p[at + i] = default(Node); p[at + i].Flags = Split; }     // (so UpdateEnd leaves them alone)
            p[at].Child = _freeLater;
            _freeLater = first;
            _used -= 8;
        }

        /// <summary>The update is over: the groups it gave up can be used again.</summary>
        public void Settle()
        {
            while (_freeLater != 0)
            {
                int f = _freeLater;
                Node[] p = _pages[f >> PageBits];
                _freeLater = p[f & PageMask].Child;
                p[f & PageMask].Child = _free;
                _free = f;
            }
        }

        private int ParentOf(int n) { return _parents[n >> PageBits][(n & PageMask) >> 3]; }

        // ---- walls (the game's AddWall, RemoveWall, CreateChildLeaves, RemoveChildLeaves, ExpandDownLeftBack, ExpandUpRightForward)

        /// <summary>The root becomes one of the 8 children of a root twice the size.</summary>
        private void Grow(int oldRootSlot)
        {
            Node old = _pages[0][0];
            int g = NewGroup(0);
            Node[] p = _pages[g >> PageBits];
            p[(g & PageMask) + oldRootSlot] = old;
            // (as in the game, space the grid did not reach before holds no air until the next change there)
            if (!_whole) for (int k = 0; k < 8; k++) if (k != oldRootSlot) { p[(g & PageMask) + k].Flags = Known; Touched(g + k); }
            if ((old.Flags & Split) != 0) _parents[old.Child >> PageBits][(old.Child & PageMask) >> 3] = g + oldRootSlot;
            else if ((old.Flags & Known) != 0 || Size == 1) Touched(g + oldRootSlot);
            Node r = default(Node);
            r.Child = g; r.Flags = Split;
            _pages[0][0] = r;
            Size *= 2;
        }

        public void AddWall(int x, int y, int z)
        {
            while (x < X || y < Y || z < Z) { X -= Size; Y -= Size; Z -= Size; Grow(7); }
            while (x >= X + Size || y >= Y + Size || z >= Z + Size) Grow(0);
            int n = 0, cx = X, cy = Y, cz = Z, size = Size;
            while (true)
            {
                Node[] p = _pages[n >> PageBits];
                int i = n & PageMask;
                ushort here = p[i].Room;
                p[i].Room = 0;
                if (size == 1)
                {
                    if (_small) { p[i].Room = here; SmallIn(ref p[i], x, y, z); return; }
                    Lost(here, 1);
                    p[i].Gas = 0f;
                    p[i].Flags = (byte)(p[i].Flags & ~(Oxygen | Known));
                    p[i].Walls++;
                    return;
                }
                if ((p[i].Flags & Split) == 0)
                {
                    if (!_small) Lost(here, size);
                    float gas = p[i].Gas; byte air = (byte)(p[i].Flags & (Oxygen | Known));
                    int g = NewGroup(n);
                    Node[] q = _pages[g >> PageBits];
                    int b = g & PageMask;
                    for (int k = 0; k < 8; k++) { q[b + k].Gas = gas; q[b + k].Flags = air; if (_small) q[b + k].Room = here; if ((air & Known) != 0) Touched(g + k); }
                    p = _pages[n >> PageBits];              // (NewGroup may have replaced the first page)
                    p[i].Child = g;
                    p[i].Flags = (byte)((p[i].Flags & ~(Oxygen | Known)) | Split);
                }
                int half = size / 2, slot = 0;
                if (x >= cx + half) { slot |= 4; cx += half; }
                if (y >= cy + half) { slot |= 2; cy += half; }
                if (z >= cz + half) { slot |= 1; cz += half; }
                size = half;
                n = p[i].Child + slot;
            }
        }

        /// <summary>False: there is no such wall cell (the game logs "We have reached wrong leaf somehow").</summary>
        public bool RemoveWall(int x, int y, int z)
        {
            if (_small) return SmallOut(x, y, z);
            int n = 0, cx = X, cy = Y, cz = Z, size = Size;
            bool found = true;
            while (true)
            {
                Node[] p = _pages[n >> PageBits];
                int i = n & PageMask;
                p[i].Room = 0;
                if (size == 1)
                {
                    p[i].Walls--;
                    if (p[i].Walls == 0) { p[i].Gas = 0f; p[i].Flags = (byte)((p[i].Flags & ~Oxygen) | Known); Touched(n); _freed.Add(Pack(x, y, z)); }     // (where a wall was there is no air yet)
                    break;
                }
                if ((p[i].Flags & Split) == 0) { found = false; break; }
                int half = size / 2, slot = 0;
                if (x >= cx + half) { slot |= 4; cx += half; }
                if (y >= cy + half) { slot |= 2; cy += half; }
                if (z >= cz + half) { slot |= 1; cz += half; }
                size = half;
                n = p[i].Child + slot;
            }
            // 8 empty siblings become their parent again, as far up as that goes
            for (int s = size; n != 0; s *= 2)
            {
                int g = n & ~7;
                Node[] p = _pages[g >> PageBits];
                int b = g & PageMask;
                for (int k = 0; k < 8; k++) if ((p[b + k].Flags & Split) != 0 || p[b + k].Walls > 0) return found;
                float gas = 0f;
                for (int k = 0; k < 8; k++) gas += (p[b + k].Flags & Known) != 0 ? p[b + k].Gas : Shown(p[b + k].Room) == 0 && !_whole ? OutsideAir : 0f;
                for (int k = 0; k < 8; k++) Lost(p[b + k].Room, s);
                gas /= 8f;                                  // (and, as in the game, it no longer says which gas)
                n = ParentOf(n);
                Node[] q = _pages[n >> PageBits];
                DropGroup(g);
                q[n & PageMask].Gas = gas;
                q[n & PageMask].Flags = (byte)((q[n & PageMask].Flags & ~(Split | Oxygen)) | Known);
                Touched(n);
            }
            return found;
        }

        // ---- looking things up

        /// <summary>The cell a place is in (one outside the grid: the cell at its edge the game would find).</summary>
        public int Leaf(int x, int y, int z)
        {
            int n = 0, cx = X, cy = Y, cz = Z, size = Size;
            while (true)
            {
                Node[] p = _pages[n >> PageBits];
                int i = n & PageMask;
                if ((p[i].Flags & Split) == 0) return n;
                int half = size / 2, slot = 0;
                if (x >= cx + half) { slot |= 4; cx += half; }
                if (y >= cy + half) { slot |= 2; cy += half; }
                if (z >= cz + half) { slot |= 1; cz += half; }
                size = half;
                n = p[i].Child + slot;
            }
        }

        /// <summary>The air a cell counts with in this update (while it runs).</summary>
        public void AirOf(int n, out float density, out bool oxygen)
        {
            Node d = At(n);
            bool known = (d.Flags & Known) != 0;
            density = known ? d.Gas : _whole ? 0f : OutsideAir;
            oxygen = known ? (d.Flags & Oxygen) != 0 : !_whole;
        }

        public Node At(int n) { Node d = _pages[n >> PageBits][n & PageMask]; d.Room = Shown(d.Room); return d; }        // (with its room, not its label)

        /// <summary>A cell's corner and size.</summary>
        public void Place(int n, out int x, out int y, out int z, out int size)
        {
            // up to the root, then down again along the same way
            int depth = 0; long way = 0;
            for (int m = n; m != 0; m = ParentOf(m)) { way = (way << 3) | (long)(m & 7); depth++; }
            x = X; y = Y; z = Z; size = Size;
            for (; depth > 0; depth--)
            {
                int slot = (int)(way & 7); way >>= 3;
                size /= 2;
                if ((slot & 4) != 0) x += size;
                if ((slot & 2) != 0) y += size;
                if ((slot & 1) != 0) z += size;
            }
        }

        public int SizeOf(int n)
        {
            int s = Size;
            for (int m = n; m != 0; m = ParentOf(m)) s /= 2;
            return s;
        }

        public delegate void LeafVisitor(int x, int y, int z, int size, Node n);

        /// <summary>Every cell without children, in the game's order (GetLeaves).</summary>
        public void Leaves(LeafVisitor visit) { Leaves(0, X, Y, Z, Size, visit); }

        private void Leaves(int n, int x, int y, int z, int size, LeafVisitor visit)
        {
            Node d = _pages[n >> PageBits][n & PageMask];
            if ((d.Flags & Split) == 0) { d.Room = Shown(d.Room); visit(x, y, z, size, d); return; }
            int h = size / 2;
            for (int k = 0; k < 8; k++) Leaves(d.Child + k, x + ((k & 4) != 0 ? h : 0), y + ((k & 2) != 0 ? h : 0), z + ((k & 1) != 0 ? h : 0), h, visit);
        }

        // ---- going over a space

        // the cells still to do and the cells done: one pair for all grids (the game's ship code runs on one thread), given back when big
        private static int[] _stack = new int[1024];
        private static int _n;
        private static readonly List<int[]> _donePages = new List<int[]>();
        private static int _done;
        private static readonly int[] _up = new int[40];

        private static void Push(int n) { if (_n == _stack.Length) Array.Resize(ref _stack, _n * 2); _stack[_n++] = n; }
        private static void Done(int n)
        {
            if ((_done >> 14) == _donePages.Count) _donePages.Add(new int[1 << 14]);
            _donePages[_done >> 14][_done & 16383] = n;
            _done++;
        }

        public static int DoneCount { get { return _done; } }
        public static int DoneAt(int i) { return _donePages[i >> 14][i & 16383]; }
        public static void ForgetDone() { _done = 0; }

        /// <summary>Give the working lists' memory back after a big update.</summary>
        public static void Trim()
        {
            _done = 0; _n = 0;
            if (_stack.Length > 65536) _stack = new int[1024];
            if (_donePages.Count > 4) _donePages.RemoveRange(4, _donePages.Count - 4);
            if (_cleared.Length > 65536) _cleared = new int[0];
            _clearedN = 0;
        }

        private bool _outside;      // a neighbour was asked for past the grid's edge

        /// <summary>Puts the open, not yet done cells touching a cell's 6 sides on the stack. False: the cell is at the grid's edge.</summary>
        private void PushAround(int n, bool onlyNoRoom)
        {
            PushSide(n, 4, true, onlyNoRoom); PushSide(n, 4, false, onlyNoRoom);
            PushSide(n, 2, true, onlyNoRoom); PushSide(n, 2, false, onlyNoRoom);
            PushSide(n, 1, true, onlyNoRoom); PushSide(n, 1, false, onlyNoRoom);
        }

        /// <param name="bit">4, 2, 1: along x, y, z</param>
        /// <param name="up">towards more (true) or less</param>
        private void PushSide(int n, int bit, bool up, bool onlyNoRoom)
        {
            // up the tree until the neighbour is a sibling, then down again as far as it goes
            int d = 0, m = n;
            while (true)
            {
                if (m == 0) { _outside = true; return; }
                int slot = m & 7;
                if (((slot & bit) != 0) != up) break;
                _up[d++] = slot;
                m = ParentOf(m);
            }
            m ^= bit;
            Node[] p = _pages[m >> PageBits];
            while (d > 0 && (p[m & PageMask].Flags & Split) != 0)
            {
                m = p[m & PageMask].Child + (_up[--d] ^ bit);
                p = _pages[m >> PageBits];
            }
            PushFace(m, up ? 0 : bit, bit, onlyNoRoom);
        }

        /// <summary>The cells of one face of a cell (itself, when it has no children).</summary>
        private void PushFace(int m, int want, int bit, bool onlyNoRoom)
        {
            Node d = _pages[m >> PageBits][m & PageMask];
            if ((d.Flags & Split) == 0)
            {
                if (d.Walls > 0) return;
                if (_collecting) { Push(m); return; }
                if (_comparing) { if (Shown(d.Room) != _roomHere) _differs = true; return; }
                if ((d.Flags & Seen) != 0) { if ((d.Flags & Open) != 0) _touchedOpen = true; return; }
                if (onlyNoRoom && Shown(d.Room) > 0) return;
                Push(m);
                return;
            }
            for (int k = 0; k < 8; k++) if ((k & bit) == want) PushFace(d.Child + k, want, bit, onlyNoRoom);
        }

        private bool _touchedOpen;

        // the cells whose air was set in this update (Known): forgotten when it is over, as in the game
        private static int[] _cleared = new int[0];
        private static int _clearedN;
        public static int ClearedCount { get { return _clearedN; } }
        private static void Touched(int n)
        {
            if (_clearedN == _cleared.Length) Array.Resize(ref _cleared, Math.Max(1024, _clearedN * 2));
            _cleared[_clearedN++] = n;
        }

        // Places where a wall was taken away and the two sides still have different rooms. The game leaves that so when the part's scanned cells miss one side (some
        // corner pieces and slopes): a room with a hole keeps its air until the next change anywhere around, when going over the whole outside finds it. So while
        // there is such a place, the outside is gone over whole here too, and the result stays the game's.
        private List<long> _seams;
        private static readonly List<long> _freed = new List<long>();
        private bool _whole;
        private static bool _differs; private static ushort _roomHere;
        public int Seams { get { return _seams == null ? 0 : _seams.Count; } }
        public static long Pack(int x, int y, int z) { return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF); }
        private static int Un(long v, int shift) { int i = (int)((v >> shift) & 0x1FFFFF); return i >= 0x100000 ? i - 0x200000 : i; }

        private bool IsSeam(long at)
        {
            int n = Leaf(Un(at, 42), Un(at, 21), Un(at, 0));
            Node d = At(n);
            if (d.Walls > 0) return false;
            _comparing = true; _differs = false; _roomHere = d.Room;
            PushAround(n, false);
            _comparing = false;
            return _differs;
        }
        private static bool _comparing;

        private void FindSeams()
        {
            if (_freed.Count == 0 && _seams == null) return;
            List<long> left = null;
            for (int pass = 0; pass < 2; pass++)
            {
                List<long> l = pass == 0 ? _seams : _freed;
                if (l != null) for (int i = 0; i < l.Count; i++) if (IsSeam(l[i])) { if (left == null) left = new List<long>(); left.Add(l[i]); }
            }
            _seams = left;
            _freed.Clear(); if (_freed.Capacity > 65536) _freed.Capacity = 0;
        }

        public delegate void RoomAir(ushort room, out float density, out bool oxygen);

        /// <summary>The game's ClearRoomsVoxels: every open cell joined to this place loses its room and remembers that room's air. (The game does that to all
        /// of the outside too, on a big ship millions of cells: they have no room to lose and all hold the same air, OutsideAir, so nothing is done to them.)</summary>
        public void ClearFrom(int x, int y, int z, HashSet<ushort> rooms, RoomAir air)
        {
            _n = 0;
            int start = Leaf(x, y, z);
            Node s = At(start);
            if ((s.Flags & Seen) != 0 || s.Walls > 0 || (s.Room == 0 && !_whole)) return;
            Push(start);
            while (_n > 0)
            {
                int n = _stack[--_n];
                Node[] p = _pages[n >> PageBits];
                int i = n & PageMask;
                if ((p[i].Flags & Seen) != 0 || p[i].Walls > 0) continue;
                ushort room = Shown(p[i].Room);
                if (!_airKnown || room != _airRoom) { rooms.Add(room); air(room, out _airDensity, out _airOxygen); _airRoom = room; _airKnown = true; }
                p[i].Room = 0;
                p[i].Gas = _airDensity;
                p[i].Flags = (byte)((p[i].Flags & ~Oxygen) | Seen | Known | (_airOxygen ? Oxygen : 0));
                Touched(n);
                PushAround(n, false);
            }
        }
        private static bool _airKnown, _airOxygen; private static ushort _airRoom; private static float _airDensity;

        public void ClearStart() { _clearedN = 0; _airKnown = false; _whole = _seams != null || Pristine; _freed.Clear(); }

        /// <summary>All places are done: the cells are unmarked again.</summary>
        public void ClearEnd()
        {
            for (int k = 0; k < _clearedN; k++) { int n = _cleared[k]; _pages[n >> PageBits][n & PageMask].Flags &= 255 ^ Seen; }
            _airKnown = false;
        }

        /// <summary>ClearEnd, and these rooms are gone.</summary>
        public void ClearEnd(HashSet<ushort> rooms) { ClearEnd(); FreeRooms(rooms); }

        public bool WouldStart(int leaf) { Node d = At(leaf); return (d.Flags & Seen) == 0 && d.Room == 0 && d.Walls == 0; }

        /// <summary>The game's CreateRoomFromSeed, up to the room's number: goes over the open space a cell is in (Done* lists it). True: it has no way out
        /// - a room. False: it is open to the outside (and then it may not have been gone over whole: the rest of it is outside too).</summary>
        public bool Explore(int leaf, out long volume, out double gas, out long freshVolume, out double freshGas)
        {
            volume = 0; gas = 0; freshVolume = 0; freshGas = 0;
            _done = 0; _n = 0; _outside = false; _touchedOpen = false;
            Push(leaf);
            while (_n > 0)
            {
                int n = _stack[--_n];
                Node[] p = _pages[n >> PageBits];
                int i = n & PageMask;
                if ((p[i].Flags & Seen) != 0 || Shown(p[i].Room) > 0 || p[i].Walls > 0) continue;
                p[i].Flags |= Seen;
                Done(n);
                int size = SizeOf(n);
                long v = (long)size * size * size;
                bool known = (p[i].Flags & Known) != 0;
                double g = (known ? p[i].Gas : _whole ? 0f : OutsideAir) * (double)v;
                volume += v; gas += g;
                if ((p[i].Flags & Oxygen) == 0 && (known || _whole)) { freshVolume += v; freshGas += g; }
                PushAround(n, true);
                if (_outside || _touchedOpen)
                {
                    for (int k = 0; k < _done; k++) { int m = DoneAt(k); _pages[m >> PageBits][m & PageMask].Flags |= Open; Opened(m); }
                    _n = 0;
                    return false;
                }
            }
            _explored = volume;
            return true;
        }
        private long _explored;

        // the cells marked open in this update, to unmark
        private static readonly List<int> _openCells = new List<int>();
        private static void Opened(int n) { _openCells.Add(n); }

        /// <summary>The space just gone over becomes this room.</summary>
        public void GiveRoom(ushort room)
        {
            ushort label = NewLabel(room, _explored);
            for (int k = 0; k < _done; k++) { int m = DoneAt(k); Node[] p = _pages[m >> PageBits]; p[m & PageMask].Room = label; p[m & PageMask].Flags &= 255 ^ Seen; }
        }

        /// <summary>The end of an update: marks off, remembered air gone (the game's Cleanup).</summary>
        public void UpdateEnd()
        {
            for (int k = 0; k < _openCells.Count; k++) { int m = _openCells[k]; _pages[m >> PageBits][m & PageMask].Flags &= 255 ^ (Seen | Open); }
            _openCells.Clear(); if (_openCells.Capacity > 65536) _openCells.Capacity = 0;
            for (int k = 0; k < _clearedN; k++)
            {
                int m = _cleared[k]; Node[] p = _pages[m >> PageBits];
                if ((p[m & PageMask].Flags & Split) != 0) continue;
                p[m & PageMask].Gas = 0f; p[m & PageMask].Flags &= 255 ^ (Oxygen | Known);
            }
            _clearedN = 0;
            Settle();
            FindSeams();
        }
    }
}
