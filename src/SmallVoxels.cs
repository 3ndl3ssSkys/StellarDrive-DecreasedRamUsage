// Which hull part is where (ShipGrid).
//
// Base game: a ship's hull map is kept in blocks of 8 x 8 x 8 m, and a block with one hull part in it has an object for each of its 512 places, 224 bytes each -
// on a big ship nearly all of them empty. Here an empty place is one shared empty object (never written to), and a place gets its own when hull comes.
using System;
using System.Reflection;
using HarmonyLib;
using Ships.Grid.Model;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using UnityEngine;

namespace DecreasedRamUsage
{
    internal static class SmallVoxels
    {
        private static AccessTools.FieldRef<ShipVoxelChunk, ShipVoxel[,,]> _voxels;
        private static AccessTools.FieldRef<ShipVoxelChunk, int> _occupied;
        private static readonly ShipVoxel Empty = new ShipVoxel();
        private static ShipVoxel[,,] _allEmpty;

        public static void Init(HarmonyLib.Harmony h)
        {
            _voxels = AccessTools.FieldRefAccess<ShipVoxelChunk, ShipVoxel[,,]>("_voxels");
            _occupied = AccessTools.FieldRefAccess<ShipVoxelChunk, int>("_occupiedVoxelCount");
            ConstructorInfo made = AccessTools.Constructor(typeof(ShipVoxelChunk), new Type[0]);
            MethodInfo set = AccessTools.Method(typeof(ShipVoxelChunk), "SetPart");
            if (made == null || set == null) throw new Exception("the game has no ShipVoxelChunk() or SetPart any more");
            Vector3Int n = ShipVoxelConstants.VoxelsGridSize;
            _allEmpty = new ShipVoxel[n.x, n.y, n.z];
            for (int x = 0; x < n.x; x++) for (int y = 0; y < n.y; y++) for (int z = 0; z < n.z; z++) _allEmpty[x, y, z] = Empty;
            h.Patch(set, prefix: new HarmonyMethod(typeof(SmallVoxels), nameof(SetPart)));      // (works on the game's own blocks too)
            h.Patch(made, prefix: new HarmonyMethod(typeof(SmallVoxels), nameof(BlockMade)));
        }

        private static bool BlockMade(ShipVoxelChunk __instance)
        {
            _voxels(__instance) = (ShipVoxel[,,])_allEmpty.Clone();
            return false;
        }

        private static bool SetPart(ShipVoxelChunk __instance, Vector3Int coord, VoxelPartType type, HullPart? hullPart)
        {
            ShipVoxel[,,] all = _voxels(__instance);
            ShipVoxel v = all[coord.x, coord.y, coord.z];
            if (ReferenceEquals(v, Empty))
            {
                if (!hullPart.HasValue) return false;
                v = new ShipVoxel();
                all[coord.x, coord.y, coord.z] = v;
            }
            bool had = v.HasPart;
            v.SetPart(type, hullPart);
            if (!had && v.HasPart) _occupied(__instance)++;
            else if (had && !v.HasPart) _occupied(__instance)--;
            if (!v.HasPart) all[coord.x, coord.y, coord.z] = Empty;
            return false;
        }
    }
}
