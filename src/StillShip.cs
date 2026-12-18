// Aboard a very big ship that flies (the player's side).
//
// Base game: a player's game has the ship's outside as colliders too, to see what the player aims at (and to put parts on). They are moved along with the ship in every step,
// and the physics goes through all of them for it: a 100 m ship (66,000 colliders) 31 ms a step while it flies straight and 137 ms while it turns, two or three steps a frame.
//
// What is done with them is asked from where the player is, aboard: what is in front of them within a few metres. So while nothing else is near, the ship's outside stays
// where it is in that physics scene, and the player is looked for at the same place of it: the game's sums get that place and turn of the ship for just these steps (where its
// outside is put, where things lying aboard are put, where the player's eyes are). The answers are the same objects at the same distance.
// Not while the player holds a tool, part or cable, or places a ship (then places are worked out, not only what is hit), near ground, or with another ship, player or thing
// outside within 100 m: then all of it is the game's own.
using System;
using System.Reflection;
using Core.Utils;
using HarmonyLib;
using Managers.Client;
using Planets.Colliders;
using Players;
using Players.Interface.Model;
using Players.Services;
using Ships;
using Ships.Interface.Model;
using Ships.Interface.Model.State;
using Ships.Joints;
using Ships.Services;
using UnityEngine;
using WorldObjects;
using WorldObjects.Services;
using WorldTracking.Interface.Model.Spaces;
using WorldTracking.Interface.Model.Spaces.Common;
using WorldTracking.Interface.Services;

namespace DecreasedRamUsage
{
    internal static class StillShip
    {
        private const int Big = 3000; private const float Near = 100f;
        private static AccessTools.FieldRef<ShipState, ShipPhysicsState> _state; private static AccessTools.FieldRef<WorldPhysicsClientUpdater, PlanetColliders> _ground;
        private static TrackedShipClient _ship; private static Vector3 _p; private static Quaternion _q; private static GameObject _body; private static ShipPhysicsState _true; private static bool _in; private static int _calm, _step;
        public static bool On = true; public static long Steps; public static int Held, LetGo; public static string Why = "";
        public static bool Now { get { return _ship != null; } }
        public static TrackedShipClient Ship { get { return _ship; } }

        public static void Init(HarmonyLib.Harmony h)
        {
            _state = AccessTools.FieldRefAccess<ShipState, ShipPhysicsState>("_physicsState"); _ground = AccessTools.FieldRefAccess<WorldPhysicsClientUpdater, PlanetColliders>("_planetColliders");
            h.Patch(Need(typeof(WorldPhysicsClientUpdater), "UpdateShipPhysics"), prefix: Mine(nameof(Decide), Priority.First), finalizer: Mine(nameof(Out), Priority.Last));
            h.Patch(Need(typeof(WorldPhysicsClientUpdater), "PrepareWorldObjectPhysics"), prefix: Mine(nameof(In), Priority.First), finalizer: Mine(nameof(Out), Priority.Last));
            h.Patch(Need(typeof(TrackedPlayerLocalClient), "CalculateCameraPhysics"), prefix: Mine(nameof(In), Priority.First), postfix: Mine(nameof(Eyes), Priority.First), finalizer: Mine(nameof(Out), Priority.Last));
            h.Patch(Need(typeof(TrackedShipClient), "UnloadRigidbody"), prefix: Mine(nameof(Unloading), Priority.First));
        }
        private static MethodInfo Need(Type t, string m) { MethodInfo i = AccessTools.Method(t, m); if (i == null) throw new Exception(t.Name + "." + m + " isn't there"); return i; }
        private static HarmonyMethod Mine(string n, int p) { return new HarmonyMethod(typeof(StillShip).GetMethod(n, BindingFlags.NonPublic | BindingFlags.Static)) { priority = p }; }
        private static T S<T>() where T : class { return Core.Services.ServiceLocator.GetService<T>(); }

        private static void Decide(WorldPhysicsClientUpdater __instance)
        {
            try
            {
                _in = false; _step++; TrackedShipClient ship = null; TrackedPlayerLocalClient me = S<PlayersClientTracker>().LocalPlayer;
                string why = !On ? "switched off" : me == null ? "no player" : Aboard(me, out ship) ?? Busy(me) ?? (_ground(__instance).Colliders.Count > 0 ? "near ground" : null) ?? (_step % 5 == 0 || _ship == null ? Company(ship) : null);
                if (_ship != null && (why != null || ship != _ship || ship.ExteriorObject != _body)) { Why = why ?? "another ship"; LetGo++; _ship = null; _calm = 0; }
                if (_ship == null)
                {
                    if (why != null) { Why = why; _calm = 0; return; }
                    if (++_calm < 25) return;        // (half a second of nothing)
                    _ship = ship; _body = ship.ExteriorObject; _p = _body.transform.position; _q = _body.transform.rotation; Held++;
                }
                Steps++; In();
            }
            catch (Exception e) { GiveUp(e); }
        }

