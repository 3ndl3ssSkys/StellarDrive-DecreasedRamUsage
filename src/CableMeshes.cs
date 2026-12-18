// Meshes of cables that are gone.
//
// Base game: each cable drawn makes its own meshes (CableVisual.UpdateCableMesh), and only a cable pulled shorter than 2 cm destroys them. A cable that is
// unplugged, or whose ship goes out of sight, is destroyed without them, so they stay in memory until the world is left - about 58 KB a cable, and again
// each time the ship comes back into view. Here they go with their cable.
using System;
using HarmonyLib;
using Ships.Cables.VisualObjects;
using UnityEngine;

namespace DecreasedRamUsage
{
    internal static class CableMeshes
    {
        private static AccessTools.FieldRef<CableVisual, Mesh[]> _meshes;
        public static int Freed;

        public static void Init(HarmonyLib.Harmony h)
        {
            _meshes = AccessTools.FieldRefAccess<CableVisual, Mesh[]>("_cableDynamicMesh");
            System.Reflection.MethodInfo made = AccessTools.Method(typeof(CableVisual), "UpdateCableMesh");
            if (made == null) throw new Exception("the game has no CableVisual.UpdateCableMesh any more");
            h.Patch(made, postfix: new HarmonyMethod(typeof(CableMeshes), nameof(Made)));
        }

        private static void Made(CableVisual __instance)
        {
            Mesh[] m = _meshes(__instance);
            if (m == null) return;
            CableMeshOwner o;
            if (!__instance.TryGetComponent(out o)) o = __instance.gameObject.AddComponent<CableMeshOwner>();
            o.Meshes = m;
        }
    }

    internal sealed class CableMeshOwner : MonoBehaviour
    {
        // (not copied when the game copies a whole ship for a picture or a hologram: a copy shows the same meshes but must not destroy them)
        [NonSerialized] public Mesh[] Meshes;

        private void OnDestroy()
        {
            if (Meshes == null) return;
            foreach (Mesh m in Meshes) if (m != null) { Destroy(m); CableMeshes.Freed++; }
            Meshes = null;
        }
    }
}
