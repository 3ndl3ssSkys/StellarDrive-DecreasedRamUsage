// Somebody walking about in a very big ship.
//
// Base game, on the server (and in a game that is its own server): everyone aboard is also an invisible capsule on the ship's body, so that other things outside can hit
// them, and it is moved along with them each step (PlayerShipColliderUpdater). Unity then works out how the whole ship's weight is spread all over again, from
// every collider on it - the capsule has no weight in the game's sums, the ship's mass and middle are set by the game - and the ship is woken up. On a 100 m
// ship (40,000 colliders) that is about 27 ms a step, for as long as anyone aboard walks or only looks round, 17 ms more in each player's game because the woken ship
// is moved a hair each time, and all of it is drawn anew.
//
// And moving the capsule at all has the physics go through all of the ship's colliders: 17 ms a step there. So on a big ship it is not moved for a mere turn on the spot
// (a capsule is the same all round), and in a closed room, where nothing outside can get at anyone, every metre and where they come to stand. Outside: each step, as ever.
//
// Here that spread (the inertia) is kept as it was worked out while only people inside a big ship move. It is worked out again, by Unity as always, when the ship itself
// changes: hull and parts (once, when nobody has built anything for 2 s, or at once if the ship is moving or being pushed), something docked or undocked, something aboard that turns (at most every 5 s), its weight by more than 1 % (up to that it is
// made as much more or less as the weight), a move to another physics scene, or somebody aboard leaving.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Managers.Server.Updaters;
using Players;
using Players.Physics;
using Players.Services;
using Ships;
using Ships.Physics;
using Ships.Physics.Collision;
using Ships.Physics.Model;
using UnityEngine;
using WorldTracking.Interface.Model;

namespace DecreasedRamUsage
{
    internal static class QuietShips
    {
        private const int Big = 1500;       // (objects on the body: the ship's colliders and what holds them)

        private sealed class Held { public Rigidbody R; public Vector3 I, Middle; public Quaternion Q; public float Mass, Set; public int Due, Scene; public float Turned, Last, Edit, FirstEdit; }
        private static readonly Dictionary<Rigidbody, Held> _held = new Dictionary<Rigidbody, Held>();
        private static FieldInfo _colliders, _players; private static AccessTools.FieldRef<object, GameObject> _of; private static AccessTools.FieldRef<object, TrackedShipServer> _ship; private static AccessTools.FieldRef<object, PlayerCollider> _pc;
        public static long Kept, Again, Edits; public static int Now { get { return _held.Count; } }

