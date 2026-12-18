// A very big ship flying (the server's side, also the server inside a single player game).
//
// Base game: each step that a ship moves in, the physics goes through every one of its colliders, also with nothing anywhere to hit. A 100 m ship (47,000 colliders):
// 7 ms a step flying straight and 41 ms turning, in the cheapest collision mode (57 and 70 in the game's own), and the step in which it sets off takes 350 ms.
//
// Here, while nothing is near such a ship, its flight is worked out on a body without colliders that has the same weight, middle, spread of weight, speed and turn, gets the
// game's own forces, and is moved by the same physics: ShipRigidbody works on that one instead. The colliders stay where they were, asleep, and cost nothing. When
// something comes near (another ship, a player or a thing outside, any ground), the ship gets its own body back where it is now, and everything is as in the base game.
// "Near": the space between them, less what they close in 4 s, is under 150 m; the same for where the colliders were left.
// Who asks for the ship's place, turn or speed gets the right ones (the game keeps them in the ship's state). Where the game or a mod looks at the body itself (docked ships
// let go, a new ship placed, a warp, something built), the ship gets its own body back first, or it is seen to here.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Managers.Server.Services;
using Managers.Server.Updaters;
using Ships;
using Ships.Grid.Model;
using Ships.Joints;
using Ships.Physics;
using Ships.Physics.Model;
using Ships.Services;
using UnityEngine;
using UnityEngine.SceneManagement;
using WorldTracking.Interface.Model.Spaces;
using WorldTracking.Interface.Model.Spaces.Common;
using WorldTracking.Interface.Services;

namespace DecreasedRamUsage
{
    internal static class FreeFlight
    {
        private const int Big = 4000;              // (objects on the body: the ship's colliders and what holds them)
        private const float Near = 150f, Away = 400f, Secs = 4f;

        private sealed class Light
        {
            public TrackedShipServer Ship; public ShipRigidbody Sr; public Rigidbody Heavy, R; public Vector3 I, Middle; public float Mass, Set, Edit, FirstEdit; public int Tick; public bool Automatic, Waits, Kin; public Vector3 W;
        }
        private sealed class Cand { public TrackedShipServer Ship; public ShipRigidbody Sr; public float NotBefore; }

        private static readonly Dictionary<ShipRigidbody, Light> _light = new Dictionary<ShipRigidbody, Light>();
        private static readonly Dictionary<ShipRigidbody, Cand> _cands = new Dictionary<ShipRigidbody, Cand>(); private static readonly Dictionary<GameObject, TrackedShipServer> _ships = new Dictionary<GameObject, TrackedShipServer>();
        private static AccessTools.FieldRef<ShipRigidbody, Rigidbody> _body; private static AccessTools.FieldRef<ShipServerPhysics, ShipRigidbody> _of;
        private static Scene _scene; private static int _tick; private static readonly List<GameObject> _roots = new List<GameObject>(); private static readonly List<Light> _list = new List<Light>();
        public static long Steps; public static int Entered, Left; public static string Last = ""; public static bool On = true;
        public static int Now { get { return _light.Count; } }
        public static bool Has(ShipRigidbody s) { return _light.Count > 0 && _light.ContainsKey(s); }

        public static void Init(HarmonyLib.Harmony h)
        {
            _body = AccessTools.FieldRefAccess<ShipRigidbody, Rigidbody>("_rigidbody"); _of = AccessTools.FieldRefAccess<ShipServerPhysics, ShipRigidbody>("_shipRigidbody");
            h.Patch(Need(typeof(PhysicsScenesServerUpdater), "PreparePhysicsScenes"), postfix: Mine(nameof(Decide)));
            h.Patch(Need(typeof(PhysicsScenesServerUpdater), "SimulatePhysics"), prefix: Mine(nameof(Simulate)));
            h.Patch(Need(typeof(ShipRigidbody), "SetRootPhysicsStateServer"), prefix: Mine(nameof(GoesOn)), postfix: Mine(nameof(WasSet)));
            h.Patch(Need(typeof(ShipRigidbody), "ApplyForces"), prefix: Mine(nameof(Pushed)));
            h.Patch(Need(typeof(ShipRigidbody), "DisableAutomaticCalculation"), prefix: Mine(nameof(AutomaticOff)));
            h.Patch(Need(typeof(ShipRigidbody), "EnableAutomaticCalculation"), prefix: Mine(nameof(AutomaticOn)));
            foreach (string m in new[] { "SetJoint", "UpdateJoint", "ClearJoint", "UpdateRootWarpState" }) h.Patch(Need(typeof(ShipRigidbody), m), prefix: Mine(nameof(OwnBody)));
            h.Patch(Need(typeof(ShipServerPhysics), "UnloadRigidbody"), prefix: Mine(nameof(Unloading)));
            h.Patch(Need(typeof(ShipsJointsTreeTrackerServer), "UnparentLoadedShip"), prefix: Mine(nameof(LetGo)), postfix: Mine(nameof(WasLetGo)));
            h.Patch(Need(typeof(ShipInteractionService), "IsNewShipPlacementFree"), prefix: Mine(nameof(NewShip)));
        }

