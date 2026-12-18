// A door in a big ship (or one plate, between rooms), for less.
//
// A door that opens or closes is a wall taken out and one put in. The game goes over every cell joined to it twice (all of the rooms on both sides), and so did this mod:
// on a 100 m ship whose halls and corridors are one room, 400 ms on the server and as much in each player's game, for every door.
//
// Here the cells keep a label, and which room a label belongs to is kept beside them (a room can have several labels). When a small change touches only real rooms (not the
// outside), the two sides are walked step by step at the same time, until they meet - then it is one room - or until one of them has been gone over whole: that is the
// small side, and only its cells get a new label. What is left is the big side, as it was. Its volume and air follow from what the rooms had before.
// The rooms come out as the game makes them: the same cells, in the same order, with the same numbers and seed cells; air within the last digit.
// Anything else (the outside, the first time, a room with a hole the game has not noticed yet, docked ships with rooms of their own) is done the whole way as before.
using System;
using System.Collections.Generic;

namespace DecreasedRamUsage
{
    public sealed partial class RoomGrid
    {
        private const ushort Fresh = ushort.MaxValue;           // (label of a cell where a wall was, during a small change: its air is in Gas. Put together with the
                                                                // cells around it, as the game does when 8 are free, it no longer says which gas: then all of that counts as fresh)
        private ushort[] _room = new ushort[8];                 // label -> room (label 0: none)
        private long[] _volume = new long[8];                   // label -> cells (in the smallest cells)
        private readonly Dictionary<ushort, List<ushort>> _labels = new Dictionary<ushort, List<ushort>>();       // room -> its labels
        private int _labelHint = 1;

        public ushort RoomOf(int n) { return Shown(_pages[n >> PageBits][n & PageMask].Room); }
        private ushort Shown(ushort label) { return label == 0 || label == Fresh ? (ushort)0 : _room[label]; }

        private ushort NewLabel(ushort room, long volume)
        {
            int l = _labelHint;
            while (l < _room.Length && (_room[l] != 0 || _volume[l] != 0)) l++;
            if (l >= Fresh) throw new Exception("too many rooms in one ship");
            if (l >= _room.Length) { int n = Math.Min(_room.Length * 2, (int)Fresh); Array.Resize(ref _room, n); Array.Resize(ref _volume, n); }
            _labelHint = l + 1; _room[l] = room; _volume[l] = volume;
            List<ushort> own; if (!_labels.TryGetValue(room, out own)) _labels[room] = own = new List<ushort>(1);
            own.Add((ushort)l);
            return (ushort)l;
        }

        private void FreeLabel(ushort l) { _room[l] = 0; _volume[l] = 0; if (l < _labelHint) _labelHint = l; }

        /// <summary>These rooms' cells have all been cleared: their labels can be used again.</summary>
        private void FreeRooms(HashSet<ushort> rooms)
        {
            foreach (ushort r in rooms)
            {
                List<ushort> own; if (r == 0 || !_labels.TryGetValue(r, out own)) continue;
                foreach (ushort l in own) FreeLabel(l);
                _labels.Remove(r);
            }
        }

        /// <summary>A cell that goes although its room was not cleared (the game too leaves such a room behind, without cells).</summary>
        private void Lost(ushort label, long size) { if (label != 0 && label != Fresh) _volume[label] -= size * size * size; }

        public bool KnowsRoom(ushort r) { return _labels.ContainsKey(r); }

        // ---- a small change

        private bool _small;
        private static readonly List<long> _in = new List<long>(), _out = new List<long>();           // (cells that became walls, that no longer are)
        private readonly List<ushort> _old = new List<ushort>();                                       // the rooms it touches
        private readonly List<float> _oldAir = new List<float>(); private readonly List<bool> _oldOxygen = new List<bool>(); private readonly List<long> _oldLeft = new List<long>();

        public bool Small { get { return _small; } }
        public static long SmallUpdates, SmallCells;

        private bool Within(int x, int y, int z) { return x >= X && y >= Y && z >= Z && x < X + Size && y < Y + Size && z < Z + Size; }

