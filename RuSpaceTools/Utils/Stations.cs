using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Sandbox.Game.World;
using VRage.Game.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // NPC economy stations: which factions own them and how the plugin names and colours their GPS marks and beacons.
    // One template for !eco gps, the discovery marks and the beacons, so the marks are recognised by all of them.
    internal static class Stations
    {
        // "[Type][TAG] " at the start: the plugin's station marks (also the old "[TAG][Type] " order)
        private static readonly Regex GpsNamePrefix = new Regex(@"^\[[^\]]+\]\[[^\]]+\] ");

        // NPC factions taking part in the economy: miners, traders, builders, military, pirates and modded types
        public static bool IsEconomyFaction(MyFaction faction)
        {
            string type = faction.FactionTypeString;
            return !string.IsNullOrEmpty(type) && type != "None" && type != "PlayerMade";
        }

        public static IEnumerable<MyFaction> EconomyFactions()
        {
            return MySession.Static.Factions.Select(pair => pair.Value).Where(IsEconomyFaction).OrderBy(f => f.Tag);
        }

        public static bool IsPirate(MyFaction faction)
        {
            return faction.FactionTypeString == "Pirate";
        }

        public static string TypeName(MyFaction faction)
        {
            switch (faction.FactionTypeString)
            {
                case "Miner": return "шахтёры";
                case "Trader": return "торговцы";
                case "Builder": return "строители";
                case "Military": return "военные";
                case "Pirate": return "пираты";
                default: return faction.FactionTypeString;
            }
        }

        // vanilla leaves the name empty when it runs out of names for a faction type
        public static string Name(IMyFactionStation station)
        {
            return string.IsNullOrEmpty(station.Name) ? station.Type.ToString() : station.Name;
        }

        // "[Builder][TAG] Westgate Armory"
        public static string GpsName(MyFaction faction, IMyFactionStation station)
        {
            return $"[{faction.FactionTypeString}][{faction.Tag}] {Name(station)}";
        }

        // "[Builder] Westgate Armory": the HUD adds the owner's faction tag to a beacon by itself
        public static string BeaconText(MyFaction faction, IMyFactionStation station)
        {
            return $"[{faction.FactionTypeString}] {Name(station)}";
        }

        // mark colour by faction type; miners keep the orange vanilla uses for station GPS
        public static Color GpsColor(MyFaction faction)
        {
            switch (faction.FactionTypeString)
            {
                case "Pirate": return new Color(230, 40, 40);
                case "Military": return new Color(40, 110, 255);
                case "Trader": return new Color(255, 210, 0);
                case "Miner": return new Color(255, 140, 0);
                case "Builder": return new Color(60, 200, 80);
                default: return new Color(170, 170, 170);
            }
        }

        // where the plugin puts a station's mark: whole meters, as vanilla datapads do
        public static Vector3D GpsCoords(IMyFactionStation station)
        {
            return Vector3D.Round(station.Position, 0);
        }

        // a mark at the station's spot, whatever its name and colour (rounded to whole meters, as GpsCoords)
        public static bool AtStation(IMyGps gps, Vector3D stationCoords)
        {
            return Vector3D.Round(gps.Coords, 0) == stationCoords;
        }

        public static bool IsStationGps(IMyGps gps)
        {
            return GpsNamePrefix.IsMatch(gps.Name ?? "");
        }

        public static bool SameSpot(Vector3D a, Vector3D b)
        {
            return Vector3D.DistanceSquared(a, b) < 1;
        }
    }
}
