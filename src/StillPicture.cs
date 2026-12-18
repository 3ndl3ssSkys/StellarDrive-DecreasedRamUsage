// Aboard a very big ship that flies: how it is drawn (the player's side).
//
// Base game: everything is drawn around a point that floats along in the ship's orbit, and the ship flies and turns about in that: each frame all of it (100,000 and more objects,
// thousands of small screens and labels) has a new place, and Unity works out all of them anew: 20-25 ms a frame on a 100 m ship, so 20 frames a second became 13.
//
// Here, while you are aboard and the ship moves, it is drawn around the ship itself: the ship stands still in the picture, and planets, stars, light, other ships and players are
// put around it, as the game does it on a planet's turning surface. What you see is the same. Nothing is sent or kept differently, other players notice nothing, and the ship's
// real place is untouched: this is only about where this game draws from.
// The game asks one thing for all its places (Transpose, "where is that, seen from there"): a space of its own for the ship is answered for here. What it takes as it is, without
// asking, is seen to one by one below: the pilot's horizon and speed arrow, where other players look, where you aim, and chess pieces that lean when the ship speeds up.
// On with StillShip.cs and under its rules (aboard, nothing in hand, nothing near), and only while the ship moves; not in a warp or on the ground.
using System;
using System.Reflection;
using Core.Values;
using HarmonyLib;
using Managers.Client;
using Players;
using Players.Interface.Model;
using Players.Services;
using Players.Utils;
using Ships;
using Ships.Interface.Model.State;
using Ships.Parts.Common.Hud;
using Ships.Parts.Common.Services;
using Ships.Services;
using UnityEngine;
using WorldTracking.Interface.Model;
using WorldTracking.Interface.Model.Spaces;
using WorldTracking.Interface.Model.Spaces.Common;
using WorldTracking.Interface.Services;
using WorldTracking.Interface.Values;
using WorldTracking.Services;

namespace DecreasedRamUsage
{
    internal static class StillPicture
    {
        /// <summary>The space the ship stands still in, at its middle and turned with it.</summary>
        private sealed class Aboard : ISpace { public override string ToString() { return "aboard ship " + (_ship != null ? _ship.Id.ToString() : "-"); } }

        private static readonly Aboard _here = new Aboard();
        private static TrackedShipClient _ship; private static ShipPhysicsState _p; private static Quaternion _back = Quaternion.identity; private static int _done = -1; private static float _moved;
        public static bool On = true; public static long Frames; public static int Begun, Ended;
        public static bool Now { get { return _ship != null; } }

        private static Func<Transpose, ISpace, ISpace, double, TransformOperation> _op; private static Func<Transpose, ISpace, ISpace, Vector3Double, double, Vector3Double> _gain;
        private static AccessTools.FieldRef<Transpose, ISpacesProvider> _spaces; private static Action<TrackedPlayerOtherClient, Vector3> _look;