        /// <summary>May this place take part in a small change? A wall, or in a real room (added to rooms when asked).</summary>
        public bool Fits(int x, int y, int z, HashSet<ushort> rooms)
        {
            if (!Within(x, y, z)) return false;
            int n = Leaf(x, y, z); if (_pages[n >> PageBits][n & PageMask].Walls > 0) return true;
            ushort r = RoomOf(n); if (r == 0) return false;
            if (rooms != null) rooms.Add(r);
            return true;
        }

        /// <summary>A wall about to go: all that is open around it must be in rooms that are done again (else the game leaves a room with a hole in it).</summary>
        public bool FitsOut(int x, int y, int z, HashSet<ushort> rooms)
        {
            for (int k = 0; k < 6; k++)
            {
                int a = x + (k == 0 ? 1 : k == 1 ? -1 : 0), b = y + (k == 2 ? 1 : k == 3 ? -1 : 0), c = z + (k == 4 ? 1 : k == 5 ? -1 : 0);
                if (!Within(a, b, c)) return false;
                int n = Leaf(a, b, c); if (_pages[n >> PageBits][n & PageMask].Walls > 0) continue;
                ushort r = RoomOf(n); if (r == 0 || !rooms.Contains(r)) return false;
            }
            return true;
        }

        public void SmallStart(HashSet<ushort> rooms, RoomAir air)
        {
            _small = true; _whole = false; _clearedN = 0; _in.Clear(); _out.Clear(); _old.Clear(); _oldAir.Clear(); _oldOxygen.Clear(); _oldLeft.Clear();
            foreach (ushort r in rooms) { float d; bool o; air(r, out d, out o); _old.Add(r); _oldAir.Add(d); _oldOxygen.Add(o); }
        }

        /// <summary>AddWall's last step in a small change.</summary>
        private void SmallIn(ref Node n, int x, int y, int z)
        {
            if (n.Walls == 0) { if (n.Room != 0 && n.Room != Fresh) _volume[n.Room]--; n.Room = 0; _in.Add(Pack(x, y, z)); }
            n.Gas = 0f; n.Flags = (byte)(n.Flags & ~(Oxygen | Known)); n.Walls++;
        }

        private bool SmallOut(int x, int y, int z)
        {
            int n = 0, cx = X, cy = Y, cz = Z, size = Size;
            while (size > 1)
            {
                Node d = _pages[n >> PageBits][n & PageMask];
                if ((d.Flags & Split) == 0) return false;
                int half = size / 2, slot = 0;
                if (x >= cx + half) { slot |= 4; cx += half; }
                if (y >= cy + half) { slot |= 2; cy += half; }
                if (z >= cz + half) { slot |= 1; cz += half; }
                size = half; n = d.Child + slot;
            }
            Node[] p = _pages[n >> PageBits]; int i = n & PageMask;
            p[i].Walls--;
            if (p[i].Walls > 0) return true;
            p[i].Room = Fresh; p[i].Gas = 0f; p[i].Flags = 0; _out.Add(Pack(x, y, z));
            for (long v = 1; n != 0; v *= 8)
            {
                int g = n & ~7, b = g & PageMask; p = _pages[g >> PageBits];
                for (int k = 0; k < 8; k++) if ((p[b + k].Flags & Split) != 0 || p[b + k].Walls > 0) return true;
                float gas = 0f;
                for (int k = 0; k < 8; k++)
                {
                    ushort l = p[b + k].Room; if (l == Fresh) { gas += p[b + k].Gas; continue; }
                    int o = _old.IndexOf(Shown(l)); if (o >= 0) gas += _oldAir[o];
                    if (l != 0) _volume[l] -= v;
                }
                n = ParentOf(n); Node[] q = _pages[n >> PageBits]; i = n & PageMask;
                DropGroup(g);
                q[i].Room = Fresh; q[i].Gas = gas / 8f; q[i].Flags = 0;
            }
            return true;
        }

        private struct Block { public int X, Y, Z, Size; }
        private static readonly List<Block> _blocks = new List<Block>(); private static readonly HashSet<long> _blockAt = new HashSet<long>(); private static readonly List<int> _freshCells = new List<int>();

