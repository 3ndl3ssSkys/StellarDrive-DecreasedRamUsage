using System;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(DecreasedRamUsage.DecreasedRamUsageMod), "Decreased Ram Usage", "1.2.2", "EndlessSkys")]
[assembly: MelonGame("CuriousOwlGames", "StellarDrive")]

namespace DecreasedRamUsage
{
    /// <summary>
    /// Decreased Ram Usage - big ships take a fraction of the memory, in single player, in a joined game and on a dedicated server.
    /// Nothing a ship is or does changes and nothing is sent or saved differently, so one side can have it without the other.
    /// Both sides (a server and each player's game):
    ///   SmallRoomGrid  - a ship's air and rooms (SmallRooms.cs, RoomGrid.cs)
    ///   SmallVoxelGrid - which hull part is where (SmallVoxels.cs)
    ///   FastObjectSearch - other mods' searches through every object (FastSearch.cs)
    /// The server's side (also the server inside a single player game):
    ///   QuietBigShips - people walking about in a big ship (QuietShips.cs)
    ///   FreeFlight - a big ship flying with nothing near it (FreeFlight.cs)
    /// The player's side (a server draws nothing, there these do nothing):
    ///   FreeCableMeshes - meshes of cables that are gone (CableMeshes.cs)
    ///   OneCopyOfMergedMeshes - Performance+'s merged part meshes (MergedMeshes.cs)
    ///   FastPartLabels - the small texts on parts (FastLabels.cs, FastMasks.cs)
    ///   RestUnseenParts - holograms and tank windows out of view, sticks and gyroscopes standing still (OutOfSight.cs)
    ///   HideUnseenLabels - labels out of view (OutOfSight.cs)
    ///   StillShip - the outside of the big ship you are aboard, while it flies (StillShip.cs)
    ///   StillPicture - the same ship drawn around itself, while it flies (StillPicture.cs; needs StillShip)
    /// Each has its own switch in [DecreasedRamUsage], read when the game starts. Off: the game's own code.
    /// </summary>
    public class DecreasedRamUsageMod : MelonMod
    {
        public static MelonPreferences_Entry<bool> SmallRoomGrid, SmallVoxelGrid, FreeCableMeshes, OneCopyOfMergedMeshes, FastObjectSearch, FastPartLabels, QuietBigShips, RestUnseenParts, HideUnseenLabels, FreeFlightOn, StillShipOn, StillPictureOn, TestCommands;