        public static void Init(HarmonyLib.Harmony h)
        {
            Type t = typeof(PlayerShipColliderUpdater), e = t.GetNestedType("PlayerExternalShipCollider", BindingFlags.NonPublic);
            MethodInfo up = AccessTools.Method(t, "UpdateColliders"), leave = AccessTools.Method(t, "OnExitShip");
            _colliders = AccessTools.Field(t, "_colliders"); _players = AccessTools.Field(t, "_players");
            if (up == null || leave == null || e == null || _colliders == null || _players == null || _players.FieldType != typeof(PlayersServerTracker)) throw new Exception("the game carries its players another way");
            _of = AccessTools.FieldRefAccess<GameObject>(e, "ColliderObject"); _ship = AccessTools.FieldRefAccess<TrackedShipServer>(e, "Ship"); _pc = AccessTools.FieldRefAccess<PlayerCollider>(e, "PlayerCollider");
            h.Patch(up, prefix: Mine(nameof(Before))); h.Patch(leave, prefix: Mine(nameof(Leaving)));
            _body = AccessTools.FieldRefAccess<ShipRigidbody, Rigidbody>("_rigidbody");
            _before = AccessTools.FieldRefAccess<ShipRigidbody, Vector3>("_velocityBeforeSim"); _spinBefore = AccessTools.FieldRefAccess<ShipRigidbody, Vector3>("_angularVelocityBeforeSim");
            h.Patch(AccessTools.Method(typeof(ShipRigidbody), "ApplyForces"), prefix: Mine(nameof(Pushes)));
            h.Patch(AccessTools.Method(typeof(ShipRigidbody), "SetRootPhysicsStateServer"), prefix: Mine(nameof(Same)));
            h.Patch(AccessTools.Method(typeof(PhysicsScenesServerUpdater), "SimulatePhysics"), prefix: new HarmonyMethod(typeof(QuietShips).GetMethod(nameof(Simulating), BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First }, postfix: Mine(nameof(Simulated)));
            h.Patch(AccessTools.Method(typeof(ShipHullColliders), "UpdateColliders"), postfix: Mine(nameof(Built)));
            h.Patch(AccessTools.Method(typeof(ShipStatefulColliders), "AddStatefulPart"), postfix: Mine(nameof(Built)));
            h.Patch(AccessTools.Method(typeof(ShipStatefulColliders), "RemoveStatefulPart"), postfix: Mine(nameof(Built)));
            h.Patch(AccessTools.Method(typeof(ShipRigidbody), "EnableAutomaticCalculation"), prefix: Mine(nameof(Automatic)));
            h.Patch(AccessTools.Method(typeof(ShipRigidbody), "SetJoint"), prefix: Mine(nameof(Changed)), postfix: Mine(nameof(Changed)));
            h.Patch(AccessTools.Method(typeof(ShipRigidbody), "ClearJoint"), prefix: Mine(nameof(Changed)));
            h.Patch(AccessTools.Method(typeof(ShipRigidbody), "UpdateJoint"), prefix: Mine(nameof(JointWas)), postfix: Mine(nameof(JointIs)));
        }
        private static HarmonyMethod Mine(string n) { return new HarmonyMethod(typeof(QuietShips).GetMethod(n, BindingFlags.NonPublic | BindingFlags.Static)); }

        // ---- when the ship itself changes

        private static Held On(Component c) { Rigidbody r = c.GetComponentInParent<Rigidbody>(true); Held x; return r != null && _held.TryGetValue(r, out x) ? x : null; }

        private static void Changed(Component __instance)
        {
            if (_held.Count == 0) return;
            Held x = On(__instance); if (x != null) x.Due = Time.frameCount + 1;       // (what is destroyed is only gone with the next frame)
        }

        // something built or taken off: one plate changes next to nothing on a ship this big, so while people build, it is worked out once they pause
        private static void Built(Component __instance)
        {
            if (_held.Count == 0) return;
            Held x = On(__instance); if (x != null) Edited(x);
        }
        private static void Edited(Held x) { float now = Time.realtimeSinceStartup; x.Edit = now; if (x.FirstEdit == 0f) x.FirstEdit = now; Edits++; }

        // (the game switches the working out on again after each change to the hull)
        private static bool Automatic(ShipRigidbody __instance)
        {
            if (_held.Count == 0) return true;
            Rigidbody r = _body(__instance); Held x; if (r == null || !_held.TryGetValue(r, out x)) return true;
            Edited(x); return false;
        }

        private static bool EditDue(Held x)
        {
            if (x.Edit == 0f) return false;
            float now = Time.realtimeSinceStartup; Rest z;
            return now - x.Edit > 2f || now - x.FirstEdit > 15f || x.R.linearVelocity != Vector3.zero || x.R.angularVelocity != Vector3.zero || (_rest.TryGetValue(x.R, out z) && z.Pushed);
        }

        private static void JointWas(ShipRigidbody __instance, out KeyValuePair<Vector3, Quaternion> __state)
        { __state = _held.Count == 0 ? default(KeyValuePair<Vector3, Quaternion>) : new KeyValuePair<Vector3, Quaternion>(__instance.transform.localPosition, __instance.transform.localRotation); }
        private static void JointIs(ShipRigidbody __instance, KeyValuePair<Vector3, Quaternion> __state)
        {
            if (_held.Count == 0 || (__instance.transform.localPosition == __state.Key && __instance.transform.localRotation == __state.Value)) return;
            Held x = On(__instance); if (x != null && x.Turned == 0f) x.Turned = Time.realtimeSinceStartup;
        }

        private static void Leaving(PlayerShipColliderUpdater __instance, uint playerId)
        {
            try
            {
                if (_held.Count == 0) return; IDictionary d = (IDictionary)_colliders.GetValue(__instance); if (!d.Contains(playerId)) return;
                GameObject g = _of(d[playerId]); Held x = g != null ? On(g.transform) : null; if (x == null) return;
                // (the game takes the capsule away right now: worked out by Unity with that, as ever)
                Back(x);
            }
            catch (Exception e) { Log.Once("quiet-leave", "people in big ships: " + e); }
        }

        private static void Back(Held x) { _held.Remove(x.R); if (x.R != null) { x.R.automaticInertiaTensor = true; Again++; } }

        // ---- every step, just before the game moves the capsules

        private static bool Before(PlayerShipColliderUpdater __instance)
        {
            try
            {
                if (_held.Count > 0)
                    foreach (Held x in _held.Values.ToArray())
                    {
                        if (x.R == null) { _held.Remove(x.R); continue; }
                        if (x.R.automaticInertiaTensor) { _held.Remove(x.R); continue; }        // (worked out again by the game)
                        float m = x.R.mass;
                        if ((x.Due > 0 && Time.frameCount > x.Due) || EditDue(x) || (x.Turned > 0f && Time.realtimeSinceStartup - x.Last > 5f) || Mathf.Abs(m - x.Mass) > 0.01f * x.Mass || x.R.gameObject.scene.handle != x.Scene || (x.R.centerOfMass - x.Middle).sqrMagnitude > 0.0025f) Back(x);
                        else if (Mathf.Abs(m - x.Set) > 0.0005f * x.Set) { x.Set = m; x.R.inertiaTensor = x.I * (m / x.Mass); }        // (fuel, cargo: as much more or less as the weight, which is what Unity does too)
                    }
                IDictionary d = (IDictionary)_colliders.GetValue(__instance); if (d.Count == 0) return true;
                bool big = false; foreach (DictionaryEntry en in d) { GameObject g = _of(en.Value); if (g != null && g.transform.hierarchyCount >= Big) { big = true; break; } }
                if (!big) { if (_at.Count > 0) _at.Clear(); return true; }
                PlayersServerTracker players = (PlayersServerTracker)_players.GetValue(__instance);
                foreach (DictionaryEntry en in d)
                {
                    uint id = (uint)en.Key; ITrackedWorldObjectServer p = players.GetPlayer(id); if (p == null) continue;
                    GameObject g = _of(en.Value); if (g == null) continue;
                    Transform t = g.transform; TrackedPlayerServer who = p as TrackedPlayerServer;
                    if (t.hierarchyCount >= Big) Aboard(t);
                    if (t.hierarchyCount < Big) { t.localPosition = p.Position; t.localRotation = p.Rotation; if (who != null) _pc(en.Value).UpdateCrouching(who.PhysicsState.IsCrouching); continue; }
                    if (Moves(id, t, p, _ship(en.Value))) { Keep(t); t.localPosition = p.Position; t.localRotation = p.Rotation; Moved++; } else Left++;
                    if (who != null) _pc(en.Value).UpdateCrouching(who.PhysicsState.IsCrouching);
                }
                return false;
            }
            catch (Exception e) { Log.Once("quiet", "people in big ships: " + e); return true; }
        }

        // ---- does the capsule have to move now?

        private struct At { public Vector3 P; public float Since; }
        private static readonly Dictionary<uint, At> _at = new Dictionary<uint, At>();
        public static long Moved, Left;

        private static bool Moves(uint id, Transform t, ITrackedWorldObjectServer p, TrackedShipServer ship)
        {
            Vector3 to = p.Position, was = t.localPosition; float d = (to - was).sqrMagnitude;
            // (turning about its own long axis does not change a capsule)
            bool upright = Vector3.Dot(p.Rotation * Vector3.up, t.localRotation * Vector3.up) > 0.99999f;
            if (d == 0f && upright) { _at.Remove(id); return false; }
            if (!upright) { _at.Remove(id); return true; }
            // in a closed room nothing outside can get at them: every metre is enough, and where they end up standing
            if (d > 1f || ship == null || !ship.IsApproximatelyInRoom(to)) { _at.Remove(id); return true; }
            At a; float now = Time.realtimeSinceStartup;
            if (!_at.TryGetValue(id, out a) || a.P != to) { _at[id] = new At { P = to, Since = now }; return false; }
            if (now - a.Since < 0.5f) return false;
            _at.Remove(id); return true;
        }

        private static void Keep(Transform t)
        {
            Rigidbody r = t.GetComponentInParent<Rigidbody>(true); if (r == null || !r.automaticInertiaTensor) return;
            var x = new Held { R = r, I = r.inertiaTensor, Q = r.inertiaTensorRotation, Mass = r.mass, Set = r.mass, Scene = r.gameObject.scene.handle, Middle = r.centerOfMass, Last = Time.realtimeSinceStartup };
            r.automaticInertiaTensor = false; r.inertiaTensor = x.I; r.inertiaTensorRotation = x.Q;
            _held[r] = x; Kept++;
        }

        // ---- and back to sleep
        // The physics lets a ship sleep that nothing moves or pushes (one floating in space). Waking is dear: the first step takes 350-400 ms on a 100 m ship, and each one
        // after that 17 ms until it sleeps again. It is woken by things that don't move it at all: a capsule aboard moved, a part built or taken off, its weight set anew,
        // and the game itself, which gives every ship its speed again in each step, also if that is nothing. (DedicatedServer leaves that out for ships that have stood
        // still for 3 s. Until then each sleep ended with the next step: 12-03, a 350 ms stall every 25 steps on My Server 8.)
        // So a big ship with somebody aboard that slept at the end of the last step is put back to sleep before the next one, unless it has speed or is pushed or turned.
        // Whatever touches it wakes it in the step itself, and then it is left awake. One that is awake and has stood quite still and unpushed for 25 steps is let go to
        // sleep; if it is woken again at once (something awake lies on it), it is left alone for longer each time.

        private sealed class Rest { public Rigidbody R; public bool Slept, Pushed, Put; public int Still, Left, Need = 25, Asleep, PushedAt = -1; public Vector3 P; public Quaternion Q; }
        private static readonly Dictionary<Rigidbody, Rest> _rest = new Dictionary<Rigidbody, Rest>(); private static AccessTools.FieldRef<ShipRigidbody, Rigidbody> _body; private static int _step;
        private static readonly List<Rest> _gone = new List<Rest>();
        public static long Slept, Woke; public static double SleepMs; private static readonly bool Trace = Environment.GetEnvironmentVariable("SDD_DRU_TRACE") == "1";

        private static void Aboard(Transform t)
        {
            Rigidbody r = t.GetComponentInParent<Rigidbody>(true); if (r == null) return; Rest x;
            // (before the first time: did it sleep? the game has not simulated yet in this step, and a capsule has not been moved)
            if (!_rest.TryGetValue(r, out x)) _rest[r] = x = new Rest { R = r, P = r.position, Q = r.rotation, Slept = r.IsSleeping() };
            x.Left = 100;
        }

        private static AccessTools.FieldRef<ShipRigidbody, Vector3> _before, _spinBefore; public static long Skipped;

        /// <summary>The game hands a ship's place and speed to its body each step, which wakes it. Not while it sleeps and is to stay just where it is. (Its weight and middle
        /// may be off by a hair meanwhile, as fuel is used: they are set when it wakes.)</summary>
        private static bool Same(ShipRigidbody __instance, ShipPhysicsCalculationProperties props)
        {
            if (_rest.Count == 0) return true; Rigidbody r = _body(__instance); Rest x;
            if (r == null || !_rest.TryGetValue(r, out x) || !x.Slept || r.isKinematic || !r.IsSleeping()) return true;
            if (props.PhysicsState.Velocity != Vector3.zero || (props.PhysicsState.Position - x.P).sqrMagnitude > 1e-6f || Mathf.Abs(Quaternion.Dot(props.PhysicsState.Rotation, x.Q)) < 0.9999999f) return true;
            float m = props.MassIncludingConnectedShips; if (Mathf.Abs(r.mass - m) > 0.005f * m || (r.centerOfMass - props.CenterOfMassIncludingConnectedShips).sqrMagnitude > 0.0025f) return true;
            _before(__instance) = Vector3.zero; _spinBefore(__instance) = Vector3.zero; Skipped++;
            return false;
        }

        private static bool Pushes(ShipRigidbody __instance, ShipPhysicsForcesResult forces)
        {
            if (_rest.Count == 0) return true; Rigidbody r = _body(__instance); Rest x;
            if (r == null || !_rest.TryGetValue(r, out x)) return true;
            x.Pushed = forces.ForceToAdd != Vector3.zero || forces.TorqueToAddInNewtonMeters != Vector3.zero || forces.TorqueToAddInDegreesSecond != Vector3.zero; x.PushedAt = _step;
            return x.Pushed || !x.Slept || !r.IsSleeping();        // (no push at all wakes it too)
        }

        // (no push worked out in this step: DedicatedServer leaves it out for a ship that rests)
        private static bool Quiet(Rest x) { return !(x.Pushed && x.PushedAt == _step) && x.R.linearVelocity == Vector3.zero && x.R.angularVelocity == Vector3.zero; }

        private static bool Near(Quaternion a, Quaternion b) { float x = a.x - b.x, y = a.y - b.y, z = a.z - b.z, w = a.w - b.w; return x * x + y * y + z * z + w * w < 1e-10f; }

        private static void Simulating()
        {
            if (Trace) foreach (Rest x in _rest.Values) if (x.R != null && x.Asleep % 250 == 1) Log.Msg("trace: " + x.R.name + " asleep " + x.Asleep + " steps, left " + x.Left);
            if (_rest.Count == 0) return;
            try
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                foreach (Rest x in _rest.Values)
                {
                    Rigidbody r = x.R; if (!x.Slept || r == null || r.isKinematic || r.IsSleeping()) continue;
                    // (its place may be off by a hair: the game puts it where its state says, and that went through other sums)
                    if (Quiet(x) && (r.position - x.P).sqrMagnitude < 1e-7f && Near(r.rotation, x.Q) && r.GetAccumulatedForce() == Vector3.zero && r.GetAccumulatedTorque() == Vector3.zero) { r.Sleep(); Slept++; }
                    else if (Trace) Log.Msg("trace: " + r.name + " stays awake: speed " + r.linearVelocity.ToString("E2") + " " + r.angularVelocity.ToString("E2") + ", pushed " + (x.Pushed && x.PushedAt == _step) + ", moved " + (r.position - x.P).magnitude.ToString("E2") + ", turned " + (1f - Mathf.Abs(Quaternion.Dot(r.rotation, x.Q))).ToString("E2") + ", force " + r.GetAccumulatedForce().ToString("E2") + " " + r.GetAccumulatedTorque().ToString("E2"));
                }
                SleepMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            }
            catch (Exception e) { Log.Once("quiet-sleep", "big ships asleep: " + e); }
        }

