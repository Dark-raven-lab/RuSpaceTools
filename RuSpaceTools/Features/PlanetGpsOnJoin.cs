using System;
using System.Collections.Generic;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;

namespace RuSpaceTools
{
    // Gives a joining player the !planet gps marks once their character is in the world (on the respawn screen the
    // client is not fully in yet; a new player has no identity at connect). Every join, so marks stay up to date.
    public static class PlanetGpsOnJoin
    {
        private static readonly TimeSpan WaitForCharacter = TimeSpan.FromMinutes(10);

        // by Steam id: when the player connected; touched on the game thread only
        private static readonly Dictionary<ulong, DateTime> pending = new Dictionary<ulong, DateTime>();
        private static readonly List<ulong> tmpDone = new List<ulong>();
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
            pending.Clear();
        }

        private static void OnPlayersChanged(bool added, MyPlayer.PlayerId playerId)
        {
            // serial 0 is the player's own character; bots and wildlife get other serials or no Steam id
            if (!added || playerId.SerialId != 0 || playerId.SteamId == 0 || !RuSpaceToolsPlugin.Config.PlanetGpsOnJoin)
                return;
            pending[playerId.SteamId] = DateTime.UtcNow;
        }

        // once a second from the plugin Update
        public static void Update()
        {
            if (pending.Count == 0)
                return;

            DateTime now = DateTime.UtcNow;
            foreach (KeyValuePair<ulong, DateTime> entry in pending)
            {
                MyPlayer.PlayerId id = new MyPlayer.PlayerId(entry.Key, 0);
                // gone (disconnected), waited too long (until the next join) or not a real player
                if (now - entry.Value > WaitForCharacter || !MySession.Static.Players.TryGetPlayerById(id, out MyPlayer player)
                    || player.IsBot || player.IsWildlifeAgent)
                {
                    tmpDone.Add(entry.Key);
                    continue;
                }
                if (player.Character == null || player.Character.MarkedForClose || player.Identity == null)
                    continue;

                tmpDone.Add(entry.Key);
                if (!RuSpaceToolsPlugin.Config.PlanetGpsOnJoin)
                    continue;
                try
                {
                    if (PlanetCommands.SyncPlanetGps(player.Identity.IdentityId, out int added, out int updated, out int removed)
                        && added + updated + removed > 0)
                        RuSpaceToolsPlugin.Log.Info($"planet gps on join: {player.DisplayName} ({entry.Key}) added {added}, updated {updated}, removed {removed}");
                }
                catch (Exception ex)
                {
                    RuSpaceToolsPlugin.Log.Error(ex, $"planet gps on join failed for {entry.Key}");
                }
            }

            foreach (ulong steamId in tmpDone)
                pending.Remove(steamId);
            tmpDone.Clear();
        }
    }
}
