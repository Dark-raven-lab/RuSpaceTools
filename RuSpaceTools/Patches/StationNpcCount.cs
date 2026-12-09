using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game.World;
using SpaceEngineers.Game.AI;
using Torch.Managers.PatchManager;

namespace RuSpaceTools.Patches
{
    // Sets how many NPC crew bots an economy station gets (replaces the "Keen NPC Stations - No Characters" mod,
    // which shipped full copies of the station prefabs only to change MaxNPCCount).
    //
    // The crew size is read from MyPrefabDefinition.MaxNPCCount of the station's prefab when MyBotAnchorComponent
    // creates the station's anchor: in BeforeStart for stations that exist on load, later in UpdateAfterSimulation for
    // stations that spawn during play. The anchor keeps that number for its lifetime, so the definitions are changed in
    // a prefix to BeforeStart (before the first anchors are made) and again when the setting is edited (new anchors only).
    //
    // Prefabs touched: every prefab named in the game's station lists (MyStationsListDefinition, all faction types)
    // plus the prefab of every station already in the world. The original values are remembered, so a negative
    // setting restores them. Server-only: clients never read MaxNPCCount.
    //
    // Why not a prefix on MyBotAnchorComponent.ResolveMaxBots, which would touch only station anchors: it is 43 bytes
    // of IL, small enough for RyuJIT to inline into SyncStationAnchors, and an inlined copy bypasses the patch.
    // Changing the definition affects other readers of the same prefab too (spawn groups without their own
    // MaxNPCCount), exactly like the mod did; no vanilla spawn group uses a station prefab.
    //
    // Game behaviour to know: when a world loads with 0, the station anchors are not created and
    // MyBotAnchorComponent.CleanupOrphanedHumanoidBots removes the crews left from the previous session. Raising the
    // value while running makes SyncStationAnchors crew every station that has no anchor yet within seconds; lowering
    // it does not touch anchors that already exist.
    [PatchShim]
    public static class StationNpcCount
    {
        // Any negative setting means "keep the game's values".
        private static bool IsVanilla(int value) => value < 0;

        public static void Patch(PatchContext ctx)
        {
            ctx.GetPattern(beforeStart).Prefixes.Add(prefixMethod);
        }

        internal static readonly MethodInfo beforeStart =
            typeof(MyBotAnchorComponent).GetMethod(nameof(MyBotAnchorComponent.BeforeStart),
                BindingFlags.Instance | BindingFlags.Public) ??
            throw new Exception("Failed to find patch method MyBotAnchorComponent.BeforeStart");

        internal static readonly MethodInfo prefixMethod =
            typeof(StationNpcCount).GetMethod(nameof(BeforeStartPrefix), BindingFlags.Static | BindingFlags.Public) ??
            throw new Exception("Failed to find patch method");

        // MaxNPCCount has a private setter.
        private static readonly MethodInfo maxNpcCountSetter =
            typeof(MyPrefabDefinition).GetProperty(nameof(MyPrefabDefinition.MaxNPCCount))?.GetSetMethod(true) ??
            throw new Exception("Failed to find MyPrefabDefinition.MaxNPCCount setter");

        // Original MaxNPCCount per prefab definition, recorded the first time the plugin changes it.
        // Keyed by the definition object; restored and cleared on unload (see Reset).
        private static readonly Dictionary<MyPrefabDefinition, int> originals = new Dictionary<MyPrefabDefinition, int>();

        // The Torch number field updates the setting on every keystroke; apply only once typing has stopped.
        private static readonly System.Threading.Timer applyTimer = new System.Threading.Timer(_ => ApplyFromSetting());

        public static void BeforeStartPrefix()
        {
            Apply("load");
        }

        // Called when the setting is edited in Torch.
        public static void OnSettingChanged()
        {
            applyTimer.Change(1000, System.Threading.Timeout.Infinite);
        }

        private static void ApplyFromSetting()
        {
            // No world yet: BeforeStart applies the value when one loads.
            if (MySession.Static == null)
                return;

            MySandboxGame.Static.Invoke(() => Apply("setting changed"), "RuSpaceTools station NPC count");
        }

        // Called when the session unloads. Puts the game's values back before forgetting them: if the next world in
        // this process reuses the same definition objects, they must not be remembered as "original" in changed form.
        public static void Reset()
        {
            applyTimer.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            try
            {
                foreach (var pair in originals)
                    if (pair.Key.MaxNPCCount != pair.Value)
                        maxNpcCountSetter.Invoke(pair.Key, new object[] { pair.Value });
            }
            catch (Exception e)
            {
                RuSpaceToolsPlugin.Log.Error(e, "Station NPC count restore failed");
            }
            originals.Clear();
        }

        private static void Apply(string reason)
        {
            try
            {
                var config = RuSpaceToolsPlugin.Config;
                if (config == null || MyDefinitionManager.Static == null)
                    return;

                int target = config.StationNpcCount;
                bool vanilla = IsVanilla(target);
                int changed = 0, total = 0;
                foreach (var prefab in CollectStationPrefabs())
                {
                    total++;
                    if (!originals.TryGetValue(prefab, out int original))
                    {
                        original = prefab.MaxNPCCount;
                        // Nothing to remember or change while the setting is "vanilla".
                        if (vanilla)
                            continue;
                        originals[prefab] = original;
                    }

                    // A prefab the game ships without crew has no places for NPCs; never give it any.
                    int wanted = vanilla || original == 0 ? original : target;
                    if (prefab.MaxNPCCount == wanted)
                        continue;

                    maxNpcCountSetter.Invoke(prefab, new object[] { wanted });
                    changed++;
                }

                string mode = vanilla ? "vanilla" : target.ToString();
                RuSpaceToolsPlugin.Log.Info($"Station NPC count ({reason}): {mode}, station prefabs {total}, changed {changed}");
            }
            catch (Exception e)
            {
                // Runs inside session start or from MySandboxGame.Invoke; never let an exception escape.
                RuSpaceToolsPlugin.Log.Error(e, "Station NPC count failed");
            }
        }

        private static HashSet<MyPrefabDefinition> CollectStationPrefabs()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            // Station lists live in the base definition set (MyDefinitionManagerBase.GetDefinitions, the one
            // GetDefinition<MyStationsListDefinition> reads), not in MyDefinitionManager.GetDefinitionsOfType,
            // which only sees m_definitionsById. Returns null when no list is defined.
            var lists = MyDefinitionManager.Static.GetDefinitions<MyStationsListDefinition>()
                ?? Enumerable.Empty<MyStationsListDefinition>();
            foreach (var list in lists)
            {
                if (list.StationNames != null)
                    foreach (var name in list.StationNames)
                        names.Add(name.String);

                foreach (var perType in list.StationPrefabsPerFactionType.Values)
                    foreach (var name in perType)
                        names.Add(name.String);
            }

            if (MySession.Static?.Factions != null)
                foreach (var pair in MySession.Static.Factions)
                    foreach (var station in pair.Value.Stations)
                        if (!string.IsNullOrEmpty(station.PrefabName))
                            names.Add(station.PrefabName);

            var prefabs = new HashSet<MyPrefabDefinition>();
            foreach (var name in names)
            {
                var prefab = MyDefinitionManager.Static.GetPrefabDefinition(name);
                if (prefab != null)
                    prefabs.Add(prefab);
            }
            return prefabs;
        }
    }
}