        /// <summary>The walls that go are gone, the new ones are not there yet: which cells are fresh now (a new wall can split them).</summary>
        public void SmallBetween()
        {
            _blocks.Clear(); _blockAt.Clear();
            foreach (long c in _out)
            {
                Block b; int n = Leaf(Un(c, 42), Un(c, 21), Un(c, 0)); if (_pages[n >> PageBits][n & PageMask].Room != Fresh) continue;
                Place(n, out b.X, out b.Y, out b.Z, out b.Size); if (_blockAt.Add(Pack(b.X, b.Y, b.Z))) _blocks.Add(b);
            }
        }

        private void FreshOf(int n) { Node d = _pages[n >> PageBits][n & PageMask]; if ((d.Flags & Split) != 0) { for (int k = 0; k < 8; k++) FreshOf(d.Child + k); return; } if (d.Walls == 0 && d.Room == Fresh) _freshCells.Add(n); }

        private void FindFresh()
        {
            _freshCells.Clear();
            foreach (Block b in _blocks)
            {
                int n = 0, cx = X, cy = Y, cz = Z, size = Size;
                while (size > b.Size)
                {
                    Node d = _pages[n >> PageBits][n & PageMask]; int half = size / 2, slot = 0;
                    if (b.X >= cx + half) { slot |= 4; cx += half; }
                    if (b.Y >= cy + half) { slot |= 2; cy += half; }
                    if (b.Z >= cz + half) { slot |= 1; cz += half; }
                    size = half; n = d.Child + slot;
                }
                FreshOf(n);
            }
        }

        // ---- the two sides

        private sealed class Side
        {
            public Side In; public readonly List<int> Cells = new List<int>(); public int Next; public ulong Rooms; public bool Done; public int No;
            public ushort Room; public bool Given;
            public Side Top { get { Side s = this; while (s.In != null) s = s.In; return s; } }
        }
        private readonly Dictionary<int, Side> _side = new Dictionary<int, Side>(); private readonly List<Side> _sides = new List<Side>();
        private bool _collecting;

        private Side Meet(Side a, Side b)
        {
            a = a.Top; b = b.Top; if (a == b) return a;
            if (a.Cells.Count < b.Cells.Count) { Side t = a; a = b; b = t; }
            // (the cells b still has to look around from are put where a will come to them; those it is through with, where a is through)
            if (b.Next > 0) { int done = b.Next; a.Cells.InsertRange(a.Next, b.Cells.GetRange(0, done)); a.Next += done; b.Cells.RemoveRange(0, done); }
            a.Cells.AddRange(b.Cells); a.Rooms |= b.Rooms; b.In = a; b.Cells.Clear();
            return a;
        }

        private void Start(int n, Side with)
        {
            Node d = _pages[n >> PageBits][n & PageMask]; if (d.Walls > 0) return;
            ulong bit = 0;
            if (d.Room != Fresh) { int k = _old.IndexOf(Shown(d.Room)); if (k < 0) return; bit = 1UL << k; }
            Side s; if (_side.TryGetValue(n, out s)) { if (with != null) Meet(s, with); return; }
            if (with != null) s = with.Top; else { s = new Side { No = _sides.Count }; _sides.Add(s); }
            _side[n] = s; s.Cells.Add(n); s.Rooms |= bit;
        }

        /// <summary>One more cell of a side: what is around it is its side's too.</summary>
        private void Step(Side s)
        {
            Around(s.Cells[s.Next++], s);
        }

        private void Around(int n, Side s)
        {
            _n = 0; _collecting = true; PushAround(n, false); _collecting = false; SmallCells++;
            for (int i = 0; i < _n; i++)
            {
                int m = _stack[i]; Side o;
                if (_side.TryGetValue(m, out o)) { if (o.Top != s) s = Meet(s, o); continue; }
                ushort l = _pages[m >> PageBits][m & PageMask].Room; ulong bit = 0;
                if (l != Fresh) { int k = _old.IndexOf(Shown(l)); if (k < 0) continue; bit = 1UL << k; }
                _side[m] = s; s.Cells.Add(m); s.Rooms |= bit;
            }
            _n = 0;
        }

