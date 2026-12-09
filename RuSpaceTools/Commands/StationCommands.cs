using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.GameSystems;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.Game.World.Generator;
using Sandbox.ModAPI;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Definitions;
using VRage.Library.Utils;
using VRage.Utils;
using VRageMath;

namespace RuSpaceTools
{
    // Admin commands for the NPC economy stations. Commands typed in the Torch console don't run on the game thread,
    // so each command body goes through RunOnGameThread.
    public class StationCommands : PluginCommandModule
    {
        private static readonly Regex StationGpsName = new Regex(@"^\[[^\]]+\]\[[^\]]+\] ");

        // NPC factions taking part in the economy: miners, traders, builders, military, pirates and modded types
        private static bool IsEconomyFaction(MyFaction faction)
        {
            string type = faction.FactionTypeString;
            return !string.IsNullOrEmpty(type) && type != "None" && type != "PlayerMade";
        }

        private static IEnumerable<MyFaction> EconomyFactions()
        {
            return MySession.Static.Factions.Select(pair => pair.Value).Where(IsEconomyFaction).OrderBy(f => f.Tag);
        }

        private static string FactionTypeName(MyFaction faction)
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

        // !eco gps mark colour by faction type; miners keep the orange vanilla uses for station GPS
        private static Color StationGpsColor(MyFaction faction)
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

        private static string StationTypeName(MyStationTypeEnum type)
        {
            switch (type)
            {
                case MyStationTypeEnum.SpaceStation: return "космическая";
                case MyStationTypeEnum.OrbitalStation: return "орбитальная";
                case MyStationTypeEnum.Outpost: return "на планете";
                case MyStationTypeEnum.MiningStation: return "шахтёрская";
                default: return type.ToString();
            }
        }

        // vanilla leaves the name empty when it runs out of names for a faction type
        internal static string StationName(IMyFactionStation station)
        {
            return string.IsNullOrEmpty(station.Name) ? station.Type.ToString() : station.Name;
        }

        private static MyStationsListDefinition StationsList(MyStationTypeEnum type)
        {
            string subtype = type == MyStationTypeEnum.OrbitalStation ? "OrbitalStations"
                : type == MyStationTypeEnum.SpaceStation ? "SpaceStations"
                : "Outposts";
            return MyDefinitionManager.Static.GetDefinition<MyStationsListDefinition>(new MyDefinitionId(typeof(MyObjectBuilder_StationsListDefinition), subtype));
        }

        // as MyStationGenerator.GetRandomStationPrefabName: the faction type's own prefabs first, then the general list
        private static string RandomPrefab(MyStationsListDefinition list, MyFaction faction)
        {
            if (list.StationPrefabsPerFactionType != null && list.StationPrefabsPerFactionType.TryGetValue(faction.FactionTypeString, out List<MyStringId> prefabs) && prefabs != null && prefabs.Count > 0)
                return prefabs[MyRandom.Instance.Next(0, prefabs.Count)].ToString();
            if (list.StationNames != null && list.StationNames.Count > 0)
                return list.StationNames[MyRandom.Instance.Next(0, list.StationNames.Count)].ToString();
            return "Economy_SpaceStation_1";
        }

        // a random English station name for the faction type that no station in the world uses yet, or "" as vanilla does when they run out
        private static string FreeStationName(MyStationsListDefinition list, MyFaction faction)
        {
            var used = new HashSet<string>(MySession.Static.Factions.SelectMany(pair => pair.Value.Stations).Select(s => s.Name));
            foreach (MyFactionNameDefinition names in MyDefinitionManager.Static.GetFactionNameDefinitions().Values)
            {
                if (names.LanguageId != MyLanguagesEnum.English || names.StringType != faction.FactionTypeString || names.StationTypeNames == null)
                    continue;
                if (!names.StationTypeNames.TryGetValue(list.Id, out List<string> stationNames) || stationNames == null)
                    continue;
                List<string> free = stationNames.Where(n => !used.Contains(n)).ToList();
                if (free.Count > 0)
                    return free[MyRandom.Instance.Next(0, free.Count)];
            }
            return "";
        }