        public override void OnInitializeMelon()
        {
            Log.To = LoggerInstance;
            MelonPreferences_Category c = MelonPreferences.CreateCategory("DecreasedRamUsage");
            SmallRoomGrid = c.CreateEntry("SmallRoomGrid", true, description: "Keep each ship's rooms and air in plain numbers instead of a few million little objects (a 100 m ship: about 40 MB instead of 3,800 MB, once on the server and once more in each player's game). The rooms, their air and the saves are the same.");
            SmallVoxelGrid = c.CreateEntry("SmallVoxelGrid", true, description: "Only keep the parts of a ship's hull map that have hull in them (a 100 m ship: about 25 MB instead of 120 MB, on the server and in each player's game).");
            FreeCableMeshes = c.CreateEntry("FreeCableMeshes", true, description: "When a cable is unplugged or its ship goes out of sight, free what drew it. The game keeps that until you leave the world, and makes it again each time the ship comes back.");
            OneCopyOfMergedMeshes = c.CreateEntry("OneCopyOfMergedMeshes", true, description: "With Performance+: keep the meshes it merges small ship pieces into only on the graphics card, not a second time in RAM (a ship with 8,000 machine parts: about 475 MB). Nothing looks different.");
            FastObjectSearch = c.CreateEntry("FastObjectSearch", true, description: "A few mods search through every object in the game, again and again (Demo Unlock All each frame). With a very big ship near, that takes almost half of the time; this answers those searches from a list it keeps. The answers are the same.");
            FastPartLabels = c.CreateEntry("FastPartLabels", true, description: "The thousands of small texts on a ship's parts are checked in turns instead of all in every frame, and turned only when they have to be. They look the same.");
            QuietBigShips = c.CreateEntry("QuietBigShips", true, description: "While people only walk about inside a big ship, how its weight is spread is not worked out again each step (the game does that from every collider, and it wakes the whole ship up). It is when the ship itself changes.");
            RestUnseenParts = c.CreateEntry("RestUnseenParts", true, description: "Player's side: holograms and tank windows you can't see, flight sticks and gyroscopes that stand still, and chess tables you are not near, are not worked on in every frame. They are right again before you see them.");
            HideUnseenLabels = c.CreateEntry("HideUnseenLabels", true, description: "Player's side: the small labels and screens on parts (and GameTweaks' signs) that have been out of your view for a few seconds are switched off, and on again before they come into view.");
            FreeFlightOn = c.CreateEntry("FreeFlight", true, description: "A very big ship flying with nothing near it is moved without its tens of thousands of colliders (there is nothing to hit): no 350 ms stop when it sets off, and turning it costs next to nothing instead of 40-70 ms a step. With another ship, a player outside or ground near, it has all of them again.");
            StillShipOn = c.CreateEntry("StillShip", true, description: "Player's side: while you are aboard a very big ship that flies, your game no longer moves all the colliders of its outside along in each step. What you aim at and use aboard is the same. Not with a tool in hand or anything else near.");
            StillPictureOn = c.CreateEntry("StillPicture", true, description: "Player's side: while you are aboard a very big ship that flies, your game draws everything around the ship instead of moving the whole ship through the picture in every frame. It looks the same and other players notice nothing. Goes by StillShip.");
            TestCommands = c.CreateEntry("TestCommands", false, description: "For testing: reads UserData\\DecreasedRamUsage\\commands.txt every second (report, census, gc).");
            HarmonyLib.Harmony h = HarmonyInstance;
            int on = Try("SmallRoomGrid", SmallRoomGrid.Value, () => SmallRooms.Init(h)) + Try("SmallVoxelGrid", SmallVoxelGrid.Value, () => SmallVoxels.Init(h)) + Try("FreeCableMeshes", FreeCableMeshes.Value, () => CableMeshes.Init(h));
            Try("QuietBigShips", QuietBigShips.Value, () => QuietShips.Init(h));
            Try("big turns", true, () => BigTurns.Init(h));
            if (Try("FreeFlight", FreeFlightOn.Value, () => FreeFlight.Init(h)) == 1) _free = true;
            if (TestCommands.Value) try { Layers.Init(h); } catch (Exception e) { LoggerInstance.Warning("layers: " + e.Message); }
            LoggerInstance.Msg("ready - " + on + " of 3 memory savings on ([DecreasedRamUsage] in MelonPreferences.cfg)");
        }