        /// <summary>The walls have been changed. Finds the sides; places: where the game looks for rooms.</summary>
        public void SmallSides(IEnumerable<long> places)
        {
            SmallUpdates++; _side.Clear(); _sides.Clear();
            FindFresh(); foreach (int n in _freshCells) Start(n, null);
            foreach (long c in _in)
            {
                int x = Un(c, 42), y = Un(c, 21), z = Un(c, 0);
                for (int k = 0; k < 6; k++)
                {
                    int a = x + (k == 0 ? 1 : k == 1 ? -1 : 0), b = y + (k == 2 ? 1 : k == 3 ? -1 : 0), d = z + (k == 4 ? 1 : k == 5 ? -1 : 0);
                    if (Within(a, b, d)) Start(Leaf(a, b, d), null);
                }
            }
            foreach (long c in places) Start(Leaf(Un(c, 42), Un(c, 21), Un(c, 0)), null);
            // around a wall that went: what was on its two sides belongs together, so each of the rooms there has a side from the start
            foreach (int n in _freshCells) { Side s; if (_side.TryGetValue(n, out s)) Around(n, s.Top); }
            var open = new List<Side>();
            while (true)
            {
                open.Clear(); ulong one = 0, more = 0;
                foreach (Side s in _sides) if (s.In == null && s.Next < s.Cells.Count) { open.Add(s); more |= one & s.Rooms; one |= s.Rooms; }
                // a side with more than one old room in it, or only where walls were, is not known until it has been looked at as well
                if (more == 0) { bool fresh = false; foreach (Side s in open) if (s.Rooms == 0) { fresh = true; for (int k = 0; k < 16 && s.In == null && s.Next < s.Cells.Count; k++) Step(s); } if (fresh) continue; break; }
                foreach (Side s in open) if ((s.Rooms & more) != 0) for (int k = 0; k < 32 && s.In == null && s.Next < s.Cells.Count; k++) Step(s);
            }
            foreach (Side s in _sides) if (s.In == null) s.Done = s.Next >= s.Cells.Count;
            // what is left of each old room for the side that was not gone over whole
            for (int k = 0; k < _old.Count; k++) { long v = 0; foreach (ushort l in _labels[_old[k]]) v += _volume[l]; _oldLeft.Add(v); }
            foreach (Side s in _sides) if (s.In == null && s.Done) foreach (int n in s.Cells) { ushort l = _pages[n >> PageBits][n & PageMask].Room; if (l == Fresh) continue; long z = SizeOf(n); _oldLeft[_old.IndexOf(Shown(l))] -= z * z * z; }
        }

        /// <summary>The side a place is on that the game would make a room of now: its number, or -1 (a wall, done already, or no room to be made again).</summary>
        public int SideAt(int x, int y, int z)
        {
            int n = Leaf(x, y, z); Node d = _pages[n >> PageBits][n & PageMask]; if (d.Walls > 0) return -1;
            Side s; if (_side.TryGetValue(n, out s)) { s = s.Top; return s.Given ? -1 : s.No; }
            return -1;        // (every place asked for was a start)
        }

        /// <summary>A side's volume and air, from what the old rooms had. fresh: the part of it that had no air of its own.</summary>
        public void SideSum(int side, out long volume, out double gas, out long freshVolume, out double freshGas)
        {
            Side s = _sides[side]; volume = 0; gas = 0; freshVolume = 0; freshGas = 0; long[] by = new long[_old.Count];
            if (s.Done) foreach (int n in s.Cells) { Node d = _pages[n >> PageBits][n & PageMask]; long z = SizeOf(n), v = z * z * z; if (d.Room == Fresh) { volume += v; freshVolume += v; gas += d.Gas * (double)v; freshGas += d.Gas * (double)v; } else by[_old.IndexOf(Shown(d.Room))] += v; }
            else
            {
                for (int k = 0; k < _old.Count; k++) if ((s.Rooms & (1UL << k)) != 0) by[k] = _oldLeft[k];
                foreach (int n in s.Cells) { Node d = _pages[n >> PageBits][n & PageMask]; if (d.Room != Fresh) continue; long z = SizeOf(n), v = z * z * z; volume += v; freshVolume += v; gas += d.Gas * (double)v; freshGas += d.Gas * (double)v; }
            }
            for (int k = 0; k < by.Length; k++) { double g = _oldAir[k] * (double)by[k]; volume += by[k]; gas += g; if (!_oldOxygen[k]) { freshVolume += by[k]; freshGas += g; } }
        }