        private static readonly FieldInfo ModulesField = typeof(MyProceduralWorldGenerator).GetField("m_modules", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo CellsField = typeof(MyProceduralWorldModule).GetField("m_cells", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo CellTreeField = typeof(MyProceduralCell).GetField("m_tree", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo FactionStationsField = typeof(MyFaction).GetField("m_stations", BindingFlags.NonPublic | BindingFlags.Instance);

        // The station grids are spawned and despawned by the station module of the procedural world generator, per 20 km cell.
        // Null when the cell holding this position isn't generated right now (no player near).
        private static MyProceduralCell StationCell(Vector3D position, out MyStationCellGenerator module)
        {
            module = (ModulesField?.GetValue(MyProceduralWorldGenerator.Static) as List<MyProceduralWorldModule>)?.OfType<MyStationCellGenerator>().FirstOrDefault();
            if (module == null || !(CellsField?.GetValue(module) is Dictionary<Vector3I, MyProceduralCell> cells))
                return null;
            return cells.TryGetValue(Vector3I.Floor(position / module.CELL_SIZE), out MyProceduralCell cell) ? cell : null;
        }

        // The module builds its seeds only when a cell is generated, so a station added to a cell that already
        // exists would not spawn until the cell is rebuilt. Add the seed to that cell and spawn it the vanilla way
        // (safe zone, prefab, station grid registration); false when there is no such cell, the station then spawns
        // once a player comes near.
        // A station that already has a seed in the cell (respawn) reuses it.
        private static bool TrySpawnNow(MyFactionStation station, MyStationsListDefinition list)
        {
            MyProceduralCell cell = StationCell(station.Position, out MyStationCellGenerator module);
            if (cell == null)
                return false;

            var seeds = new List<MyObjectSeed>();
            cell.GetAll(seeds);
            MyObjectSeed seed = seeds.FirstOrDefault(s => s.UserData == station);
            if (seed == null)
            {
                seed = new MyObjectSeed(cell, station.Position, list.SpawnDistance) { UserData = station };
                seed.Params.Type = MyObjectSeedType.Station;
                cell.AddObject(seed);
            }
            module.GenerateObjects(new List<MyObjectSeed> { seed }, null, null);
            return true;
        }

        private static readonly PropertyInfo ResourcesGeneratorProperty = typeof(MyFactionStation).GetProperty("ResourcesGenerator", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo ClearBlocksCacheMethod = ResourcesGeneratorProperty?.PropertyType.GetMethod("ClearBlocksCache", BindingFlags.NonPublic | BindingFlags.Instance);

        // The grid leaves the economy's station grid list first, as that list is what blocks deleting a station grid;
        // then the zone and the grid close.
        private static void CloseStationGrid(IMyFactionStation station)
        {
            if (station.StationEntityId != 0)
                MySession.Static.GetComponent<MySessionComponentEconomy>()?.RemoveStationGrid(station.StationEntityId);
            if (station is MyFactionStation factionStation && MyEntities.TryGetEntityById(factionStation.SafeZoneEntityId, out MySafeZone zone))
                zone.Close();
            if (station.StationEntityId != 0 && MyEntities.TryGetEntityById(station.StationEntityId, out MyCubeGrid grid))
                grid.Close();
        }

        // Takes a station out of the world and the economy: grid and zone, then the faction's list, then its seed in
        // the cell, as a seed left behind would spawn the grid again when a player comes near.
        private static bool RemoveStation(MyFaction faction, IMyFactionStation station)
        {
            if (!(FactionStationsField?.GetValue(faction) is Dictionary<long, IMyFactionStation> stations) || CellTreeField == null)
                return false;

            CloseStationGrid(station);
            stations.Remove(station.Id);

            MyProceduralCell cell = StationCell(station.Position, out _);
            if (cell != null && CellTreeField.GetValue(cell) is MyDynamicAABBTreeD tree)
            {
                var seeds = new List<MyObjectSeed>();
                cell.GetAll(seeds);
                foreach (MyObjectSeed seed in seeds.Where(s => s.UserData == station))
                    tree.RemoveProxy(seed.m_proxyId);
            }
            return true;
        }

        // Rebuilds the grid from the prefab: the station keeps its data, store and contracts. With no grid id the vanilla
        // spawn builds a new grid and zone; the resource generator's block cache still points at the old grid, so it is
        // cleared as vanilla does when it despawns a station. False when the game's internals changed.
        private static bool RespawnStation(MyFactionStation station, out bool spawning)
        {
            spawning = false;
            object resources = ResourcesGeneratorProperty?.GetValue(station);
            if (resources == null || ClearBlocksCacheMethod == null)
                return false;

            CloseStationGrid(station);
            station.StationEntityId = 0;
            station.SafeZoneEntityId = 0;
            ClearBlocksCacheMethod.Invoke(resources, null);
            spawning = TrySpawnNow(station, StationsList(station.Type));
            return true;
        }

        // The nearest station of any faction within the radius (0 — anywhere); replies and returns false when there is none.
        private bool FindNearestStation(int meters, out MyFaction faction, out IMyFactionStation station, out string description)
        {
            faction = null;
            station = null;
            description = null;
            IMyCharacter character = Context.Player?.Character;
            if (character == null)
            {
                Respond("Команду нужно выполнять из игры, находясь в персонаже.");
                return false;
            }
            Vector3D playerPosition = character.GetPosition();
            double distance = double.MaxValue;
            foreach (KeyValuePair<long, MyFaction> pair in MySession.Static.Factions)
            {
                foreach (IMyFactionStation candidate in pair.Value.Stations)
                {
                    double d = Vector3D.Distance(playerPosition, candidate.Position);
                    if (d < distance)
                    {
                        distance = d;
                        station = candidate;
                        faction = pair.Value;
                    }
                }
            }
            if (station == null)
            {
                Respond("В мире нет станций.");
                return false;
            }
            description = $"[{faction.Tag}] {StationName(station)} — {StationTypeName(station.Type)}, {distance:0} м";
            if (meters > 0 && distance > meters)
            {
                Respond($"В радиусе {meters} м станций нет. Ближайшая: {description}.");
                return false;
            }
            return true;
        }

        // A removal runs on the second identical call within the time, for the same stations the first call showed.
        private static readonly Confirmations<string> pendingRemovals = new Confirmations<string>("eco station", 10);

        private bool Confirmed(string command, IEnumerable<long> stationIds)
        {
            return pendingRemovals.Confirm(CallerId, command + ": " + string.Join(",", stationIds.OrderBy(id => id)));
        }

        private const string RejoinNote = "\nПерезайдите на сервер, чтобы ваш клиент обновил данные о станциях.";

        [Command("eco station remove", "Удалить ближайшую станцию в радиусе (м) вместе с зоной: !eco station remove <метры>, повтор — подтверждение")]
        [Permission(MyPromoteLevel.Admin)]
        public void RemoveNearestStation(int meters)
        {
            RunOnGameThread(() =>
            {
                if (meters <= 0)
                {
                    Respond("Укажите радиус в метрах больше нуля.");
                    return;
                }
                if (!FindNearestStation(meters, out MyFaction faction, out IMyFactionStation station, out string description))
                    return;

                if (!Confirmed("remove " + meters, new[] { station.Id }))
                {
                    Respond($"Будет удалена станция {description}, вместе с гридом и зоной.\nПовторите !eco station remove {meters} в течение {pendingRemovals.Seconds} секунд для подтверждения.");
                    return;
                }
                if (!RemoveStation(faction, station))
                {
                    RuSpaceToolsPlugin.Log.Warn($"eco station remove: {CallerForLog} could not remove station {station.Id} {description}: game fields not found");
                    Respond("Не удалось удалить станцию: внутренние поля игры изменились, плагин нужно обновить.");
                    return;
                }
                RuSpaceToolsPlugin.Log.Info($"eco station remove: {CallerForLog} removed station {station.Id} {description}");
                Respond($"Станция {description} удалена." + RejoinNote);
            });
        }

        [Command("eco station info", "Подробности о ближайшей станции: !eco station info [метры]")]
        [Permission(MyPromoteLevel.Admin)]
        public void StationInfo(int meters = 0)
        {
            RunOnGameThread(() =>
            {
                if (!FindNearestStation(meters, out MyFaction faction, out IMyFactionStation station, out string description))
                    return;

                var sb = new StringBuilder();
                sb.AppendLine($"Фракция: [{faction.Tag}] {faction.Name} — {FactionTypeName(faction)}");
                sb.Append($"Тип: {StationTypeName(station.Type)}");
                if (station.IsDeepSpaceStation)
                    sb.Append(", глубокий космос");
                if (station is MyFactionStation withAtmosphere && withAtmosphere.IsOnPlanetWithAtmosphere)
                    sb.Append(", планета с атмосферой");
                sb.AppendLine();
                sb.AppendLine($"Id станции: {station.Id}");
                sb.AppendLine($"Префаб: {station.PrefabName}");
                sb.AppendLine($"GPS:{StationName(station)}:{station.Position.X:0}:{station.Position.Y:0}:{station.Position.Z:0}:");

                if (station.StationEntityId != 0 && MyEntities.TryGetEntityById(station.StationEntityId, out MyCubeGrid grid))
                    sb.AppendLine($"Грид: заспавнен, {grid.DisplayName}, блоков {grid.BlocksCount}");
                else
                    sb.AppendLine("Грид: не заспавнен (появится, когда рядом окажется игрок)");
                bool hasZone = station is MyFactionStation withZone && MyEntities.TryGetEntityById(withZone.SafeZoneEntityId, out MySafeZone _);
                sb.AppendLine("Безопасная зона: " + (hasZone ? "есть" : "нет"));

                if (station is MyFactionStation factionStation)
                {
                    int offers = factionStation.StoreItems.Count(i => i.StoreItemType == StoreItemTypes.Offer);
                    int orders = factionStation.StoreItems.Count(i => i.StoreItemType == StoreItemTypes.Order);
                    sb.AppendLine($"Магазин: продаёт {offers}, покупает {orders}" + (offers + orders == 0 ? " — пусто до следующего тика экономики или !eco refresh" : ""));
                }
                // ListReader wraps a missing list as an empty one
                int contracts = MySession.Static.GetComponent<MySessionComponentContractSystem>()?.GetAvailableContractsForFactionStation(station.Id).Count ?? 0;
                sb.AppendLine($"Доступных контрактов: {contracts}");

                Reply(description, sb.ToString());
            });
        }

        [Command("eco station respawn", "Пересоздать грид ближайшей станции из префаба: !eco station respawn [метры], повтор — подтверждение")]
        [Permission(MyPromoteLevel.Admin)]
        public void RespawnNearestStation(int meters = 0)
        {
            RunOnGameThread(() =>
            {
                if (!FindNearestStation(meters, out MyFaction _, out IMyFactionStation station, out string description))
                    return;
                if (!(station is MyFactionStation factionStation))
                {
                    Respond("Эту станцию пересоздать нельзя: она не из ванильной экономики.");
                    return;
                }

                string command = "!eco station respawn" + (meters > 0 ? " " + meters : "");
                if (!Confirmed(command, new[] { station.Id }))
                {
                    Respond($"Грид станции {description} будет удалён и создан заново из префаба {station.PrefabName}, вместе с зоной. Всё, что игроки достроили на станции, пропадёт; магазин и контракты останутся.\nПовторите {command} в течение {pendingRemovals.Seconds} секунд для подтверждения.");
                    return;
                }
                if (!RespawnStation(factionStation, out bool spawning))
                {
                    RuSpaceToolsPlugin.Log.Warn($"eco station respawn: {CallerForLog} could not respawn station {station.Id} {description}: game fields not found");
                    Respond("Не удалось пересоздать станцию: внутренние поля игры изменились, плагин нужно обновить.");
                    return;
                }
                RuSpaceToolsPlugin.Log.Info($"eco station respawn: {CallerForLog} respawned station {station.Id} {description} from {station.PrefabName}, spawning now: {spawning}");
                Respond($"Грид станции {description} удалён, " + (spawning ? "новый спавнится." : "новый появится, когда рядом окажется игрок."));
            });
        }

        // the type argument of clear; deep space stations are space stations with the deep flag
        private static bool MatchesType(IMyFactionStation station, string type)
        {
            switch (type)
            {
                case null: return true;
                case "deep": return station.IsDeepSpaceStation;
                case "space": return station.Type == MyStationTypeEnum.SpaceStation && !station.IsDeepSpaceStation;
                case "orbital": return station.Type == MyStationTypeEnum.OrbitalStation;
                case "outpost": return station.Type == MyStationTypeEnum.Outpost;
                default: return false;
            }
        }

        private static string TypeFilterName(string type)
        {
            switch (type)
            {
                case "deep": return "в глубоком космосе";
                case "space": return "космические (не глубокие)";
                case "orbital": return "орбитальные";
                case "outpost": return "на планетах";
                default: return "все";
            }
        }

        [Command("eco station clear", "Удалить станции фракции или всех фракций: !eco station clear <тег|all> [deep|space|orbital|outpost], повтор — подтверждение")]
        [Permission(MyPromoteLevel.Admin)]
        public void RemoveAllStations(string tag, string type = null)
        {
            RunOnGameThread(() =>
            {
                type = type?.ToLower();
                if (type != null && type != "deep" && type != "space" && type != "orbital" && type != "outpost")
                {
                    Respond($"Неизвестный тип {type}. Типы: deep, space, orbital, outpost.");
                    return;
                }

                List<MyFaction> factions;
                string target;
                if (tag.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    factions = MySession.Static.Factions.Select(pair => pair.Value).ToList();
                    target = "all";
                }
                else if (MySession.Static.Factions.TryGetFactionByTag(tag) is MyFaction faction)
                {
                    factions = new List<MyFaction> { faction };
                    target = faction.Tag;
                }
                else
                {
                    Respond($"Фракция с тегом {tag} не найдена.");
                    return;
                }

                List<(MyFaction Faction, IMyFactionStation Station)> stations = factions
                    .SelectMany(f => f.Stations.Where(s => MatchesType(s, type)).Select(s => (f, s)))
                    .ToList();
                string scope = (target == "all" ? "всех фракций" : $"фракции [{target}]") + (type == null ? "" : $", тип: {TypeFilterName(type)}");
                if (stations.Count == 0)
                {
                    Respond($"Станций не найдено ({scope}).");
                    return;
                }

                string command = $"!eco station clear {target}" + (type == null ? "" : " " + type);
                if (!Confirmed(command, stations.Select(s => s.Station.Id)))
                {
                    string byFaction = string.Join(", ", stations.GroupBy(s => s.Faction.Tag).OrderBy(g => g.Key).Select(g => $"[{g.Key}] {g.Count()}"));
                    string byType = string.Join(", ", stations.GroupBy(s => s.Station.Type).Select(g => $"{StationTypeName(g.Key)}: {g.Count()}"));
                    Respond($"Будут удалены станции {scope}: {stations.Count}, вместе с гридами и зонами.\nПо фракциям: {byFaction}\nПо типам: {byType}\nПовторите {command} в течение {pendingRemovals.Seconds} секунд для подтверждения.");
                    return;
                }
                int removed = stations.Count(s => RemoveStation(s.Faction, s.Station));
                RuSpaceToolsPlugin.Log.Info($"eco station clear: {CallerForLog} removed {removed} of {stations.Count} stations ({scope}): "
                    + string.Join(", ", stations.Select(s => $"{s.Station.Id} [{s.Faction.Tag}] {StationName(s.Station)}")));
                if (removed < stations.Count)
                {
                    RuSpaceToolsPlugin.Log.Warn($"eco station clear: {stations.Count - removed} stations not removed: game fields not found");
                    Respond($"Удалено станций: {removed} из {stations.Count}: внутренние поля игры изменились, плагин нужно обновить.");
                }
                else
                    Respond($"Удалено станций ({scope}): {removed}." + RejoinNote);
            });
        }

        private static void AppendTypeCounts(StringBuilder sb, List<IMyFactionStation> stations)
        {
            sb.AppendLine($"  космических: {stations.Count(s => s.Type == MyStationTypeEnum.SpaceStation)}, из них в глубоком космосе: {stations.Count(s => s.IsDeepSpaceStation)}");
            sb.AppendLine($"  орбитальных: {stations.Count(s => s.Type == MyStationTypeEnum.OrbitalStation)}");
            sb.AppendLine($"  на планетах: {stations.Count(s => s.Type == MyStationTypeEnum.Outpost)}");
            int mining = stations.Count(s => s.Type == MyStationTypeEnum.MiningStation);
            if (mining > 0)
                sb.AppendLine($"  шахтёрских: {mining}");
        }

        [Command("eco factions","Список NPC-фракций экономики: тег, тип, число станций")]
        [Permission(MyPromoteLevel.Admin)]
        public void ListFactions()
        {
            RunOnGameThread(() =>
            {
                List<MyFaction> factions = EconomyFactions().ToList();
                if (factions.Count == 0)
                {
                    Respond("В мире нет NPC-фракций экономики.");
                    return;
                }
                List<IMyFactionStation> stations = factions.SelectMany(f => f.Stations).ToList();
                var sb = new StringBuilder();
                sb.AppendLine($"Фракций: {factions.Count}, станций: {stations.Count}");
                AppendTypeCounts(sb, stations);
                sb.AppendLine();
                foreach (MyFaction faction in factions)
                    sb.AppendLine($"[{faction.Tag}] {faction.Name} — {FactionTypeName(faction)}, станций: {faction.Stations.Count}");
                Reply("Фракции экономики", sb.ToString());
            });
        }

        // a prefab name with a note when !eco station place can't use it
        private static string PrefabWithNote(string prefabName)
        {
            MyPrefabDefinition prefab = MyDefinitionManager.Static.GetPrefabDefinition(prefabName);
            if (prefab == null)
                return prefabName + " (не найден)";
            int grids = prefab.CubeGrids?.Length ?? 0;
            return grids == 1 ? prefabName : $"{prefabName} (гридов: {grids}, не годится)";
        }

        [Command("eco prefabs", "Префабы станций из определений игры и модов: !eco prefabs [space|orbital|outpost]")]
        [Permission(MyPromoteLevel.Admin)]
        public void ListPrefabs(string type = null)
        {
            RunOnGameThread(() =>
            {
                var types = new List<MyStationTypeEnum>();
                switch (type?.ToLower())
                {
                    case null: types.AddRange(new[] { MyStationTypeEnum.SpaceStation, MyStationTypeEnum.OrbitalStation, MyStationTypeEnum.Outpost }); break;
                    case "space": types.Add(MyStationTypeEnum.SpaceStation); break;
                    case "orbital": types.Add(MyStationTypeEnum.OrbitalStation); break;
                    case "outpost": types.Add(MyStationTypeEnum.Outpost); break;
                    default:
                        Respond($"Неизвестный тип {type}. Типы: space, orbital, outpost.");
                        return;
                }

                var sb = new StringBuilder();
                foreach (MyStationTypeEnum stationType in types)
                {
                    MyStationsListDefinition list = StationsList(stationType);
                    sb.AppendLine($"== {StationTypeName(stationType)} ({list?.Id.SubtypeName ?? "нет определения"}) ==");
                    if (list == null)
                        continue;
                    sb.AppendLine("Общий список: " + (list.StationNames == null || list.StationNames.Count == 0 ? "пусто" : string.Join(", ", list.StationNames.Select(n => PrefabWithNote(n.ToString())))));
                    if (list.StationPrefabsPerFactionType != null)
                    {
                        foreach (KeyValuePair<string, List<MyStringId>> pair in list.StationPrefabsPerFactionType.OrderBy(p => p.Key))
                            sb.AppendLine($"  {pair.Key}: " + string.Join(", ", (pair.Value ?? new List<MyStringId>()).Select(n => PrefabWithNote(n.ToString()))));
                    }
                    sb.AppendLine();
                }
                sb.Append("Без префаба !eco station place берёт случайный из списка типа фракции, если он есть, иначе из общего. Указать можно любой префаб из одного грида.");
                Reply("Префабы станций", sb.ToString());
            });
        }

        [Command("eco types","Типы NPC-фракций экономики: число фракций и станций каждого типа")]
        [Permission(MyPromoteLevel.Admin)]
        public void ListFactionTypes()
        {
            RunOnGameThread(() =>
            {
                List<IGrouping<string, MyFaction>> types = EconomyFactions().GroupBy(f => f.FactionTypeString).OrderBy(g => g.Key).ToList();
                if (types.Count == 0)
                {
                    Respond("В мире нет NPC-фракций экономики.");
                    return;
                }
                var sb = new StringBuilder();
                foreach (IGrouping<string, MyFaction> type in types)
                    sb.AppendLine($"{FactionTypeName(type.First())}: фракций {type.Count()}, станций {type.Sum(f => f.Stations.Count)} — {string.Join(", ", type.Select(f => f.Tag))}");
                Reply("Типы фракций экономики", sb.ToString());
            });
        }

        [Command("eco stations","Станции NPC-фракции экономики: !eco stations <тег>")]
        [Permission(MyPromoteLevel.Admin)]
        public void ListStations(string tag)
        {
            RunOnGameThread(() =>
            {
                if (!(MySession.Static.Factions.TryGetFactionByTag(tag) is MyFaction faction) || !IsEconomyFaction(faction))
                {
                    Respond($"NPC-фракция экономики с тегом {tag} не найдена. Список: !eco factions");
                    return;
                }

                List<IMyFactionStation> stations = faction.Stations.OrderBy(s => s.Type).ThenBy(StationName).ToList();
                Vector3D? playerPosition = Context.Player?.Character?.GetPosition();

                var sb = new StringBuilder();
                sb.AppendLine($"Станций: {stations.Count}");
                AppendTypeCounts(sb, stations);
                sb.AppendLine();

                foreach (IMyFactionStation station in stations)
                {
                    sb.Append(StationName(station) + " — " + StationTypeName(station.Type));
                    if (station.IsDeepSpaceStation)
                        sb.Append(", глубокий космос");
                    if (playerPosition.HasValue)
                        sb.Append($", {Vector3D.Distance(playerPosition.Value, station.Position) / 1000:0.#} км");
                    if (station.StationEntityId != 0 && MyAPIGateway.Entities.EntityExists(station.StationEntityId))
                        sb.Append(", заспавнена");
                    sb.AppendLine();
                }
                Reply($"[{faction.Tag}] {faction.Name} — {FactionTypeName(faction)}", sb.ToString());
            });
        }

        private const double PlaceDistance = 500;
        private const double OutpostMaxAltitude = 1000;
        private const double MinGridDistance = 1000;
        private const double MinStationSpacing = 5000;

        [Command("eco station place", "Поставить станцию NPC-фракции в 500 м по направлению взгляда: !eco station place <тег> [префаб]")]
        [Permission(MyPromoteLevel.Admin)]
        public void PlaceStation(string tag, string prefab = null)
        {
            RunOnGameThread(() =>
            {
                IMyCharacter character = Context.Player?.Character;
                if (character == null)
                {
                    Respond("Команду нужно выполнять из игры, находясь в персонаже.");
                    return;
                }
                if (!(MySession.Static.Factions.TryGetFactionByTag(tag) is MyFaction faction) || !IsEconomyFaction(faction))
                {
                    Respond($"NPC-фракция экономики с тегом {tag} не найдена. Список: !eco factions");
                    return;
                }

                // the type follows the place: out of gravity a space station, near the ground an outpost, above it an orbital station
                Vector3D playerPosition = character.GetPosition();
                MatrixD head = character.GetHeadMatrix(true, true, false);
                Vector3D position = head.Translation + head.Forward * PlaceDistance;
                MyPlanet planet = MyGravityProviderSystem.CalculateNaturalGravityInPoint(playerPosition).LengthSquared() > 0
                    ? MyGamePruningStructure.GetClosestPlanet(playerPosition)
                    : null;
                MyStationTypeEnum type = MyStationTypeEnum.SpaceStation;
                if (planet != null)
                {
                    Vector3D center = planet.PositionComp.GetPosition();
                    double altitude = Vector3D.Distance(playerPosition, center) - Vector3D.Distance(planet.GetClosestSurfacePointGlobal(playerPosition), center);
                    type = altitude < OutpostMaxAltitude ? MyStationTypeEnum.Outpost : MyStationTypeEnum.OrbitalStation;
                }

                MyStationsListDefinition list = StationsList(type);
                if (list == null)
                {
                    Respond($"В игре нет списка станций для типа {type}.");
                    return;
                }
                string prefabName = prefab ?? RandomPrefab(list, faction);
                MyPrefabDefinition prefabDefinition = MyDefinitionManager.Static.GetPrefabDefinition(prefabName);
                if (prefabDefinition == null)
                {
                    Respond($"Префаб {prefabName} не найден.");
                    return;
                }
                // the vanilla spawn callback registers the station only when the prefab gives exactly one grid
                if (prefabDefinition.CubeGrids == null || prefabDefinition.CubeGrids.Length != 1)
                {
                    Respond($"Префаб {prefabName} состоит из {prefabDefinition.CubeGrids?.Length ?? 0} гридов, станцией может быть только префаб из одного грида.");
                    return;
                }

                Vector3? up = null, forward = null;
                if (type == MyStationTypeEnum.Outpost)
                {
                    BoundingBox? box = MyPlanetSurfacePlacement.ComputePrefabBoundingBox(prefabName);
                    if (!box.HasValue || !MyPlanetSurfacePlacement.TryGetPlacementMatrix(planet, planet.GetClosestSurfacePointGlobal(position), box.Value, default(Sandbox.Definitions.PlanetaryInstallationSettings), out MatrixD placement))
                    {
                        Respond("Не удалось поставить станцию на поверхность: слишком крутой склон или препятствия. Попробуйте посмотреть в другое место.");
                        return;
                    }
                    up = placement.Up;
                    forward = placement.Forward;
                    position = placement.Translation - placement.Up * 0.25;   // as MyStationGenerator.PlaceRandomStation_Outpost
                }
                else if (type == MyStationTypeEnum.OrbitalStation)
                {
                    up = Vector3.Normalize(position - planet.PositionComp.GetPosition());
                }

                foreach (KeyValuePair<long, MyFaction> pair in MySession.Static.Factions)
                {
                    IMyFactionStation near = pair.Value.Stations.FirstOrDefault(s => Vector3D.Distance(s.Position, position) < MinStationSpacing);
                    if (near != null)
                    {
                        Respond($"До станции [{pair.Value.Tag}] {StationName(near)} {Vector3D.Distance(near.Position, position):0} м, нужно не меньше {MinStationSpacing:0} м.");
                        return;
                    }
                }
                var sphere = new BoundingSphereD(position, MinGridDistance);
                List<MyEntity> entities = MyEntities.GetTopMostEntitiesInSphere(ref sphere);
                // asteroids don't block: the query compares bounding boxes, and an asteroid's box reaches far beyond its rock
                MyEntity blocking = entities.FirstOrDefault(e => e is MyCubeGrid);
                entities.Clear();
                if (blocking != null)
                {
                    Respond($"В радиусе {MinGridDistance:0} м от места станции есть грид {blocking.DisplayName} ({Vector3D.Distance(blocking.PositionComp.GetPosition(), position):0} м). Выберите свободное место.");
                    return;
                }

                bool deep = type == MyStationTypeEnum.SpaceStation && position.Length() > MySession.Static.Settings.StationsDistanceOuterRadiusStart;
                var station = new MyFactionStation(MyEntityIdentifier.AllocateId(MyEntityIdentifier.ID_OBJECT_TYPE.STATION), FreeStationName(list, faction), position, type, faction, prefabName, list.GeneratedItemsContainerType, up, forward, deep);
                if (type == MyStationTypeEnum.Outpost)
                    station.IsOnPlanetWithAtmosphere = planet.HasAtmosphere;
                faction.AddStation(station);
                bool spawning = TrySpawnNow(station, list);
                RuSpaceToolsPlugin.Log.Info($"eco station place: {CallerForLog} placed station {station.Id} [{faction.Tag}] {StationName(station)}, "
                    + $"{type}, prefab {prefabName}, at {Vector3D.Round(position, 0)}, spawning now: {spawning}");

                Respond($"Станция [{faction.Tag}] {StationName(station)} поставлена: {StationTypeName(type)}{(deep ? ", глубокий космос" : "")}, префаб {prefabName}, {Vector3D.Distance(playerPosition, position):0} м от вас.\n"
                    + (spawning ? "Грид станции спавнится." : "Грид появится, когда рядом окажется игрок.")
                    + $"\nМагазин пока пуст: товары появятся со следующим тиком экономики (раз в {MySession.Static.Settings.EconomyTickInSeconds / 60} мин) или сразу после !eco refresh.");
            });
        }

        // Same as the vanilla debug economy screen: "Reset Economy Shops" then "Update Economy".
        // The forced tick runs on the next frame: new offers, orders and contracts, then the timer restarts on server and clients.
        [Command("eco refresh", "Заменить товары всех станций и сбросить таймер экономики")]
        [Permission(MyPromoteLevel.Admin)]
        public void RefreshStores()
        {
            RunOnGameThread(() =>
            {
                MySessionComponentEconomy economy = MySession.Static.GetComponent<MySessionComponentEconomy>();
                if (economy == null || !MySession.Static.Settings.EnableEconomy)
                {
                    Respond("Экономика в мире выключена.");
                    return;
                }

                int stations = 0;
                foreach (KeyValuePair<long, MyFaction> pair in MySession.Static.Factions)
                {
                    foreach (IMyFactionStation station in pair.Value.Stations)
                    {
                        if (station is MyFactionStation factionStation)
                        {
                            factionStation.StoreItems.Clear();
                            stations++;
                        }
                    }
                }
                economy.ForceEconomyTick();
                RuSpaceToolsPlugin.Log.Info($"eco refresh: {CallerForLog} cleared the goods of {stations} stations and forced an economy tick");
                Respond($"Товары {stations} станций очищены, внеплановый тик экономики запущен: новые товары и контракты появятся через секунду, таймер сброшен.\nУ игроков с открытым магазином данные обновятся после повторного открытия.");
            });
        }

        // Removes the player's marks this command made ("[Type][TAG] name") whose station is gone, refreshes the name and
        // colour of the rest and adds the missing ones.
        // With a center only marks and stations within radius meters of it are touched.
        private static void SyncStationGps(long identityId, Vector3D? center, double radius, ref int added, ref int skipped, ref int updated, ref int removed)
        {
            Func<Vector3D, bool> inRange = coords => center == null || Vector3D.DistanceSquared(center.Value, coords) <= radius * radius;
            List<Vector3D> stationCoords = EconomyFactions().SelectMany(f => f.Stations).Select(s => Vector3D.Round(s.Position, 0)).ToList();
            // a copy: the game hands out a shared list
            List<IMyGps> existing = MyAPIGateway.Session.GPS.GetGpsList(identityId).ToList();

            foreach (IMyGps gps in existing.Where(g => StationGpsName.IsMatch(g.Name ?? "") && inRange(g.Coords) && !stationCoords.Any(c => Vector3D.DistanceSquared(g.Coords, c) < 1)).ToList())
            {
                MyAPIGateway.Session.GPS.RemoveGps(identityId, gps);
                existing.Remove(gps);
                removed++;
            }

            foreach (MyFaction faction in EconomyFactions())
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    Vector3D coords = Vector3D.Round(station.Position, 0);
                    if (!inRange(coords))
                        continue;
                    string name = $"[{faction.FactionTypeString}][{faction.Tag}] {StationName(station)}";
                    Color color = StationGpsColor(faction);
                    // only our own mark counts: contracts and the market screen put their GPS exactly on the station too
                    IMyGps gps = existing.FirstOrDefault(g => StationGpsName.IsMatch(g.Name ?? "") && Vector3D.DistanceSquared(g.Coords, coords) < 1);
                    if (gps != null)
                    {
                        // marks given earlier: "[TAG][Type]" order, all orange; the player's HUD choice stays
                        if (gps.Name == name && gps.GPSColor == color)
                        {
                            skipped++;
                            continue;
                        }
                        gps.Name = name;
                        gps.GPSColor = color;
                        MyAPIGateway.Session.GPS.ModifyGps(identityId, gps);
                        updated++;
                        continue;
                    }
                    gps = MyAPIGateway.Session.GPS.Create(name, "", coords, true);
                    gps.GPSColor = color;
                    MyAPIGateway.Session.GPS.AddGps(identityId, gps);
                    added++;
                }
            }
        }

        [Command("eco gps","GPS-метки всех станций экономики игроку или всем: !eco gps [игрок|all] [радиус в м от персонажа]")]
        [Permission(MyPromoteLevel.Admin)]
        public void AddStationGps(string player = null, string radiusText = null)
        {
            RunOnGameThread(() =>
            {
                // "!eco gps 5000": a lone number that is no player's name or id is the radius for yourself
                if (radiusText == null && player != null && double.TryParse(player, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                    && Players.Find(player) == null)
                {
                    radiusText = player;
                    player = null;
                }
                double radius = 0;
                if (radiusText != null && (!double.TryParse(radiusText, NumberStyles.Float, CultureInfo.InvariantCulture, out radius) || radius <= 0))
                {
                    Respond($"Неверный радиус: {radiusText}. Укажите число метров больше 0.");
                    return;
                }

                List<IMyIdentity> identities = GpsRecipients(player, "!eco gps <игрок|all> [радиус]");
                if (identities == null)
                    return;

                int added = 0, skipped = 0, updated = 0, removed = 0, noCharacter = 0;
                foreach (IMyIdentity identity in identities)
                {
                    Vector3D? center = null;
                    if (radiusText != null)
                    {
                        // the radius is measured from each player's own character; without one there is nothing to measure from
                        MyCharacter character = (identity as MyIdentity)?.Character;
                        if (character == null || character.MarkedForClose)
                        {
                            noCharacter++;
                            continue;
                        }
                        center = character.PositionComp.GetPosition();
                    }
                    SyncStationGps(identity.IdentityId, center, radius, ref added, ref skipped, ref updated, ref removed);
                }
                string who = identities.Count == 1 ? identities[0].DisplayName : $"Игроков: {identities.Count}";
                string range = radiusText != null ? $" в радиусе {radius:0.#} м от персонажа" : "";
                Respond($"{who}{range}: добавлено меток {added}, обновлено {updated}, уже были {skipped}, удалено меток несуществующих станций {removed}."
                    + (noCharacter > 0 ? $" Пропущено без персонажа в мире: {noCharacter}." : ""));
            });
        }
    }
}