        // (Performance+ is loaded after this mod)
        public override void OnLateInitializeMelon()
        {
            if (_free) try { FreeFlight.InitMods(HarmonyInstance); } catch (Exception e) { FreeFlight.On = false; LoggerInstance.Warning("  FreeFlight: off: " + e.Message); }
            if (!FastObjectSearch.Value) LoggerInstance.Msg("  FastObjectSearch: off (settings)");
            else try { int n = FastSearch.Init(HarmonyInstance); LoggerInstance.Msg("  FastObjectSearch: " + (n > 0 ? "on (" + n + " repeated searches of other mods)" : "nothing to do")); }
            catch (Exception e) { LoggerInstance.Warning("  FastObjectSearch could not be set up, the mods search as before: " + e.Message); }
            if (TestCommands.Value) try { Layers.InitMods(HarmonyInstance); } catch (Exception e) { LoggerInstance.Warning("hitches: " + e.Message); }
            if (!FastPartLabels.Value || Application.isBatchMode) LoggerInstance.Msg("  FastPartLabels: " + (FastPartLabels.Value ? "not needed (a server draws nothing)" : "off (settings)"));
            else
            {
                try { FastTexts.Init(HarmonyInstance); FastMasks.Init(HarmonyInstance); FastLabels.Init(HarmonyInstance); _labels = true; LoggerInstance.Msg("  FastPartLabels: on"); }
                catch (Exception e) { LoggerInstance.Warning("  FastPartLabels could not be set up, the game's own way stays: " + e.Message); }
            }
            if (Application.isBatchMode) LoggerInstance.Msg("  RestUnseenParts, HideUnseenLabels, StillShip, StillPicture: not needed (a server draws nothing)");
            else
            {
                if (RestUnseenParts.Value) Side("RestUnseenParts", () => { Resting.Init(HarmonyInstance); ChessTables.Init(HarmonyInstance); SeatSpeeds.Init(HarmonyInstance); }); else LoggerInstance.Msg("  RestUnseenParts: off (settings)");
                if (!StillShipOn.Value) LoggerInstance.Msg("  StillShip, StillPicture: off (settings)");
                else if (Side("StillShip", () => StillShip.Init(HarmonyInstance))) { if (StillPictureOn.Value) Side("StillPicture", () => StillPicture.Init(HarmonyInstance)); else LoggerInstance.Msg("  StillPicture: off (settings)"); }
                if (!HideUnseenLabels.Value) LoggerInstance.Msg("  HideUnseenLabels: off (settings)");
                if (RestUnseenParts.Value || HideUnseenLabels.Value) _sight = Side("parts out of view", () => OutOfSight.Init(HarmonyInstance, RestUnseenParts.Value, HideUnseenLabels.Value));
            }
            if (!OneCopyOfMergedMeshes.Value) { LoggerInstance.Msg("  OneCopyOfMergedMeshes: off (settings)"); return; }
            if (Application.isBatchMode) return;        // (a server draws nothing)
            try { LoggerInstance.Msg("  OneCopyOfMergedMeshes: " + (MergedMeshes.Init(HarmonyInstance) ? "on" : "nothing to do (no Performance+)")); }
            catch (Exception e) { LoggerInstance.Warning("  OneCopyOfMergedMeshes could not be set up, Performance+ keeps both copies: " + e.Message); }
        }

        private int Try(string what, bool want, Action a)
        {
            if (!want) { LoggerInstance.Msg("  " + what + ": off (settings)"); return 0; }
            try { a(); LoggerInstance.Msg("  " + what + ": on"); return 1; }
            catch (Exception e) { LoggerInstance.Error("  " + what + " could not be set up, the game's own way stays: " + e); return 0; }
        }

        private bool Side(string what, Action a)
        {
            try { a(); LoggerInstance.Msg("  " + what + ": on"); return true; }
            catch (Exception e) { LoggerInstance.Warning("  " + what + " could not be set up, the game's own way stays: " + e.Message); return false; }
        }

        public override void OnLateUpdate() { if (_sight) try { OutOfSight.LateUpdate(); } catch (Exception e) { _sight = false; OutOfSight.GiveUp(); LoggerInstance.Warning("parts out of view: an error, everything is worked on again as in the base game until the next start: " + e); } }

        private float _next; private bool _labels, _sight, _free;
        public override void OnUpdate()
        {
            if (_labels) try { FastLabels.Update(); } catch (Exception e) { Log.Once("labels", "labels: " + e); }
            if (!TestCommands.Value || Time.realtimeSinceStartup < _next) return;
            _next = Time.realtimeSinceStartup + 1f;
            try { Report.Commands(); } catch (Exception e) { Log.Once("commands", "test commands: " + e); }
        }
    }

    internal static class Log
    {
        public static MelonLogger.Instance To;
        private static readonly System.Collections.Generic.HashSet<string> _said = new System.Collections.Generic.HashSet<string>();
        public static void Msg(string s) { if (To != null) To.Msg(s); }
        public static void Once(string key, string s) { if (_said.Add(key) && To != null) To.Warning(s); }
    }
}