        private static void Simulated()
        {
            if (_rest.Count == 0) { _step++; return; }
            try
            {
                foreach (Rest x in _rest.Values)
                {
                    Rigidbody r = x.R; if (r == null || r.isKinematic) { _gone.Add(x); continue; }
                    bool asleep = r.IsSleeping(); if (Trace && x.Slept && !asleep) Log.Msg("trace: " + r.name + " woke in the step itself"); Vector3 p = r.position; Quaternion q = r.rotation; bool quiet = Quiet(x) && p == x.P && q == x.Q; x.P = p; x.Q = q;
                    if (asleep) { x.Slept = true; x.Still = 0; if (++x.Asleep > 100) { x.Need = 25; x.Put = false; } continue; }
                    if (x.Slept) { Woke++; if (x.Put) { x.Need = Math.Min(x.Need * 2, 3000); x.Put = false; } }        // (let go to sleep, and something woke it right away)
                    x.Slept = false; x.Asleep = 0; if (--x.Left < 0) { _gone.Add(x); continue; }
                    if (!quiet) { x.Still = 0; continue; }
                    if (++x.Still < x.Need) continue;
                    x.Still = 0; r.Sleep(); Slept++; x.Slept = x.Put = true;
                }
                if (_gone.Count > 0) { foreach (Rest x in _gone) _rest.Remove(x.R); _gone.Clear(); }
            }
            catch (Exception e) { _gone.Clear(); Log.Once("quiet-sleep", "big ships asleep: " + e); }
            _step++;
        }

        public static string Say() { return "big ships whose weight spread is kept while people walk aboard: " + _held.Count + " now, kept " + Kept + " times, worked out again " + Again + " times; capsules moved " + Moved + " times, left where they were " + Left + " times; put back to sleep " + Slept + " times (" + SleepMs.ToString("0") + " ms in all), left asleep in " + Skipped + " steps, woken by something " + Woke + " times, parts built or taken off " + Edits + " times"; }
    }
}