        /// <summary>DedicatedServer takes a ship whose body sleeps for a ship at rest. Not one that flies like this.</summary>
        public static void InitMods(HarmonyLib.Harmony h)
        {
            Type rate = AccessTools.TypeByName("DedicatedServer.ShipRate"), hold = AccessTools.TypeByName("DedicatedServer.Hold"); if (rate == null) return;
            MethodInfo still = AccessTools.Method(rate, "Still"), motion = AccessTools.Method(rate, "Motion"), stop = hold != null ? AccessTools.Method(hold, "Stop") : null;
            if (still == null || motion == null) { On = false; Log.Msg("  FreeFlight: off (this DedicatedServer rests ships another way)"); return; }
            h.Patch(still, prefix: Mine(nameof(StillOr))); h.Patch(motion, prefix: Mine(nameof(MotionOr))); if (stop != null) h.Patch(stop, postfix: Mine(nameof(Stopped)));
        }

        private static MethodInfo Need(Type t, string m) { MethodInfo i = AccessTools.Method(t, m); if (i == null) throw new Exception(t.Name + "." + m + " isn't there"); return i; }
        private static HarmonyMethod Mine(string n) { return new HarmonyMethod(typeof(FreeFlight).GetMethod(n, BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First }; }

        // ---- each step, with every object in its physics scene and before anybody moves or asks

        private static void Decide()
        {
            try
            {
                _tick++; if (_tick % 50 == 1 || _ships.Count == 0) Look();
                if (_light.Count > 0)
                {
                    _list.Clear(); _list.AddRange(_light.Values);
                    foreach (Light l in _list)
                    {
                        if (l.Heavy == null || l.R == null || l.Sr == null) { Drop(l); continue; }
                        string why = !On ? "switched off" : l.Ship.IsShipDestroyed || !l.Ship.IsRigidbodyLoaded ? "gone" : l.Heavy.transform.parent != null ? "docked" : Elsewhere(l.Ship) ? "warp or ground" : Company(l.Ship, l.Heavy, l);
                        // (12-04: turning the colliders costs the physics a third of a second for each degree, all at once or bit by bit. Left behind for a whole turn, as in 1.2.0, the server
                        // stood still for half a minute when the ship got its own body back. So they follow, a little in each step: see Follow)
                        float lag = BigTurns.Apart(l.Heavy.rotation, l.R.rotation);
                        if (lag > 3f && why != null && why != "gone" && why != "docked") { Follow(l, 0.3f); continue; }
                        if (why == null && lag > 0.02f) Follow(l, lag > 3f ? 0.15f : 0.05f);
                        if (why != null) Back(l, why);
                        else if (l.Edit > 0f && (Time.realtimeSinceStartup - l.Edit > 2f || Time.realtimeSinceStartup - l.FirstEdit > 15f)) Weigh(l);
                    }
                }
                if (!On) return;
                foreach (Cand c in _cands.Values)
                {
                    if (c.Sr == null || _light.ContainsKey(c.Sr)) continue; Rigidbody r = _body(c.Sr);
                    if (r != null && !r.isKinematic && Speed(r) > 1e-6f) Try(c);
                }
            }
            catch (Exception e) { GiveUp(e); }
        }

        private static float Speed(Rigidbody r) { return r.linearVelocity.sqrMagnitude + r.angularVelocity.sqrMagnitude; }

        private static void Look()
        {
            _ships.Clear(); ShipsServerTracker t = Core.Services.ServiceLocator.GetService<ShipsServerTracker>(); if (t == null) return;
            foreach (TrackedShipServer s in t.Ships) if (s != null && s.IsRigidbodyLoaded && s.RigidbodyObject != null) _ships[s.RigidbodyObject] = s;
            foreach (KeyValuePair<GameObject, TrackedShipServer> kv in _ships)
            {
                if (kv.Key.transform.parent != null || kv.Key.transform.hierarchyCount < Big) continue;
                ShipRigidbody sr = kv.Key.GetComponent<ShipRigidbody>(); if (sr != null && !_cands.ContainsKey(sr)) _cands[sr] = new Cand { Ship = kv.Value, Sr = sr };
            }
            foreach (ShipRigidbody gone in _cands.Keys.Where(k => k == null || k.transform.parent != null || k.transform.hierarchyCount < Big).ToList()) _cands.Remove(gone);
        }

        private static bool Elsewhere(TrackedShipServer s)
        {
            ISpace p; return !Core.Services.ServiceLocator.GetService<ISpacesServerProvider>().TryGetSpace(s.SpaceId, out p) || p is WarpSpace || p is ShipRelativeSpace || p is PlanetSurfaceSpace;
        }

        /// <summary>What is near this ship, or near where its colliders were left (null: nothing). Without l: before it starts, with more room.</summary>
        private static string Company(TrackedShipServer ship, Rigidbody heavy, Light l)
        {
            heavy.gameObject.scene.GetRootGameObjects(_roots);
            try
            {
                if (_roots.Count < 2) return null;
                Rigidbody r = l != null ? l.R : heavy; CoordBounds b = ship.GetHullCoordBounds(); float gap = l == null ? Away : Near, secs = l == null ? 2f * Secs : Secs;
                Vector3 p = r.position + r.rotation * b.Center, v = r.linearVelocity, left = heavy.position + heavy.rotation * b.Center;
                for (int i = 0; i < _roots.Count; i++)
                {
                    GameObject g = _roots[i]; if (g == null || g == heavy.gameObject || !g.activeInHierarchy) continue;
                    Rigidbody o = g.GetComponent<Rigidbody>(); ShipRigidbody osr = g.GetComponent<ShipRigidbody>();       // (a ship made in this step has no body yet)
                    if (o == null && osr == null) { if (g.GetComponentInChildren<Collider>(false) != null) return "ground or something fixed (" + g.name + ")"; continue; }
                    Vector3 at = o != null ? o.position : g.transform.position, ov = o == null || o.isKinematic ? Vector3.zero : o.linearVelocity; float size = 5f; bool away = false; Vector3 stays = at;
                    if (osr != null)
                    {
                        size = 100f; Light ol; Quaternion q = o != null ? o.rotation : g.transform.rotation; Vector3 mid = Vector3.zero; TrackedShipServer s;
                        if (_ships.TryGetValue(g, out s)) { CoordBounds ob = s.GetHullCoordBounds(); size = ob.Radius; mid = ob.Center; }
                        stays = at + q * mid;
                        if (_light.TryGetValue(osr, out ol) && ol.R != null) { away = true; at = ol.R.position; q = ol.R.rotation; ov = ol.R.linearVelocity; }
                        at += q * mid;
                    }
                    float room = b.Radius + size + gap, d = room + (ov - v).magnitude * secs;
                    if ((at - p).sqrMagnitude < d * d) return "'" + g.name + "' " + (at - p).magnitude.ToString("0") + " m off";
                    // (colliders left behind are still there for who comes by)
                    if (l != null && !away) { d = room + ov.magnitude * secs; if ((at - left).sqrMagnitude < d * d) return "'" + g.name + "' near where its colliders are"; }
                    if (l == null && away) { d = room + v.magnitude * secs; if ((stays - p).sqrMagnitude < d * d) return "the colliders of '" + g.name + "'"; }
                }
                return null;
            }
            finally { _roots.Clear(); }
        }

        private static bool Try(Cand c)
        {
            if (!On || Time.realtimeSinceStartup < c.NotBefore) return false;
            TrackedShipServer s = c.Ship; Rigidbody heavy = _body(c.Sr);
            if (heavy == null || heavy.isKinematic || s.IsShipDestroyed || !s.IsRigidbodyLoaded || s.RigidbodyObject != c.Sr.gameObject || heavy.transform.parent != null || Elsewhere(s) || Company(s, heavy, null) != null) { c.NotBefore = Time.realtimeSinceStartup + 1f; return false; }
            if (!_scene.IsValid()) _scene = SceneManager.CreateScene("big ships in free flight", new CreateSceneParameters { localPhysicsMode = LocalPhysicsMode.Physics3D });
            GameObject g = new GameObject("free flight of " + c.Sr.name); SceneManager.MoveGameObjectToScene(g, _scene); g.transform.SetPositionAndRotation(heavy.position, heavy.rotation);
            Rigidbody r = g.AddComponent<Rigidbody>();
            var l = new Light { Ship = s, Sr = c.Sr, Heavy = heavy, R = r, I = heavy.inertiaTensor, Mass = heavy.mass, Set = heavy.mass, Middle = heavy.centerOfMass, Tick = _tick, Automatic = heavy.automaticInertiaTensor };
            r.useGravity = false; r.interpolation = RigidbodyInterpolation.None; r.collisionDetectionMode = CollisionDetectionMode.Discrete; r.automaticCenterOfMass = false; r.automaticInertiaTensor = false;
            r.mass = l.Mass; r.centerOfMass = l.Middle; r.inertiaTensor = l.I; r.inertiaTensorRotation = heavy.inertiaTensorRotation; r.linearDamping = heavy.linearDamping; r.angularDamping = heavy.angularDamping;
            r.maxAngularVelocity = heavy.maxAngularVelocity; r.maxLinearVelocity = heavy.maxLinearVelocity; r.sleepThreshold = heavy.sleepThreshold; r.solverIterations = heavy.solverIterations; r.solverVelocityIterations = heavy.solverVelocityIterations; r.constraints = heavy.constraints;
            r.linearVelocity = heavy.linearVelocity; r.angularVelocity = heavy.angularVelocity;
            Vector3 f = heavy.GetAccumulatedForce(), q = heavy.GetAccumulatedTorque(); if (f != Vector3.zero) r.AddForce(f); if (q != Vector3.zero) r.AddTorque(q);
            heavy.Sleep(); _body(c.Sr) = r; _light[c.Sr] = l; Entered++; Tell(c.Sr.name + ": nothing near it, flies without its " + heavy.transform.hierarchyCount + " objects");
            return true;
        }

        private static void Back(Light l, string why)
        {
            if (!_light.Remove(l.Sr)) return; Left++; var t = System.Diagnostics.Stopwatch.StartNew(); Cand c; if (_cands.TryGetValue(l.Sr, out c)) c.NotBefore = Time.realtimeSinceStartup + 10f;
            Rigidbody r = l.R, h = l.Heavy; bool still = l.Waits ? l.Kin : r.isKinematic; Vector3 v = l.Waits ? l.Ship.PhysicsState.Velocity : r.linearVelocity, w = l.Waits ? l.W : r.angularVelocity;
            // (by its body alone, as the game puts ships in their place: moved as an object, with everything on it, Unity goes through each of 47,000 colliders, and that takes
            // 4 s, or minutes if it works out the weight spread again after each)
            h.isKinematic = still; h.position = r.position; h.rotation = r.rotation; h.mass = r.mass; h.centerOfMass = r.centerOfMass;
            if (l.Edit > 0f && l.Automatic) h.automaticInertiaTensor = true;
            if (!still) { h.linearVelocity = v; h.angularVelocity = w; Vector3 f = l.Waits ? Vector3.zero : r.GetAccumulatedForce(), q = l.Waits ? Vector3.zero : r.GetAccumulatedTorque(); if (f != Vector3.zero) h.AddForce(f); if (q != Vector3.zero) h.AddTorque(q); }
            _body(l.Sr) = h; UnityEngine.Object.Destroy(r.gameObject); Tell(l.Sr.name + ": its own body again (" + why + ") in " + t.ElapsedMilliseconds + " ms");
        }

        /// <summary>The colliders left behind are turned after the ship, by this much at most (0.05 degrees: about 20 ms of the server's time, 0.3: 100 ms).</summary>
        private static void Follow(Light l, float most)
        {
            Rigidbody h = l.Heavy; float lag = BigTurns.Apart(h.rotation, l.R.rotation); h.rotation = lag <= most ? l.R.rotation : Quaternion.Slerp(h.rotation, l.R.rotation, most / lag); h.Sleep(); Followed++; if (lag > Furthest) Furthest = lag;
        }
        public static long Followed; public static float Furthest;

        private static void Drop(Light l)
        {
            _light.Remove(l.Sr); if (l.Sr != null && l.Heavy != null) _body(l.Sr) = l.Heavy; if (l.R != null) UnityEngine.Object.Destroy(l.R.gameObject);
        }

        private static int _said;
        private static void Tell(string s) { Last = s; if (++_said <= 20 || _said % 100 == 0) Log.Msg("free flight: " + s + " [" + _said + "]"); }

        private static void GiveUp(Exception e)
        {
            On = false; Log.Once("freeflight", "free flight: switched off until the next start, big ships fly as in the base game: " + e);
            foreach (Light l in _light.Values.ToArray()) try { if (l.Heavy != null && l.R != null) Back(l, "an error"); else Drop(l); } catch { }
        }

        private static void Simulate(float deltaTime)
        {
            if (_light.Count == 0) return; bool any = false;
            foreach (Light l in _light.Values)
            {
                if (l.R == null) continue; if (l.Tick == _tick) { any = true; continue; }
                // (the game left it out of this step: nobody is at it. It waits, and goes on as it was when somebody comes)
                // (12-04, EndlessSkys: it was switched off here, and a body that is off says it is at 0 0 0, not turned. A ship held
                // still by DedicatedServer is left out of the steps too, so the server took that for its place: players' games were sent the ship lying exactly along the axes at the
                // origin, and their physics took 130 s for that one step. Now it stays on and only can't move)
                if (!l.Waits) { l.Waits = true; l.Kin = l.R.isKinematic; l.W = l.Kin ? Vector3.zero : l.R.angularVelocity; if (!l.Kin) l.R.isKinematic = true; }
            }
            if (any) { _scene.GetPhysicsScene().Simulate(deltaTime); Steps++; }
        }

        private static void GoesOn(ShipRigidbody __instance)
        {
            Light l; if (_light.Count == 0 || !_light.TryGetValue(__instance, out l) || !l.Waits || l.R == null) return;
            l.Waits = false; if (!l.Kin) { l.R.isKinematic = false; l.R.angularVelocity = l.W; }
        }

        // ---- what the game does to the body

        private static void WasSet(ShipRigidbody __instance)
        {
            Light l; if (_light.Count == 0 || !_light.TryGetValue(__instance, out l)) return; l.Tick = _tick; float m = l.R.mass;
            if (Mathf.Abs(m - l.Set) > 0.0005f * l.Set) { l.Set = m; l.R.inertiaTensor = l.I * (m / l.Mass); }        // (fuel, cargo: as much more or less as the weight, as Unity does it)
            if (l.Edit == 0f && (Mathf.Abs(m - l.Mass) > 0.15f * l.Mass || (l.R.centerOfMass - l.Middle).sqrMagnitude > 1f)) l.Edit = l.FirstEdit = Time.realtimeSinceStartup;
        }

        // (something built or taken off, or its weight is elsewhere: worked out by Unity on the colliders, as ever)
        private static void Weigh(Light l)
        {
            l.Edit = l.FirstEdit = 0f; Rigidbody h = l.Heavy; h.mass = l.R.mass; h.centerOfMass = l.R.centerOfMass; h.automaticInertiaTensor = true;
            l.I = h.inertiaTensor; l.Mass = l.Set = l.R.mass; l.Middle = l.R.centerOfMass; l.R.inertiaTensor = l.I; l.R.inertiaTensorRotation = h.inertiaTensorRotation; h.Sleep();
        }

        private static void Pushed(ShipRigidbody __instance, ShipPhysicsForcesResult forces)
        {
            Cand c; if (_cands.Count == 0 || !On || _light.ContainsKey(__instance) || !_cands.TryGetValue(__instance, out c)) return;
            if (forces.ForceToAdd == Vector3.zero && forces.TorqueToAddInNewtonMeters == Vector3.zero && forces.TorqueToAddInDegreesSecond == Vector3.zero) return;
            try { Try(c); } catch (Exception e) { GiveUp(e); }
        }

        private static bool AutomaticOff(ShipRigidbody __instance) { Light l; if (_light.Count == 0 || !_light.TryGetValue(__instance, out l)) return true; l.Heavy.automaticInertiaTensor = false; return false; }
        private static bool AutomaticOn(ShipRigidbody __instance) { Light l; if (_light.Count == 0 || !_light.TryGetValue(__instance, out l)) return true; l.Edit = Time.realtimeSinceStartup; if (l.FirstEdit == 0f) l.FirstEdit = l.Edit; return false; }

        private static void OwnBody(ShipRigidbody __instance) { Light l; if (_light.Count > 0 && _light.TryGetValue(__instance, out l)) Back(l, "docked or warping"); }

        private static void Unloading(ShipServerPhysics __instance)
        {
            if (_light.Count == 0) return; ShipRigidbody sr = _of(__instance); Light l; if (sr != null && _light.TryGetValue(sr, out l)) Drop(l);
        }

        // (the game takes the place of a ship let go from where its colliders are: those were left behind with this one's)
        private sealed class Off { public Vector3 P; public Quaternion Q; }
        private static void LetGo(TrackedShipServer ship, out Off __state)
        {
            __state = null; if (_light.Count == 0 || ship == null || ship.RigidbodyObject == null) return; Transform t = ship.RigidbodyObject.transform;
            foreach (Light l in _light.Values.ToArray())
                if (l.Heavy != null && l.R != null && t.IsChildOf(l.Heavy.transform))
                {
                    Transform h = l.Heavy.transform; Quaternion d = l.R.rotation * Quaternion.Inverse(h.rotation); __state = new Off { P = l.R.position + d * (t.position - h.position), Q = d * t.rotation };
                    Back(l, "a ship docked to it was let go"); return;
                }
        }
        private static void WasLetGo(TrackedShipServer ship, Off __state)
        {
            if (__state == null) return; WorldTracking.Interface.Model.LocalPhysicsState s = ship.LocalPhysicsState; s.Position = __state.P; s.Rotation = __state.Q;
            Core.Services.ServiceLocator.GetService<ISpacesServerProvider>().SetWorldObjectPhysics(ship, ship.SpaceId, s); ship.RigidbodyObject.transform.SetPositionAndRotation(__state.P, __state.Q);
        }

        private static void NewShip() { foreach (Light l in _light.Values.ToArray()) if (l.Heavy != null && l.R != null) Back(l, "a new ship is placed"); }

        // ---- DedicatedServer

        private static bool Any(List<TrackedShipServer> assembly) { foreach (Light l in _light.Values) if (assembly.Contains(l.Ship)) return true; return false; }
        private static bool StillOr(List<TrackedShipServer> assembly, ref bool __result) { if (_light.Count == 0 || !Any(assembly)) return true; __result = false; return false; }
        private static bool MotionOr(List<TrackedShipServer> assembly, ref string __result)
        {
            if (_light.Count == 0) return true;
            foreach (Light l in _light.Values) if (l.R != null && assembly.Contains(l.Ship) && (l.R.linearVelocity.sqrMagnitude > 0.09f || l.R.angularVelocity.sqrMagnitude > 0.0009f)) { __result = "moving #" + l.Ship.Id + " " + l.R.linearVelocity.magnitude.ToString("0.00") + " m/s"; return false; }
            return true;
        }
        private static void Stopped(TrackedShipServer ship) { foreach (Light l in _light.Values) if (l.Ship == ship && l.R != null && !l.R.isKinematic) { l.R.linearVelocity = Vector3.zero; l.R.angularVelocity = Vector3.zero; } }

        public static string Say() { return "big ships in free flight: " + _light.Count + " now (" + _cands.Count + " big enough), " + Entered + " times, " + Left + " times back, " + Steps + " steps, colliders turned after it " + Followed + " times (at most " + Furthest.ToString("0.0") + " degrees behind); " + Last; }
    }
}