        public static void Init(HarmonyLib.Harmony h)
        {
            MethodInfo op = AccessTools.Method(typeof(Transpose), "ToTransformOperation", new[] { typeof(ISpace), typeof(ISpace), typeof(double) }), gain = AccessTools.Method(typeof(Transpose), "CalculateVelocityGain"), precise = AccessTools.Method(typeof(Transpose), "ToPreciseWorldPos", new[] { typeof(ISpace) });
            if (op == null || gain == null || precise == null) throw new Exception("the game works places out another way");
            _op = AccessTools.MethodDelegate<Func<Transpose, ISpace, ISpace, double, TransformOperation>>(op); _gain = AccessTools.MethodDelegate<Func<Transpose, ISpace, ISpace, Vector3Double, double, Vector3Double>>(gain);
            _spaces = AccessTools.FieldRefAccess<Transpose, ISpacesProvider>("Spaces"); _look = AccessTools.MethodDelegate<Action<TrackedPlayerOtherClient, Vector3>>(Need(typeof(TrackedPlayerOtherClient), "set_VisualLookDirection"));
            h.Patch(op, prefix: Mine(nameof(Op))); h.Patch(gain, prefix: Mine(nameof(Gain))); h.Patch(precise, prefix: Mine(nameof(Precise)));
            h.Patch(Need(typeof(ClientVisualsUpdater), "UpdateLocalVisualSpace"), postfix: Mine(nameof(Decide)));
            h.Patch(Need(typeof(TrackedShipClient), "UpdateVisuals"), prefix: Mine(nameof(Once))); h.Patch(Need(typeof(TrackedShipClient), "UpdateParentTransform"), prefix: Mine(nameof(Stand))); h.Patch(Need(typeof(TrackedShipClient), "UnloadVisuals"), prefix: Mine(nameof(Unloading)));
            h.Patch(Need(typeof(TrackedShipClient), "get_VisualRotation"), postfix: Mine(nameof(Turned))); h.Patch(Need(typeof(TrackedShipClient), "GetVisualPos"), postfix: Mine(nameof(Placed)));
            h.Patch(Need(typeof(ShipHorizonCalculator), "CalculateHorizon"), prefix: Mine(nameof(Horizon))); h.Patch(Need(typeof(ShipVelocityProvider), "GetVisualVelocityRelativeTo"), postfix: Mine(nameof(Velocity)));
            h.Patch(Need(typeof(TrackedPlayerOtherClient), "UpdateLookDirection"), postfix: Mine(nameof(Looks))); h.Patch(Need(typeof(PlayerEffectiveTransformCalculator), "CalculateRoaming"), postfix: Mine(nameof(Roaming)));
            Type chess = AccessTools.TypeByName("Chess.ChessTableVisual"); if (chess != null) Chess(h, chess);
        }
        private static MethodInfo Need(Type t, string m) { MethodInfo i = AccessTools.Method(t, m); if (i == null) throw new Exception(t.Name + "." + m + " isn't there"); return i; }
        private static HarmonyMethod Mine(string n) { return new HarmonyMethod(typeof(StillPicture).GetMethod(n, BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First }; }
        private static T S<T>() where T : class { return Core.Services.ServiceLocator.GetService<T>(); }

        // ---- each frame, when the game has picked what to draw around, and before it puts anything in its place

        private static void Decide()
        {
            try
            {
                TrackedShipClient s = On ? StillShip.Ship : null; ISpace sp = ClientOrigin.LocalVisualSpace;
                if (s != null && (!s.IsVisualLoaded || !(sp is OrbitSpace || sp is TrajectorySpace || sp is PlanetRingSpace) || Outside())) s = null;
                if (s != null)
                {
                    ShipPhysicsState st = s.State.PhysicsState; float now = Time.realtimeSinceStartup;
                    if (_last.SpaceId != st.SpaceId || (st.Position - _last.Position).sqrMagnitude > 1e-6f || Apart(st.Rotation, _last.Rotation) > 0.002f) { if (now - _seen < 0.5f) _moved = now; _last = st; _seen = now; }
                    if (now - _moved > 5f) s = null;        // (it stands still anyway)
                }
                if (s != _ship) { if (_ship != null) Ended++; if (s != null) Begun++; _ship = null; _has = false; }
                if (s == null) return;
                // the ship's picture for this frame, before everything else is put around it (the game takes its turn later in the frame: that one is left out then)
                s.UpdateVisuals(); _done = Time.frameCount; ShipPhysicsState p = s.VisualPhysicsState; ISpace of;
                if (!S<ISpacesClientProvider>().TryGetSpace(p.SpaceId, out of) || of is ShipRelativeSpace || of is WarpSpace || of is PlanetSurfaceSpace) { _ship = null; return; }
                _p = p; _back = Quaternion.Inverse(p.Rotation); _ship = s; ClientOrigin.LocalVisualSpace = _here; Frames++; Feel();
            }
            catch (Exception e) { _ship = null; On = false; Log.Once("stillpicture", "the still picture aboard big ships: an error, drawn as in the base game until the next start: " + e); }
        }
        private static ShipPhysicsState _last; private static float _seen;
        // (degrees; Unity's own Angle and ToAngleAxis say nothing at all for less than 0.16)
        private static float Apart(Quaternion a, Quaternion b) { Quaternion d = a * Quaternion.Inverse(b); return 2f * Mathf.Rad2Deg * Mathf.Asin(Mathf.Min(1f, Mathf.Sqrt(d.x * d.x + d.y * d.y + d.z * d.z))); }

        // (what a player outside aims at is worked out from where they are drawn)
        private static bool Outside() { foreach (TrackedPlayerOtherClient o in S<PlayersClientTracker>().OtherPlayers) if (o.IsPhysicsLoaded) return true; return false; }

        private static bool Once(TrackedShipClient __instance) { return !(_done == Time.frameCount && __instance == _ship); }

        private static bool Stand(TrackedShipClient __instance)
        {
            if (__instance != _ship || ClientOrigin.LocalVisualSpace != _here) return true;
            Transform t = __instance.VisualObject.transform; if (t.position != Vector3.zero || t.rotation != Quaternion.identity) t.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            return false;
        }

        private static void Unloading(TrackedShipClient __instance) { if (__instance == _ship) { _ship = null; Ended++; } }

        // ---- "where is that, seen from there"

        private static TransformOperation ToOrbit() { return TransformOperation.Translate(_p.Position) * TransformOperation.Rotate(_p.Rotation); }
        private static bool Own(ISpace s) { return s is ShipRelativeSpace && _ship != null && ((ShipRelativeSpace)s).ShipId == _ship.Id; }

        private static bool Op(Transpose __instance, ISpace originSpace, ISpace targetSpace, double atWorldTime, ref TransformOperation __result)
        {
            bool from = ReferenceEquals(originSpace, _here), to = ReferenceEquals(targetSpace, _here); if (!from && !to) return true;
            if (from == to || Own(from ? targetSpace : originSpace)) { __result = TransformOperation.Identity; return false; }
            ISpace other = from ? targetSpace : originSpace; if (other is ShipRelativeSpace) return true;        // (the game goes by that ship's own space, and asks again)
            ISpace orbit = _spaces(__instance).GetSpace(_p.SpaceId);
            if (from) __result = _op(__instance, orbit, other, atWorldTime) * ToOrbit();
            else __result = TransformOperation.Rotate(QuaternionDouble.Inverse((QuaternionDouble)_p.Rotation)) * TransformOperation.Translate(-(Vector3Double)_p.Position) * _op(__instance, other, orbit, atWorldTime);
            return false;
        }

        // (speeds are the ones seen from the ship's orbit, as in the base game, only turned with it)
        private static bool Gain(Transpose __instance, ISpace originSpace, ISpace targetSpace, Vector3Double originPos, double atWorldTime, ref Vector3Double __result)
        {
            bool from = ReferenceEquals(originSpace, _here), to = ReferenceEquals(targetSpace, _here); if (!from && !to) return true;
            if (from == to || Own(from ? targetSpace : originSpace)) { __result = Vector3Double.Zero; return false; }
            ISpace other = from ? targetSpace : originSpace; if (other is ShipRelativeSpace) return true;
            ISpace orbit = _spaces(__instance).GetSpace(_p.SpaceId);
            if (from) __result = _gain(__instance, orbit, other, (QuaternionDouble)_p.Rotation * originPos + (Vector3Double)_p.Position, atWorldTime);
            else __result = QuaternionDouble.Inverse((QuaternionDouble)_p.Rotation) * _gain(__instance, other, orbit, originPos, atWorldTime);
            return false;
        }

        private static bool Precise(Transpose __instance, ISpace originSpace, ref PreciseWorldPosition __result)
        {
            if (!ReferenceEquals(originSpace, _here)) return true;
            PreciseWorldPosition w = __instance.ToPreciseWorldPos(_spaces(__instance).GetSpace(_p.SpaceId));
            w.positionWithinSystemCell += __instance.Position(_here, new FixedWorldSpace { Position = w }, Vector3.zero); w.UpdateCells(); __result = w; return false;
        }

        // ---- what the game takes as it is

        private static void Turned(TrackedShipClient __instance, ref Quaternion __result) { if (__instance == _ship && ClientOrigin.LocalVisualSpace == _here) __result = Quaternion.identity; }
        private static void Placed(TrackedShipClient __instance, ref Vector3 __result) { if (__instance == _ship && ClientOrigin.LocalVisualSpace == _here) __result = Vector3.zero; }
        private static void Horizon(ref Vector3 localUp) { if (_ship != null) localUp = _back * localUp; }
        private static void Velocity(ref Vector3 __result) { if (_ship != null) __result = _back * __result; }
        private static void Looks(TrackedPlayerOtherClient __instance) { if (_ship != null && __instance.State.IsUsingPhysics) _look(__instance, _back * __instance.VisualLookDirection); }
        private static void Roaming(ref ValueTuple<Vector3, Quaternion> __result) { if (_ship != null) __result.Item2 = _back * __result.Item2; }

        /// <summary>Which way the player looks, in the ship's own directions (StillShip turns it on to where the ship's outside is).</summary>
        public static Quaternion Turn { get { return _ship != null ? _ship.State.PhysicsState.Rotation : Quaternion.identity; } }
        public static bool Eyes(Quaternion ship, ref Vector3 direction) { if (_ship == null) return false; direction = ship * direction; return true; }

        // ---- chess pieces lean and fall when the ship speeds up or turns: the Chess mod sees that by how its table moves in the picture

        private static bool _has; private static Vector3 _acc, _turnAcc, _w; private static AccessTools.FieldRef<object, Vector3> _plane; private static AccessTools.FieldRef<object, float> _press;

        private static void Chess(HarmonyLib.Harmony h, Type t)
        {
            try
            {
                _plane = AccessTools.FieldRefAccess<Vector3>(t, "PlaneForce"); _press = AccessTools.FieldRefAccess<float>(t, "Press"); if (AccessTools.Method(t, "SenseMotion") == null) return;
                h.Patch(AccessTools.Method(t, "SenseMotion"), postfix: new HarmonyMethod(typeof(StillPicture).GetMethod(nameof(Felt), BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First });
            }
            catch (Exception e) { Log.Once("stillpicture-chess", "chess tables don't feel the ship while it is drawn still: " + e.Message); }
        }

        // (how fast its speed and its turning change, as the ship's states say, over a quarter of a second: from one frame to the next that is mostly unevenness)
        private struct At { public float T; public Vector3 V; public Quaternion Q; }
        private static readonly System.Collections.Generic.Queue<At> _ats = new System.Collections.Generic.Queue<At>(); private static uint _of; private static Vector3 _wBefore; private static float _wAt;
        private static void Feel()
        {
            float now = Time.time; if (Time.deltaTime <= 0f) return; if (!_has || _of != _p.SpaceId) { _ats.Clear(); if (!_has) _acc = _turnAcc = _w = Vector3.zero; _of = _p.SpaceId; _wAt = 0f; }
            _ats.Enqueue(new At { T = now, V = _p.Velocity, Q = _p.Rotation }); while (_ats.Count > 2 && now - _ats.Peek().T > 0.25f) _ats.Dequeue(); _has = true;
            At a = _ats.Peek(); float dt = now - a.T; if (dt < 0.1f) return;
            Quaternion d = _p.Rotation * Quaternion.Inverse(a.Q); if (d.w < 0f) d = new Quaternion(-d.x, -d.y, -d.z, -d.w); _w = new Vector3(d.x, d.y, d.z) * (2f / dt);        // (a quarter of a second of turning is a small angle)
            Vector3 acc = (_p.Velocity - a.V) / dt; _acc = acc.sqrMagnitude > 900f ? Vector3.zero : acc;        // (put somewhere else)
            if (_wAt == 0f) { _wBefore = _w; _wAt = now; } else if (now - _wAt >= 0.25f) { Vector3 wa = (_w - _wBefore) / (now - _wAt); _turnAcc = wa.sqrMagnitude < 1e-4f ? Vector3.zero : wa; _wBefore = _w; _wAt = now; }
        }

        private static void Felt(MonoBehaviour __instance)
        {
            if (_ship == null || !_has || !__instance.transform.IsChildOf(_ship.VisualObject.transform)) return; Vector3 r = _p.Rotation * __instance.transform.position, a = _acc + Vector3.Cross(_turnAcc, r) + Vector3.Cross(_w, Vector3.Cross(_w, r));
            if (a.sqrMagnitude < 4e-4f) return; Vector3 f = __instance.transform.InverseTransformDirection(_back * -a); _plane(__instance) += new Vector3(f.x, 0f, f.z); _press(__instance) -= f.y;
        }

        public static string Say() { return "big ships drawn standing still while flying: " + (_ship != null ? "now" : "not now") + ", " + Frames + " frames, begun " + Begun + " times, ended " + Ended + " times"; }
    }
}
