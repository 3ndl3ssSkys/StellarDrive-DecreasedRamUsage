// PLAYER'S SIDE ONLY. A very big ship turned a lot in one step.
//
// Physics engines keep all boxes sorted along the axes. From one step to the next little changes, but a ship of 66,000 colliders turned 40 degrees at once has to be sorted anew by
// swapping neighbours: 46 s on the Death Star, two minutes when it ends up along the axes (12-04, EndlessSkys). About a second for each degree.
// It happens when a ship is put somewhere, when a player's game has missed some of a turn, and when StillShip lets go of the colliders, which stayed behind while the ship turned.
// Here: for more than a degree and a half the ship is taken to an empty physics scene, turned there and brought back: 1.1 s, whatever the angle.
// Not on the server: there the ship is one body with all the colliders on it, and neither moving that to another scene nor making it again ends in time (minutes). Free flight sees to it
// that its colliders never are far behind (FreeFlight.Follow).
using System;
using HarmonyLib;
using Ships.Physics;
using Ships.Physics.Model;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DecreasedRamUsage
{
    internal static class BigTurns
    {
        private const int Big = 8000; private const float Degrees = 1.5f;
        private static Scene _empty; public static int Turns; public static string Last = "";

        public static void Init(HarmonyLib.Harmony h)
        {
            Put(h, "SetPhysicsStateClient", nameof(Client));
        }
        private static void Put(HarmonyLib.Harmony h, string m, string mine)
        {
            var i = AccessTools.Method(typeof(ShipRigidbody), m); if (i == null) throw new Exception("ShipRigidbody." + m + " isn't there");
            h.Patch(i, prefix: new HarmonyMethod(typeof(BigTurns), mine) { priority = Priority.High });
        }

        // (half the angle's sine: exact for small ones, where Unity's own Angle says 0)
        public static float Apart(Quaternion a, Quaternion b) { Quaternion d = a * Quaternion.Inverse(b); return 2f * Mathf.Rad2Deg * Mathf.Asin(Mathf.Min(1f, Mathf.Sqrt(d.x * d.x + d.y * d.y + d.z * d.z))); }

        private static void Client(ShipRigidbody __instance, ShipPhysicsCalculationProperties props)
        {
            Transform t = __instance.transform; if (t.parent != null || t.hierarchyCount < Big || Apart(t.rotation, props.PhysicsState.Rotation) < Degrees) return;
            Vector3 p = props.PhysicsState.Position; Quaternion q = props.PhysicsState.Rotation; Away(t.gameObject, () => t.SetPositionAndRotation(p, q));
        }

        private static void Away(GameObject g, Action turn)
        {
            var w = System.Diagnostics.Stopwatch.StartNew(); Scene home = g.scene;
            if (!_empty.IsValid()) _empty = SceneManager.CreateScene("big ships turned", new CreateSceneParameters { localPhysicsMode = LocalPhysicsMode.Physics3D });
            SceneManager.MoveGameObjectToScene(g, _empty);
            try { turn(); Physics.SyncTransforms(); } finally { SceneManager.MoveGameObjectToScene(g, home); }
            Turns++; Last = g.name + " in " + w.ElapsedMilliseconds + " ms"; if (Turns <= 10 || Turns % 50 == 0) Log.Msg("turned in one go: " + Last + " [" + Turns + "]");
        }

        public static string Say() { return "big ships turned in one go: " + Turns + "; " + Last; }
    }
}
