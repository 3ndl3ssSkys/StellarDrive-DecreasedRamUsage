// The second copy of Performance+'s merged meshes.
//
// Performance+ draws a ship's thousands of small pieces as a few merged meshes a block (SocketBatcher): far less work for the graphics card, but 475 MB of
// meshes for a ship with 8,000 machine parts. Unity keeps every mesh made by code twice, on the graphics card and once more in RAM, in case code wants to read or
// change it. Performance+ never does: when a part changes it throws the block's meshes away and makes new ones from the parts themselves. So once a block is
// made, the copy in RAM is let go of. What is drawn is the same.
//
// Performance+ itself is not changed; without it, or with a version that works differently, this does nothing.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DecreasedRamUsage
{
    internal static class MergedMeshes
    {
        private static FieldInfo _built;
        public static long Freed; public static int Meshes;

        /// <summary>Once every mod is loaded. False: Performance+ is not here.</summary>
        public static bool Init(HarmonyLib.Harmony h)
        {
            Type batcher = AccessTools.TypeByName("PerformancePlus.SocketBatcher");
            if (batcher == null) return false;
            Type ship = batcher.GetNestedType("ShipBatch", BindingFlags.NonPublic | BindingFlags.Public);
            _built = ship != null ? AccessTools.Field(ship, "Built") : null;
            MethodInfo made = ship != null ? AccessTools.Method(batcher, "RebuildBlock", new[] { ship, typeof(Vector3Int) }) : null;
            if (made == null || _built == null || _built.FieldType != typeof(Dictionary<Vector3Int, List<GameObject>>)) throw new Exception("this Performance+ merges its meshes another way");
            h.Patch(made, postfix: new HarmonyMethod(typeof(MergedMeshes), nameof(Made)));
            return true;
        }

        private static void Made(object __0, Vector3Int __1)
        {
            try
            {
                List<GameObject> made;
                if (!((Dictionary<Vector3Int, List<GameObject>>)_built.GetValue(__0)).TryGetValue(__1, out made)) return;
                foreach (GameObject g in made)
                {
                    MeshFilter f;
                    if (g == null || !g.TryGetComponent(out f)) continue;
                    Mesh m = f.sharedMesh;
                    if (m == null || !m.isReadable || m.name != "PerfSockets") continue;
                    long bytes = (long)m.vertexCount * m.GetVertexBufferStride(0);
                    for (int s = 0; s < m.subMeshCount; s++) bytes += (long)m.GetIndexCount(s) * (m.indexFormat == UnityEngine.Rendering.IndexFormat.UInt32 ? 4 : 2);
                    m.UploadMeshData(true);
                    Freed += bytes; Meshes++;
                }
            }
            catch (Exception e) { Log.Once("merged", "Performance+'s merged meshes keep their copy in RAM: " + e.Message); }
        }
    }
}
