using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NLog;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // Ported from the HackNoise mod. Reveals the rough area where somebody captured a structure: when a grid's
    // owner changes in a "capture" way, online players within the broadcast radius get a temporary GPS marker at
    // a random point near the grid (never on the grid itself). With the broadcast to players off, only online
    // admins get the markers, at any distance, with the capture details in the description.
    //
    // A grid's owner is not stored anywhere, the game derives it (MyCubeGridOwnershipManager):
    //   BigOwners   = owners with the most FUNCTIONAL blocks (owner 0 never counts);
    //   SmallOwners = everyone owning at least one block, functional or not.
    // IMyCubeGrid.OnBlockOwnershipChanged fires after that recalculation (once per frame per grid, also on
    // functional changes and block removal). There is no block/attacker info in it, and it can run on a worker
    // thread (RecalculateOwnersThreadSafe recalculates inline while MyEntities.IsAsyncUpdateInProgress), so the
    // handler only queues the grid id and the actual comparison happens in Update on the game thread.
    //
    // Captures (each switchable in the config):
    //   NPC -> player : a non-NPC player ends up in BigOwners with no NPC left there (welded/claimed).
    //   NPC -> nobody : the NPC vanished from SmallOwners entirely. Grinding below OwnershipIntegrityRatio resets
    //                   a block's owner to 0, weapon damage never does, so a shot-down pirate drone keeps its NPC
    //                   owner on the wrecked blocks and does not count; a ground-down station does. Except when
    //                   the NPC lost its last blocks by REMOVAL while they were still NPC-owned (RivalAI razing
    //                   NPC-SY helper blocks, weapons, admin deletes): not a capture, see OnBlockRemoved.
    //   player -> other player : one of the last player owners dropped out of a player-only BigOwners
    //                   (optionally not when they share a faction). Remembered across an empty BigOwners phase,
    //                   since hacking often passes through "nobody functional".
    // "Player -> nobody" never counts: it is indistinguishable from dismantling your own grid.
    // Separately, a player who drops out of BigOwners with no faction mate taking over gets a chat message (if
    // online) and a permanent GPS on the grid (kept for offline players too), unless their character is within
    // OwnerNearbyDistance of the grid. See AlertOwners.
    // A capture on a grid with fewer than MinGridBlocks blocks is ignored, the rest get a marker with
    // RevealChance. While a marker sent from nearby is still alive, the broadcast radius grows
    // (see EscalatedBroadcastRadius).
    //
    // Temporary GPS markers live a hardcoded 180 s (MyGps.DROP_NONFINAL_AFTER_SEC; a custom DiscardAt is not
    // synced and gets overwritten on both server and client). Each recipient gets their own IMyGps instance: the
    // server stores the passed instance itself in the recipient's list, so a shared one would turn permanent for
    // everybody once a single player saves it.
    public static class HackNoise
    {
        private static readonly Logger Log = LogManager.GetLogger("HackNoise");
        private const string ChatAuthor = "HackNoise";

        private const string ReasonNpcToPlayer = "NPC -> игрок";
        private const string ReasonNpcToNobody = "NPC -> никто";
        private const string ReasonPlayerToPlayer = "игрок -> игрок";

        private class GridState
        {
            public IMyCubeGrid Grid;
            public bool Initialized;
            // Sticky: the grid was NPC-owned (NPC alone in BigOwners) and has not been captured yet.
            public bool NpcOwned;
            // Sticky: last non-empty, player-only BigOwners.
            public List<long> LastPlayerOwners = new List<long>();
            // BigOwners as of the previous pass, for the owner alert.
            public List<long> PrevBigOwners = new List<long>();
        }

        private static readonly Color DefaultMarkerColor = new Color(255, 140, 0);
        private static readonly Color OwnerMarkerColor = new Color(255, 40, 40);

        private static readonly Dictionary<long, GridState> grids = new Dictionary<long, GridState>();
        private static readonly object dirtyLock = new object();
        private static HashSet<long> dirty = new HashSet<long>();
        private static HashSet<long> dirtySwap = new HashSet<long>();

        private static readonly List<IMySlimBlock> tmpBlocks = new List<IMySlimBlock>();
        private static readonly List<IMyPlayer> tmpPlayers = new List<IMyPlayer>();
        private static readonly List<long> tmpBig = new List<long>();
        private static readonly List<long> tmpSmall = new List<long>();
        private static readonly Random random = new Random();

        private static bool active;
        private static int detections;
        private static int skipped;
        private static int skippedByChance;
        private static int skippedByRemoval;
        private static int ownerAlerts;

        // MyGps.DROP_NONFINAL_AFTER_SEC, counted in ElapsedPlayTime like the game does.
        private const double MarkerLifetimeSeconds = 180;

        private class RecentMarker
        {
            public Vector3D Anchor;
            public TimeSpan SentAt;
            public double BroadcastRadius;
        }

        private static readonly List<RecentMarker> recentMarkers = new List<RecentMarker>();

        // Ownership is recalculated in the same frame the block goes away; 2 s is plenty of slack.
        private const int NpcRemovalWindowTicks = 120;
        private static volatile int tick;
        private static readonly Dictionary<long, int> npcBlockRemovedTick = new Dictionary<long, int>(); // under dirtyLock

        private static ConfigFile Config => RuSpaceToolsPlugin.Config;

        #region Session

        // On TorchSessionState.Loaded: the world is up, hook every grid.
        public static void Start()
        {
            if (active) return;
            active = true;

            MyAPIGateway.Entities.OnEntityAdd += OnEntityAdd;
            var entities = new HashSet<IMyEntity>();
            MyAPIGateway.Entities.GetEntities(entities, e => e is IMyCubeGrid);
            foreach (var entity in entities)
                Track((IMyCubeGrid)entity);

            Log.Info("started, tracking " + grids.Count + " grids, broadcast to players " + OnOff(Config.HackBroadcastToPlayers));
        }

        // On TorchSessionState.Unloading.
        public static void Stop()
        {
            if (!active) return;
            active = false;

            MyAPIGateway.Entities.OnEntityAdd -= OnEntityAdd;
            foreach (var state in grids.Values)
            {
                state.Grid.OnBlockOwnershipChanged -= OnOwnershipChanged;
                state.Grid.OnBlockRemoved -= OnBlockRemoved;
                state.Grid.OnClose -= OnGridClose;
            }
            grids.Clear();
            recentMarkers.Clear();
            lock (dirtyLock)
            {
                dirty.Clear();
                npcBlockRemovedTick.Clear();
            }
        }

        // Every tick from the plugin's Update (game thread).
        public static void Update()
        {
            if (!active) return;

            tick++;
            lock (dirtyLock)
            {
                if (dirty.Count == 0) return;
                var swap = dirty;
                dirty = dirtySwap;
                dirtySwap = swap;
            }

            foreach (var gridId in dirtySwap)
            {
                if (!grids.TryGetValue(gridId, out GridState state)) continue;
                try
                {
                    ProcessGrid(state);
                }
                catch (Exception e)
                {
                    Log.Error(e, "failed to process grid " + gridId);
                }
            }
            dirtySwap.Clear();
        }

        #endregion

        #region Grid tracking

        private static void OnEntityAdd(IMyEntity entity)
        {
            if (entity is IMyCubeGrid grid)
                Track(grid);
        }

        private static void Track(IMyCubeGrid grid)
        {
            if (grid.MarkedForClose || grid.Closed || grids.ContainsKey(grid.EntityId)) return;

            grids.Add(grid.EntityId, new GridState { Grid = grid });
            grid.OnBlockOwnershipChanged += OnOwnershipChanged;
            grid.OnBlockRemoved += OnBlockRemoved;
            grid.OnClose += OnGridClose;

            // The first pass only records the baseline (owners may not be recalculated yet right now).
            MarkDirty(grid.EntityId);
        }

        private static void OnGridClose(IMyEntity entity)
        {
            var grid = (IMyCubeGrid)entity;
            grid.OnBlockOwnershipChanged -= OnOwnershipChanged;
            grid.OnBlockRemoved -= OnBlockRemoved;
            grid.OnClose -= OnGridClose;
            grids.Remove(grid.EntityId);
            lock (dirtyLock)
                npcBlockRemovedTick.Remove(grid.EntityId);
        }

        // An NPC can also drop out of the owners because its blocks were REMOVED: NPC-SY prefabs carry RivalAI
        // helper blocks (RivalAI remote control + a battery named "DeleteThisBlock") that a PlayerNear trigger razes
        // within 2.8 km, and those are often the only computer blocks the prefab has, so it turns ownerless with
        // nobody touching it. Weapons and admin deletes do the same. A ground-out block has its owner reset below
        // OwnershipIntegrityRatio before it is removed, so a block that is still NPC-owned at removal was not hacked.
        // OnBlockRemoved fires from RemoveBlockInternal after the grid's owner counters were updated, but the
        // block's own IDModule still holds the old owner.
        private static void OnBlockRemoved(IMySlimBlock block)
        {
            var fat = block.FatBlock;
            if (fat == null || !IsNpc(fat.OwnerId)) return;
            lock (dirtyLock)
                npcBlockRemovedTick[block.CubeGrid.EntityId] = tick;
        }

        private static bool NpcBlockRemovedRecently(long gridId)
        {
            int removedAt;
            lock (dirtyLock)
                if (!npcBlockRemovedTick.TryGetValue(gridId, out removedAt)) return false;
            return tick - removedAt <= NpcRemovalWindowTicks;
        }

        // May run on a worker thread, see the class comment.
        private static void OnOwnershipChanged(IMyCubeGrid grid)
        {
            MarkDirty(grid.EntityId);
        }

        private static void MarkDirty(long gridId)
        {
            lock (dirtyLock)
                dirty.Add(gridId);
        }

        private static void ProcessGrid(GridState state)
        {
            var grid = state.Grid;
            // Closing/deleted grids and projections (no physics) are not captures.
            if (grid.MarkedForClose || grid.Closed || grid.Physics == null) return;

            var config = Config;
            tmpBig.Clear();
            tmpBig.AddRange(grid.BigOwners);
            tmpSmall.Clear();
            tmpSmall.AddRange(grid.SmallOwners);

            bool bigHasNpc = AnyNpc(tmpBig);
            bool bigHasPlayer = AnyPlayer(tmpBig);
            bool smallHasNpc = AnyNpc(tmpSmall);

            string reason = null;
            string from = null;

            // Owner alert: a player dropped out of BigOwners and nobody of their faction took over (BigOwners is
            // empty or someone else's). Comparing with the previous pass fires once per drop; a later drop after
            // regaining the grid is a new alert. Only functional blocks count there, so a grid shot down to
            // non-functional also alerts, which the owner wants to know too.
            List<long> lostOwners = null;
            if (state.Initialized && config.HackOwnerAlertEnabled)
                lostOwners = LostOwners(state.PrevBigOwners, tmpBig);
            state.PrevBigOwners.Clear();
            state.PrevBigOwners.AddRange(tmpBig);

            if (state.Initialized)
            {
                if (state.NpcOwned)
                {
                    if (bigHasPlayer && !bigHasNpc)
                    {
                        state.NpcOwned = false;
                        if (config.HackTriggerNpcToPlayer) reason = ReasonNpcToPlayer;
                        from = "NPC";
                    }
                    else if (!smallHasNpc)
                    {
                        state.NpcOwned = false;
                        from = "NPC";
                        if (NpcBlockRemovedRecently(grid.EntityId))
                        {
                            skippedByRemoval++;
                            Log.Info("skip NPC blocks removed (script/weapon/admin), not ground: " + Describe(grid));
                        }
                        else if (config.HackTriggerNpcToNobody)
                            reason = ReasonNpcToNobody;
                    }
                }
                else if (config.HackTriggerPlayerToPlayer && bigHasPlayer && !bigHasNpc)
                {
                    // "Someone of the last player owners is gone", not "old and new owners are disjoint": mid-hack
                    // the functional counts tie, BigOwners briefly holds victim AND hacker, and the hacker would then
                    // already count as a previous owner.
                    var lost = LostOwners(state.LastPlayerOwners, tmpBig, false);
                    if (lost != null)
                    {
                        from = OwnersText(lost);
                        if (config.HackIgnoreSameFaction && ShareFaction(lost, tmpBig))
                            Log.Info("skip same faction: " + Describe(grid) + " " + from + " -> " + OwnersText(tmpBig));
                        else
                            reason = ReasonPlayerToPlayer;
                    }
                }
            }
            state.Initialized = true;

            // Sticky owner memory.
            if (bigHasNpc && !bigHasPlayer)
            {
                state.NpcOwned = true;
                state.LastPlayerOwners.Clear();
            }
            else if (bigHasPlayer && !bigHasNpc)
            {
                state.LastPlayerOwners.Clear();
                state.LastPlayerOwners.AddRange(tmpBig);
            }

            if (lostOwners != null)
                AlertOwners(grid, lostOwners);

            if (reason == null) return;

            int blockCount = BlockCount(grid);

            string to = tmpBig.Count > 0 ? OwnersText(tmpBig) : "никто";
            if (blockCount < config.HackMinGridBlocks)
            {
                skipped++;
                Log.Info("skip small grid (" + blockCount + " < " + config.HackMinGridBlocks + "): " + Describe(grid) + " " + reason + " " + from + " -> " + to);
                return;
            }

            double roll = random.NextDouble() * 100;
            if (roll >= config.HackRevealChance)
            {
                skippedByChance++;
                Log.Info("capture " + reason + " without marker (chance "
                    + config.HackRevealChance.ToString("0.##", CultureInfo.InvariantCulture) + "%): " + Describe(grid) + " " + from + " -> " + to);
                return;
            }

            detections++;
            var anchor = grid.WorldAABB.Center;
            double broadcastRadius = EscalatedBroadcastRadius(anchor, out double previousRadius);
            // the marker spread grows by the same factor as the broadcast
            double baseRadius = Math.Max(0, config.HackBroadcastRadius);
            double markerRadius = Math.Max(0, config.HackMarkerRadius);
            if (previousRadius > 0 && baseRadius > 0)
                markerRadius *= broadcastRadius / baseRadius;
            var details = "Грид: " + (grid.CustomName ?? grid.EntityId.ToString()) + " (" + blockCount + " блоков)\n"
                          + "Переход: " + reason + "\n"
                          + "Было: " + from + "\n"
                          + "Стало: " + to + "\n"
                          + "Радиус рассылки: " + Km(broadcastRadius)
                          + (previousRadius > 0 ? " (увеличен, предыдущая метка рядом: " + Km(previousRadius) + ")" : "") + "\n"
                          + "Разброс метки: " + markerRadius.ToString("F0", CultureInfo.InvariantCulture) + " м";
            Log.Info("capture " + reason + ": " + Describe(grid) + " blocks=" + blockCount + " " + from + " -> " + to
                + ", broadcast " + Km(broadcastRadius) + (previousRadius > 0 ? " (escalated from " + Km(previousRadius) + ")" : "")
                + ", spread " + markerRadius.ToString("F0", CultureInfo.InvariantCulture) + " m");

            Reveal(anchor, markerRadius, broadcastRadius, !config.HackBroadcastToPlayers, details);
            recentMarkers.Add(new RecentMarker { Anchor = anchor, SentAt = MyAPIGateway.Session.ElapsedPlayTime, BroadcastRadius = broadcastRadius });
        }

        private static int BlockCount(IMyCubeGrid grid)
        {
            tmpBlocks.Clear();
            grid.GetBlocks(tmpBlocks);
            int count = tmpBlocks.Count;
            tmpBlocks.Clear();
            return count;
        }

        // Players from the previous owners that are gone now (optionally: with no faction mate among the new owners).
        private static List<long> LostOwners(List<long> previous, List<long> current, bool excludeFactionMates = true)
        {
            List<long> lost = null;
            foreach (var id in previous)
            {
                if (!IsPlayer(id) || current.Contains(id) || (excludeFactionMates && ShareFaction(id, current))) continue;
                if (lost == null) lost = new List<long>();
                lost.Add(id);
            }
            return lost;
        }

        private static void AlertOwners(IMyCubeGrid grid, List<long> owners)
        {
            var config = Config;
            var gridName = grid.CustomName ?? grid.EntityId.ToString();
            int blockCount = BlockCount(grid);
            if (blockCount < config.HackMinGridBlocks)
            {
                Log.Info("owner alert skipped, small grid (" + blockCount + " < " + config.HackMinGridBlocks + "): " + Describe(grid) + " lost by " + OwnersText(owners));
                return;
            }

            var center = grid.WorldAABB.Center;
            var markerName = SafeFormat(config.HackOwnerMarkerName, gridName, "! " + gridName + " — потеря контроля");
            var chatText = SafeFormat(config.HackOwnerChatText, gridName, "Ваша сетка захвачена! " + gridName + ". Проверьте GPS");
            var descriptionText = string.IsNullOrWhiteSpace(config.HackOwnerMarkerDescription)
                ? "" : SafeFormat(config.HackOwnerMarkerDescription, gridName, config.HackOwnerMarkerDescription) + "\n";
            var description = descriptionText + "Время: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " (сервер)";
            var newOwners = tmpBig.Count > 0 ? OwnersText(tmpBig) : "никто";
            double nearby = Math.Max(0, config.HackOwnerNearbyDistance);

            foreach (var ownerId in owners)
            {
                tmpPlayers.Clear();
                MyAPIGateway.Players.GetPlayers(tmpPlayers, p => p.IdentityId == ownerId); // online only
                var player = tmpPlayers.Count > 0 ? tmpPlayers[0] : null;
                tmpPlayers.Clear();

                var ownerName = Players.Name(ownerId);
                // The owner is right there: probably aware, or dismantling the grid themselves.
                var character = player?.Character;
                if (character != null && !character.IsDead
                    && Vector3D.DistanceSquared(character.WorldMatrix.Translation, center) <= nearby * nearby)
                {
                    Log.Info("owner alert skipped, owner nearby: " + Describe(grid) + " " + ownerName + " -> " + newOwners);
                    continue;
                }

                ownerAlerts++;
                Log.Info("owner alert: " + Describe(grid) + " " + ownerName + (player != null ? " (online)" : " (offline)") + " -> " + newOwners);

                var marker = MyAPIGateway.Session.GPS.Create(markerName, description, center, true, false);
                marker.GPSColor = OwnerMarkerColor;
                MyAPIGateway.Session.GPS.AddGps(ownerId, marker); // kept by the server for offline players too

                if (player != null)
                    MyVisualScriptLogicProvider.SendChatMessage(chatText, ChatAuthor, ownerId, MyFontEnum.Red);
            }
        }

        // The templates come from the config, a broken {…} must not stop the alert.
        private static string SafeFormat(string template, string gridName, string fallback)
        {
            try
            {
                return string.IsNullOrWhiteSpace(template) ? fallback : string.Format(template, gridName);
            }
            catch (FormatException)
            {
                return fallback;
            }
        }

        // Frequent captures in one area widen the broadcast: while a previous marker sent from within the base
        // broadcast radius is still alive, the new one goes BroadcastEscalation times further than the widest of
        // them, up to BroadcastRadiusMax. Only captures are remembered (not !hacknoise test), in memory only, for
        // the 180 s a temporary marker lives.
        private static double EscalatedBroadcastRadius(Vector3D anchor, out double previousRadius)
        {
            var config = Config;
            var now = MyAPIGateway.Session.ElapsedPlayTime;
            recentMarkers.RemoveAll(m => (now - m.SentAt).TotalSeconds > MarkerLifetimeSeconds);

            double radius = Math.Max(0, config.HackBroadcastRadius);
            previousRadius = 0;
            if (config.HackBroadcastEscalation > 1)
            {
                double distanceSq = radius * radius;
                foreach (var marker in recentMarkers)
                    if (Vector3D.DistanceSquared(marker.Anchor, anchor) <= distanceSq && marker.BroadcastRadius > previousRadius)
                        previousRadius = marker.BroadcastRadius;
            }

            if (previousRadius <= 0) return radius;
            double max = Math.Max(radius, config.HackBroadcastRadiusMax);
            return Math.Min(previousRadius * config.HackBroadcastEscalation, max);
        }

        private static string Km(double meters)
        {
            return (meters / 1000).ToString("0.#", CultureInfo.InvariantCulture) + " км";
        }

        #endregion

        #region Markers

        // Returns the number of players that got a marker.
        private static int Reveal(Vector3D anchor, double markerRadius, double broadcastRadius, bool adminsOnly, string adminDetails)
        {
            var config = Config;
            var point = PickPoint(anchor, markerRadius);
            var name = (string.IsNullOrWhiteSpace(config.HackMarkerName) ? "Обнаружена активность" : config.HackMarkerName)
                       + " " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            var description = config.HackMarkerDescription ?? "";
            if (adminsOnly)
                description = adminDetails + "\nОт грида до метки: " + Vector3D.Distance(anchor, point).ToString("F0", CultureInfo.InvariantCulture) + " м"
                              + (description.Length > 0 ? "\n" + description : "");
            var color = ParseColor(config.HackMarkerColor, DefaultMarkerColor);

            var gps = MyAPIGateway.Session.GPS;
            int sent = 0;
            tmpPlayers.Clear();
            MyAPIGateway.Players.GetPlayers(tmpPlayers); // online players only
            foreach (var player in tmpPlayers)
            {
                if (!IsRecipient(player, anchor, broadcastRadius, adminsOnly)) continue;

                // A separate instance for every player, see the class comment.
                var marker = gps.Create(name, description, point, true, true);
                marker.GPSColor = color;
                gps.AddGps(player.IdentityId, marker);
                sent++;
            }
            tmpPlayers.Clear();

            Log.Info(string.Format(CultureInfo.InvariantCulture,
                "marker '{0}' at ({1:F0}, {2:F0}, {3:F0}), {4:F0} m from anchor, sent to {5} {6}",
                name, point.X, point.Y, point.Z, Vector3D.Distance(anchor, point), sent, adminsOnly ? "admins" : "players"));
            return sent;
        }

        private static bool IsRecipient(IMyPlayer player, Vector3D anchor, double broadcastRadius, bool adminsOnly)
        {
            if (player.IsBot || player.SteamUserId == 0) return false;

            // Body position: a seated pilot is a child of the cockpit and moves with it. Players on the respawn
            // screen have no living character and are skipped.
            var character = player.Character;
            if (character == null || character.IsDead || character.MarkedForClose) return false;

            if (adminsOnly)
                return MyAPIGateway.Session.IsUserAdmin(player.SteamUserId);

            return Vector3D.DistanceSquared(character.WorldMatrix.Translation, anchor)
                   <= broadcastRadius * broadcastRadius;
        }

        private static Vector3D PickPoint(Vector3D anchor, double radius)
        {
            var planet = MyGamePruningStructure.GetClosestPlanet(anchor);
            if (planet != null)
            {
                var gravity = MyAPIGateway.Physics.CalculateNaturalGravityAt(anchor, out float _);
                var center = planet.PositionComp.GetPosition();
                var surface = planet.GetClosestSurfacePointGlobal(anchor);
                double altitude = Vector3D.Distance(anchor, center) - Vector3D.Distance(surface, center);

                // High above the surface the marker stays in space mode instead of dropping to the ground.
                if (gravity.LengthSquared() > 0 && altitude < radius)
                {
                    var up = Vector3D.Normalize(anchor - center);
                    var tangent = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(up));
                    var bitangent = Vector3D.Cross(up, tangent);
                    double angle = random.NextDouble() * MathHelper.TwoPi;
                    double distance = radius * Math.Sqrt(random.NextDouble()); // uniform over a disk
                    var offset = (tangent * Math.Cos(angle) + bitangent * Math.Sin(angle)) * distance;

                    var ground = planet.GetClosestSurfacePointGlobal(anchor + offset);
                    return ground + Vector3D.Normalize(ground - center) * Config.HackPlanetAltitude;
                }
            }

            // Uniform over a ball.
            Vector3D direction;
            do
            {
                direction = new Vector3D(random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1);
            } while (direction.LengthSquared() > 1 || direction.LengthSquared() < 1e-6);
            direction.Normalize();
            return anchor + direction * (radius * Math.Pow(random.NextDouble(), 1.0 / 3.0));
        }

        private static Color ParseColor(string text, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            var parts = text.Split(',');
            if (parts.Length != 3
                || !int.TryParse(parts[0].Trim(), out int r) || r < 0 || r > 255
                || !int.TryParse(parts[1].Trim(), out int g) || g < 0 || g > 255
                || !int.TryParse(parts[2].Trim(), out int b) || b < 0 || b > 255)
                return fallback;
            return new Color(r, g, b);
        }

        #endregion

        #region Owners

        // NPC identities have no Steam account behind them.
        private static bool IsNpc(long identityId)
        {
            return identityId != 0 && MyAPIGateway.Players.TryGetSteamId(identityId) == 0;
        }

        private static bool IsPlayer(long identityId)
        {
            return identityId != 0 && MyAPIGateway.Players.TryGetSteamId(identityId) != 0;
        }

        private static bool AnyNpc(List<long> owners)
        {
            foreach (var id in owners)
                if (IsNpc(id)) return true;
            return false;
        }

        private static bool AnyPlayer(List<long> owners)
        {
            foreach (var id in owners)
                if (IsPlayer(id)) return true;
            return false;
        }

        private static bool ShareFaction(long a, List<long> b)
        {
            var faction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(a);
            if (faction == null) return false;
            foreach (var id in b)
            {
                var other = MyAPIGateway.Session.Factions.TryGetPlayerFaction(id);
                if (other != null && other.FactionId == faction.FactionId) return true;
            }
            return false;
        }

        private static bool ShareFaction(List<long> a, List<long> b)
        {
            foreach (var idA in a)
                if (ShareFaction(idA, b)) return true;
            return false;
        }

        private static string OwnersText(List<long> owners)
        {
            if (owners.Count == 0) return "никто";
            var sb = new StringBuilder();
            foreach (var id in owners)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(Players.Name(id));
            }
            return sb.ToString();
        }

        private static string Describe(IMyCubeGrid grid)
        {
            var p = grid.WorldAABB.Center;
            return string.Format(CultureInfo.InvariantCulture, "'{0}' ({1}) at ({2:F0}, {3:F0}, {4:F0})",
                grid.CustomName, grid.EntityId, p.X, p.Y, p.Z);
        }

        private static string OnOff(bool value)
        {
            return value ? "вкл" : "выкл";
        }

        #endregion

        #region Commands

        public static string Test(IMyPlayer caller, double radius)
        {
            if (!active)
                return "Мир ещё не загружен.";
            if (caller?.Character == null || caller.Character.IsDead)
                return "Нужен живой персонаж: метка ставится рядом с ним.";

            var details = "Тест: " + caller.DisplayName + "\nРадиус: " + radius.ToString("F0", CultureInfo.InvariantCulture) + " м";
            Log.Info("test by " + caller.DisplayName + " (" + caller.SteamUserId + "), radius " + radius.ToString("F0", CultureInfo.InvariantCulture));
            int sent = Reveal(caller.Character.WorldMatrix.Translation, radius, Config.HackBroadcastRadius, true, details);
            return "Тестовая метка отправлена администраторам: " + sent + ".";
        }

        public static string Status()
        {
            var config = Config;
            int npcGrids = 0;
            foreach (var state in grids.Values)
                if (state.NpcOwned) npcGrids++;

            return "Рассылка игрокам: " + OnOff(config.HackBroadcastToPlayers) + (config.HackBroadcastToPlayers ? "" : " (метки только админам)")
                   + "\nГридов отслеживается: " + grids.Count + " (из них NPC: " + npcGrids + ")"
                   + "\nЗахватов с меткой с запуска: " + detections + ", пропущено мелких: " + skipped + ", не выпал шанс: " + skippedByChance
                   + "\nNPC потерял владение из-за удаления блоков (не засчитано): " + skippedByRemoval
                   + "\nУведомлений владельцам: " + ownerAlerts + " (" + OnOff(config.HackOwnerAlertEnabled) + ")"
                   + "\nШанс метки: " + config.HackRevealChance.ToString("0.##", CultureInfo.InvariantCulture) + "%"
                   + "\nРадиус метки: " + config.HackMarkerRadius.ToString("F0", CultureInfo.InvariantCulture)
                   + " м, рассылки: " + config.HackBroadcastRadius.ToString("F0", CultureInfo.InvariantCulture)
                   + " м, мин. блоков: " + config.HackMinGridBlocks;
        }

        #endregion
    }
}
