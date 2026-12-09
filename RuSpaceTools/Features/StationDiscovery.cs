using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // A player who comes within the radius of an economy station gets its "[Type][TAG] Name" GPS mark, as !eco gps gives,
    // unless they already have any mark at the station's spot: its name and colour are the player's business.
    // The player's marks are looked at once per entry: a mark the player deleted comes back on the next visit, after
    // they have flown farther than radius + ExitMargin. Nothing is stored; after a restart a player near a station
    // counts as just arrived.
    public static class StationDiscovery
    {
        private const double ExitMargin = 500;

        // by Steam id: ids of the stations the player is within the radius of; touched on the game thread only
        private static readonly Dictionary<ulong, HashSet<long>> inside = new Dictionary<ulong, HashSet<long>>();
        private static readonly List<(MyFaction Faction, IMyFactionStation Station)> stations = new List<(MyFaction, IMyFactionStation)>();
        private static readonly HashSet<long> stationIds = new HashSet<long>();
        private static MyPlayerCollection players;

        public static void Start()
        {
            players = MySession.Static.Players;
            players.PlayersChanged += OnPlayersChanged;
        }

        public static void Stop()
        {
            if (players != null)
                players.PlayersChanged -= OnPlayersChanged;
            players = null;
            inside.Clear();
            stations.Clear();
            stationIds.Clear();
        }

        // a player who left is checked again on the next join
        private static void OnPlayersChanged(bool added, MyPlayer.PlayerId playerId)
        {
            if (!added && playerId.SerialId == 0)
                inside.Remove(playerId.SteamId);
        }

        // every 100 ticks from the plugin Update
        public static void Update()
        {
            ConfigFile config = RuSpaceToolsPlugin.Config;
            if (!config.StationDiscovery || config.StationDiscoveryRadius <= 0)
            {
                inside.Clear();
                return;
            }

            stations.Clear();
            stationIds.Clear();
            foreach (MyFaction faction in Stations.EconomyFactions())
            {
                if (!config.StationDiscoveryPirates && Stations.IsPirate(faction))
                    continue;
                foreach (IMyFactionStation station in faction.Stations)
                {
                    stations.Add((faction, station));
                    stationIds.Add(station.Id);
                }
            }
            // stations no longer checked (pirates switched off, removed) leave the lists, so switching back on
            // counts a player standing there as just arrived
            foreach (HashSet<long> near in inside.Values)
                near.RemoveWhere(id => !stationIds.Contains(id));
            if (stations.Count == 0)
                return;

            double enter = config.StationDiscoveryRadius * config.StationDiscoveryRadius;
            double exit = (config.StationDiscoveryRadius + ExitMargin) * (config.StationDiscoveryRadius + ExitMargin);
            foreach (MyPlayer player in MySession.Static.Players.GetOnlinePlayers())
            {
                // bots and wildlife have no Steam id or another serial; a player without a character is not checked at all
                if (player.Id.SerialId != 0 || player.Id.SteamId == 0 || player.IsBot || player.IsWildlifeAgent || player.Identity == null)
                    continue;
                var character = player.Character;
                if (character == null || character.MarkedForClose || character.IsDead)
                    continue;

                // in a cockpit the character moves with the ship
                Vector3D position = character.PositionComp.GetPosition();
                if (!inside.TryGetValue(player.Id.SteamId, out HashSet<long> near))
                    inside[player.Id.SteamId] = near = new HashSet<long>();

                foreach ((MyFaction faction, IMyFactionStation station) in stations)
                {
                    double distance = Vector3D.DistanceSquared(position, station.Position);
                    if (near.Contains(station.Id))
                    {
                        if (distance > exit)
                            near.Remove(station.Id);
                    }
                    else if (distance <= enter)
                    {
                        near.Add(station.Id);
                        try
                        {
                            CheckMark(player, faction, station);
                        }
                        catch (Exception ex)
                        {
                            RuSpaceToolsPlugin.Log.Error(ex, $"station discovery failed for {player.DisplayName} ({player.Id.SteamId}), station {station.Id}");
                        }
                    }
                }
            }
        }

        // Adds the station's mark unless the player has any mark at its spot (ours, a datapad's, a contract's, their own).
        private static void CheckMark(MyPlayer player, MyFaction faction, IMyFactionStation station)
        {
            long identityId = player.Identity.IdentityId;
            Vector3D coords = Stations.GpsCoords(station);
            if (MyAPIGateway.Session.GPS.GetGpsList(identityId).Any(g => Stations.AtStation(g, coords)))
                return;

            string name = Stations.GpsName(faction, station);
            Color color = Stations.GpsColor(faction);
            IMyGps gps = MyAPIGateway.Session.GPS.Create(name, "", coords, true);
            gps.GPSColor = color;
            MyAPIGateway.Session.GPS.AddGps(identityId, gps);
            RuSpaceToolsPlugin.Log.Info($"station discovery: {player.DisplayName} ({player.Id.SteamId}) -> {name}: added");
            if (RuSpaceToolsPlugin.Config.StationDiscoveryChat)
                Players.SendChat(identityId, RuSpaceToolsPlugin.Config.EconName,
                    $"Обнаружена станция ({Stations.TypeName(faction)}): {name}. GPS-метка добавлена.", color);
        }
    }
}
