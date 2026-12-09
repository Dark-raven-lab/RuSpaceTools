using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // Beacons and antennas of economy stations show "[Type] Name" on the HUD (the block's HUD text; the block name
    // stays; the HUD adds the faction tag itself).
    // The game respawns a station's grid whenever its 20 km cell is generated again, so every new grid of a station is
    // labeled once; the HUD text is synced to clients by the game.
    public static class StationBeacons
    {
        // station id -> the grid of it whose beacons are labeled; touched on the game thread only
        private static readonly Dictionary<long, long> labeled = new Dictionary<long, long>();
        private static readonly List<long> tmpGone = new List<long>();

        public static void Stop()
        {
            labeled.Clear();
        }

        // every 100 ticks from the plugin Update
        public static void Update()
        {
            bool on = RuSpaceToolsPlugin.Config.StationBeaconType;
            if (!on && labeled.Count == 0)
                return;

            var current = new HashSet<long>();
            foreach (MyFaction faction in Stations.EconomyFactions())
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    current.Add(station.Id);
                    long gridId = station.StationEntityId;
                    bool done = labeled.TryGetValue(station.Id, out long labeledGrid);
                    if (!on)
                    {
                        if (done)
                        {
                            Label(labeledGrid, faction, station, false);
                            labeled.Remove(station.Id);
                        }
                        continue;
                    }
                    if (gridId == 0)
                    {
                        labeled.Remove(station.Id);
                        continue;
                    }
                    if (done && labeledGrid == gridId)
                        continue;
                    // a spawn in progress or a closing grid: try again next time
                    if (Label(gridId, faction, station, true))
                        labeled[station.Id] = gridId;
                }
            }

            // stations removed by admins
            foreach (long stationId in labeled.Keys)
                if (!current.Contains(stationId))
                    tmpGone.Add(stationId);
            foreach (long stationId in tmpGone)
                labeled.Remove(stationId);
            tmpGone.Clear();
        }

        // Sets (or, with set false, clears our own) HUD text on the grid's beacons and antennas; false if the grid is not there.
        private static bool Label(long gridId, MyFaction faction, IMyFactionStation station, bool set)
        {
            if (!MyEntities.TryGetEntityById(gridId, out MyCubeGrid grid) || grid.MarkedForClose || grid.Closed)
                return false;
            string text = Stations.BeaconText(faction, station);
            int beacons = 0, antennas = 0;
            try
            {
                foreach (MyBeacon beacon in grid.GetFatBlocks<MyBeacon>())
                {
                    var hud = (Sandbox.ModAPI.Ingame.IMyBeacon)beacon;
                    string current = hud.HudText;
                    if (Apply(ref current, text, set))
                    {
                        hud.HudText = current;
                        beacons++;
                    }
                }
                foreach (MyRadioAntenna antenna in grid.GetFatBlocks<MyRadioAntenna>())
                {
                    var hud = (Sandbox.ModAPI.Ingame.IMyRadioAntenna)antenna;
                    string current = hud.HudText;
                    if (Apply(ref current, text, set))
                    {
                        hud.HudText = current;
                        antennas++;
                    }
                }
            }
            catch (Exception ex)
            {
                RuSpaceToolsPlugin.Log.Error(ex, $"station beacons: {text} (grid {gridId}) failed");
                return true;
            }
            RuSpaceToolsPlugin.Log.Info($"station beacons: {text} (grid {gridId}): {(set ? "labeled" : "cleared")} beacons {beacons}, antennas {antennas}");
            return true;
        }

        // the new HUD text: ours when setting; empty when clearing, only where it is still ours
        private static bool Apply(ref string current, string text, bool set)
        {
            if (set)
                current = text;
            else if (current == text)
                current = "";
            else
                return false;
            return true;
        }
    }
}
