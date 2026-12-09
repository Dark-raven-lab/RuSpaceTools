using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Sandbox;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Torch.Managers.PatchManager;
using VRage.Game.ModAPI;

namespace RuSpaceTools.Patches
{
    // Keeps the faction blacklist of economy station safe zones equal to the configured tag list
    // (minus the station's own faction, whose crew bots must stay inside).
    //
    // New zones: MyStationCellGenerator.GenerateObjects creates them through MyFactionStation.CreateSafeZone every
    // time the station's 20 km cell is generated, with empty access lists, then sets all four access types to
    // Blacklist. The postfix fills the list in the same frame, so clients get the zone with the list already in it.
    //
    // Existing zones: station zones are saved with the world and live until their cell closes, so ApplyToExistingZones
    // runs once after the world is loaded and makes their lists match the config too. That removes factions that are
    // no longer configured, including ones an admin added by hand in F10. No clients are connected at that point,
    // so changing the lists directly on the server is enough.
    //
    // Player zones are never touched: only zones referenced by an economy station's SafeZoneEntityId are changed.
    // When the setting is off nothing is changed at all, neither on creation nor on load.
    [PatchShim]
    public static class StationSafeZoneBlacklist
    {
        public static void Patch(PatchContext ctx)
        {
            ctx.GetPattern(createSafeZone).Suffixes.Add(postfixMethod);
        }

        internal static readonly MethodInfo createSafeZone =
            typeof(MyFactionStation).GetMethod("CreateSafeZone",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) ??
            throw new Exception("Failed to find patch method MyFactionStation.CreateSafeZone");

        internal static readonly MethodInfo postfixMethod =
            typeof(StationSafeZoneBlacklist).GetMethod(nameof(CreateSafeZonePostfix), BindingFlags.Static | BindingFlags.Public) ??
            throw new Exception("Failed to find patch method");

        // Tags already reported as missing since the plugin was loaded, so the log gets one warning per tag.
        // Torch restarts the whole process, so this effectively means per server run.
        private static readonly HashSet<string> warnedMissingTags = new HashSet<string>(StringComparer.InvariantCultureIgnoreCase);

        public static void CreateSafeZonePostfix(IMyFaction faction, MySafeZone __result)
        {
            try
            {
                var config = RuSpaceToolsPlugin.Config;
                if (config == null || !config.StationZoneBlacklist || __result == null)
                    return;

                // The generator sets the access types to Blacklist itself right after this method returns.
                var changes = Apply(__result, faction?.FactionId ?? 0, ResolveConfiguredFactions(config), forceBlacklistAccess: false);
                if (changes != null)
                    RuSpaceToolsPlugin.Log.Info($"Station zone \"{__result.DisplayName}\": {changes}");
            }
            catch (Exception e)
            {
                // Runs inside the world generator; never let an exception escape into it.
                RuSpaceToolsPlugin.Log.Error(e, "Station zone blacklist failed");
            }
        }

        // Called once when the session is loaded. Deferred to the next game frame so it runs on the game thread.
        public static void ScheduleExistingZonesPass()
        {
            MySandboxGame.Static.Invoke(ApplyToExistingZones, "RuSpaceTools station zone blacklist");
        }

        private static void ApplyToExistingZones()
        {
            try
            {
                var config = RuSpaceToolsPlugin.Config;
                if (config == null || !config.StationZoneBlacklist || MySession.Static?.Factions == null)
                    return;

                var configured = ResolveConfiguredFactions(config);
                int checkedZones = 0, changedZones = 0;
                foreach (var pair in MySession.Static.Factions)
                {
                    foreach (var station in pair.Value.Stations)
                    {
                        if (station.SafeZoneEntityId == 0 ||
                            !MyEntities.TryGetEntityById(station.SafeZoneEntityId, out MySafeZone zone, allowClosed: false))
                            continue;

                        checkedZones++;
                        var changes = Apply(zone, station.FactionId, configured, forceBlacklistAccess: true);
                        if (changes == null)
                            continue;

                        changedZones++;
                        RuSpaceToolsPlugin.Log.Info($"Existing station zone \"{zone.DisplayName}\": {changes}");
                    }
                }

                RuSpaceToolsPlugin.Log.Info($"Station zone blacklist: checked {checkedZones} existing station zones, changed {changedZones}");
            }
            catch (Exception e)
            {
                // Runs from MySandboxGame.Invoke, which has no handler of its own.
                RuSpaceToolsPlugin.Log.Error(e, "Station zone blacklist pass over existing zones failed");
            }
        }

        // Factions from the configured tag list that exist in the world, in config order, without duplicates.
        // A missing faction is skipped, not created: SPID, for example, only appears when the first spider or wolf
        // spawns. Zones created after that get it at once, existing zones on the next load.
        private static List<MyFaction> ResolveConfiguredFactions(ConfigFile config)
        {
            var result = new List<MyFaction>();
            var tags = config.StationZoneBlacklistTags;
            if (string.IsNullOrWhiteSpace(tags))
                return result;

            foreach (var rawTag in tags.Split(','))
            {
                var tag = rawTag.Trim();
                if (tag.Length == 0)
                    continue;

                // Tag lookup is case-insensitive in the game (m_factionsByTag uses InvariantCultureIgnoreCase).
                var listed = MySession.Static.Factions.TryGetFactionByTag(tag);
                if (listed == null)
                {
                    if (warnedMissingTags.Add(tag))
                        RuSpaceToolsPlugin.Log.Warn($"Station zone blacklist: faction with tag \"{tag}\" not found, skipped");
                    continue;
                }

                if (!result.Contains(listed))
                    result.Add(listed);
            }

            return result;
        }

        // Makes the zone's faction list equal to the configured factions minus the station's own faction and,
        // for existing zones, forces the faction access type to Blacklist (a whitelist with these factions would let
        // only them in). Returns a short description of what changed, or null if the zone already matched.
        private static string Apply(MySafeZone zone, long stationFactionId, List<MyFaction> configured, bool forceBlacklistAccess)
        {
            var desired = configured.Where(f => f.FactionId != stationFactionId).ToList();

            var removed = zone.Factions.Where(f => f == null || !desired.Contains(f)).ToList();
            var added = desired.Where(f => !zone.Factions.Contains(f)).ToList();
            bool accessChanged = forceBlacklistAccess && zone.AccessTypeFactions != MySafeZoneAccess.Blacklist;

            if (removed.Count == 0 && added.Count == 0 && !accessChanged)
                return null;

            zone.Factions.Clear();
            zone.Factions.AddRange(desired);
            if (accessChanged)
                zone.AccessTypeFactions = MySafeZoneAccess.Blacklist;

            var parts = new List<string>();
            if (added.Count > 0)
                parts.Add("blacklisted " + string.Join(", ", added.Select(f => f.Tag)));
            if (removed.Count > 0)
                parts.Add("removed " + string.Join(", ", removed.Select(f => f?.Tag ?? "?")));
            if (accessChanged)
                parts.Add("faction access set to Blacklist");
            return string.Join("; ", parts);
        }
    }
}