        private static string Aboard(TrackedPlayerLocalClient me, out TrackedShipClient root)
        {
            root = null; ISpace sp; ISpacesClientProvider spaces = S<ISpacesClientProvider>();
            if (!spaces.TryGetSpace(me.ReceivedSpaceId, out sp) || !(sp is ShipRelativeSpace)) return "not aboard";
            if (!S<ShipsClientTracker>().TryGetTrackedRootShip(((ShipRelativeSpace)sp).ShipId, out root) || root == null || !root.IsRigidbodyLoaded) return "no ship";
            if (root.ExteriorObject.transform.hierarchyCount < Big) return "not big";
            return spaces.TryGetSpace(me.SpaceId, out sp) && sp is ShipRelativeSpace ? null : "not aboard";
        }

        private static string Busy(TrackedPlayerLocalClient me)
        {
            switch (me.StateVal)
            {
                case PlayerStateType.Piloting: case PlayerStateType.Walking: case PlayerStateType.Waiting: case PlayerStateType.Reading: case PlayerStateType.Writing:
                // (12-04, EndlessSkys: flying about in F1 inside it is being aboard too; out of it, "not aboard" lets go)
                case PlayerStateType.CheatFlying: case PlayerStateType.InteractingWithChest: case PlayerStateType.InteractingWithLever: case PlayerStateType.InteractingWithGenericPart: break;
                default: return "player " + me.StateVal;
            }
            return S<LocalSelectedToolTracker>().SelectedTool != null ? "a tool in hand" : null;
        }

        private static string Company(TrackedShipClient ship)
        {
            var hb = ship.GetHullCoordBounds(); float mine = hb.Radius + hb.Center.magnitude + Near; Vector3 at = _state(ship.State).Position, now = ship.ExteriorObject.transform.position;
            ShipsClientTracker ships = S<ShipsClientTracker>(); TrackedShipClient root; ISpacesClientProvider spaces = S<ISpacesClientProvider>(); ISpace sp;
            foreach (TrackedShipClient o in ships.Ships)
            {
                if (o == ship || !o.IsRigidbodyLoaded || o.ExteriorObject == null || (ships.TryGetTrackedRootShip(o.Id, out root) && root == ship)) continue;
                hb = o.GetHullCoordBounds(); if (Close(o.ExteriorObject.transform.position, hb.Radius + hb.Center.magnitude + mine, at, now)) return "ship " + o.Id + " near";
            }
            foreach (TrackedPlayerOtherClient o in S<PlayersClientTracker>().OtherPlayers) if (o.IsPhysicsLoaded && Close(o.PhysicsState.Position, mine, at, now)) return "a player outside";
            foreach (TrackedWorldObjectClient o in S<WorldObjectsClientTracker>().Objects)
                if (o.IsRigidbodyLoaded && !(spaces.TryGetSpace(o.SpaceId, out sp) && sp is ShipRelativeSpace) && Close(o.LoadedRigidbody.transform.position, mine, at, now)) return "a thing outside";
            return null;
        }
        private static bool Close(Vector3 p, float d, Vector3 a, Vector3 b) { return (p - a).sqrMagnitude < d * d || (p - b).sqrMagnitude < d * d; }

        // ---- the ship's place for just these steps

        private static void In()
        {
            if (_ship == null || _in) return; ref ShipPhysicsState s = ref _state(_ship.State); _true = s; s = new ShipPhysicsState(_true.SpaceId, _p, _q, _true.Velocity); _in = true;
        }

        private static void Out() { if (!_in) return; _in = false; if (_ship != null) _state(_ship.State) = _true; }

        private static void Eyes(ref CameraPhysicsData __result)
        {
            // (drawn standing still, the eyes' direction is the ship's own already: StillPicture.cs)
            Vector3 d = __result.Direction; if (StillPicture.Eyes(_in ? _q : StillPicture.Turn, ref d)) __result.Direction = d;
            else if (_in) __result.Direction = _q * (Quaternion.Inverse(_true.Rotation) * __result.Direction);
        }

        private static void Unloading(TrackedShipClient __instance) { if (__instance == _ship) { Out(); _ship = null; _calm = 0; } }

        private static void GiveUp(Exception e) { try { Out(); } catch { } _ship = null; On = false; Log.Once("stillship", "aboard big ships: an error, the ship's outside is moved along again as in the base game until the next start: " + e); }

        public static string Say() { return "the outside of a big ship left where it is while flying: " + (_ship != null ? "now" : "not now (" + Why + ")") + ", " + Steps + " steps, " + Held + " times, let go " + LetGo + " times"; }
    }
}