        /// <summary>The side becomes this room. (Its cells are labelled when all are known: the other sides still go by the old rooms.)</summary>
        public void SideRoom(int side, ushort room) { _sides[side].Room = room; _sides[side].Given = true; }

        /// <summary>All rooms are known: the labels.</summary>
        public void SmallEnd()
        {
            foreach (Side s in _sides)
            {
                if (s.In != null || !s.Done) continue;
                long sum = 0; foreach (int n in s.Cells) { Node[] p = _pages[n >> PageBits]; ushort l = p[n & PageMask].Room; long z = SizeOf(n), v = z * z * z; if (l != Fresh && l != 0) _volume[l] -= v; sum += v; }
                ushort own = s.Given && s.Cells.Count > 0 ? NewLabel(s.Room, sum) : (ushort)0;
                foreach (int n in s.Cells) { Node[] p = _pages[n >> PageBits]; p[n & PageMask].Room = own; p[n & PageMask].Gas = 0f; }
            }
            foreach (Side s in _sides)
            {
                if (s.In != null || s.Done) continue;
                ushort first = 0;
                for (int k = 0; k < _old.Count; k++)
                {
                    if ((s.Rooms & (1UL << k)) == 0) continue;
                    List<ushort> was = _labels[_old[k]]; _labels.Remove(_old[k]);
                    foreach (ushort l in was)
                    {
                        if (_volume[l] <= 0) { FreeLabel(l); continue; }
                        _room[l] = s.Given ? s.Room : (ushort)0; if (!s.Given) continue;
                        List<ushort> own; if (!_labels.TryGetValue(s.Room, out own)) _labels[s.Room] = own = new List<ushort>(was.Count);
                        own.Add(l); if (first == 0) first = l;
                    }
                }
                foreach (int n in s.Cells)
                {
                    Node[] p = _pages[n >> PageBits]; if (p[n & PageMask].Room != Fresh) continue;
                    if (first == 0 && s.Given) first = NewLabel(s.Room, 0);
                    long z = SizeOf(n); p[n & PageMask].Room = first; p[n & PageMask].Gas = 0f; if (first != 0) _volume[first] += z * z * z;
                }
            }
            // rooms nothing is left of, or that nobody looks for any more (the game leaves those cells without a room)
            foreach (ushort r in _old) { List<ushort> own; if (!_labels.TryGetValue(r, out own)) continue; foreach (ushort l in own) if (_volume[l] <= 0) FreeLabel(l); else _room[l] = 0; _labels.Remove(r); }
            _side.Clear(); _sides.Clear(); _small = false;
            _in.Clear(); _out.Clear();
        }

        /// <summary>(tests) Do the labels' volumes and rooms add up?</summary>
        public string Check()
        {
            long[] v = new long[_room.Length]; string bad = null;
            Walk(0, Size, (l, size) => { if (l == Fresh || l >= v.Length) bad = "label " + l; else v[l] += size * size * size; });
            if (bad != null) return bad;
            for (int l = 1; l < v.Length; l++) if (_room[l] != 0 && v[l] != _volume[l]) return "label " + l + " of room " + _room[l] + ": " + v[l] + " cells, kept as " + _volume[l];
            foreach (KeyValuePair<ushort, List<ushort>> k in _labels) foreach (ushort l in k.Value) if (_room[l] != k.Key) return "label " + l + " of room " + k.Key + " says " + _room[l];
            return null;
        }
        private void Walk(int n, long size, Action<ushort, long> f) { Node d = _pages[n >> PageBits][n & PageMask]; if ((d.Flags & Split) == 0) { if (d.Walls == 0) f(d.Room, size); return; } for (int k = 0; k < 8; k++) Walk(d.Child + k, size / 2, f); }
    }
}
