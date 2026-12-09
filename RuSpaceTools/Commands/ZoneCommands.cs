using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // Admin safe zone commands: !zone list, info, create, remove.
    public class ZoneCommands : PluginCommandModule
    {
        // the zone waiting for the confirming !zone remove
        private static readonly Confirmations<long> pendingRemovals = new Confirmations<long>("zone remove", 10);

        // All zones, nearest to the caller first (from the console by id); !zone list numbers them in this order.
        private List<MySafeZone> ZonesInOrder()
        {
            Vector3D? position = Context.Player?.Character?.GetPosition();
            List<MySafeZone> zones = MySessionComponentSafeZones.SafeZones.ToList();
            return position == null
                ? zones.OrderBy(z => z.EntityId).ToList()
                : zones.OrderBy(z => Vector3D.DistanceSquared(z.PositionComp.GetPosition(), position.Value)).ToList();
        }

        // The zone by its !zone list number, or without one the zone the caller stands in; replies and returns null when there is none.
        private MySafeZone FindZone(int number)
        {
            List<MySafeZone> zones = ZonesInOrder();
            if (number != 0)
            {
                if (number < 1 || number > zones.Count)
                {
                    Respond($"Нет зоны с номером {number}. Номера показывает !zone list.");
                    return null;
                }
                return zones[number - 1];
            }
            Vector3D? position = Context.Player?.Character?.GetPosition();
            if (position == null)
            {
                Respond("Из консоли укажите номер зоны из !zone list.");
                return null;
            }
            // the nearest first, so of nested zones the inner one is usually taken
            MySafeZone zone = zones.FirstOrDefault(z => z.Contains(position.Value));
            if (zone == null)
                Respond("Вы не в безопасной зоне. Встаньте в неё или укажите номер из !zone list.");
            return zone;
        }

        private static MyFactionStation ZoneStation(MySafeZone zone, out MyFaction faction)
        {
            foreach (MyFaction f in MySession.Static.Factions.Select(pair => pair.Value))
            {
                foreach (MyFactionStation station in f.Stations.OfType<MyFactionStation>())
                {
                    if (station.SafeZoneEntityId == zone.EntityId)
                    {
                        faction = f;
                        return station;
                    }
                }
            }
            faction = null;
            return null;
        }

        private static string IdentityName(long identityId)
        {
            return MySession.Static.Players.TryGetIdentity(identityId)?.DisplayName ?? (identityId == 0 ? "никто" : identityId.ToString());
        }

        // what the zone belongs to: an economy station, a safe zone block or nothing (made by an admin)
        private static string ZoneOwner(MySafeZone zone)
        {
            MyFactionStation station = ZoneStation(zone, out MyFaction faction);
            if (station != null)
                return $"станция экономики [{faction.Tag}] {StationCommands.StationName(station)}";
            if (zone.SafeZoneBlockId == 0)
                return "без блока";
            if (!MyEntities.TryGetEntityById(zone.SafeZoneBlockId, out MyCubeBlock block))
                return "блок не найден";
            return $"блок «{block.DisplayNameText}» на «{block.CubeGrid.DisplayName}», владелец {IdentityName(block.OwnerId)}";
        }

        private static string ZoneSize(MySafeZone zone)
        {
            return zone.Shape == MySafeZoneShape.Sphere
                ? $"сфера R {zone.Radius:0} м"
                : $"куб {zone.Size.X:0}x{zone.Size.Y:0}x{zone.Size.Z:0} м";
        }

        private string ZoneLine(MySafeZone zone)
        {
            Vector3D? position = Context.Player?.Character?.GetPosition();
            string distance = position == null ? "" : $"{Vector3D.Distance(position.Value, zone.PositionComp.GetPosition()) / 1000:0.#} км, ";
            return $"{distance}{ZoneSize(zone)}, {(zone.Enabled ? "включена" : "выключена")}, {ZoneOwner(zone)}";
        }

        private static string AccessName(MySafeZoneAccess access)
        {
            return access == MySafeZoneAccess.Whitelist ? "белый список" : "чёрный список";
        }

        [Command("zone list", "Все безопасные зоны мира, ближайшие первыми, с номерами для !zone info и !zone remove")]
        [Permission(MyPromoteLevel.Admin)]
        public void ZoneList()
        {
            RunOnGameThread(() =>
            {
                List<MySafeZone> zones = ZonesInOrder();
                if (zones.Count == 0)
                {
                    Respond("В мире нет безопасных зон.");
                    return;
                }
                var sb = new StringBuilder();
                for (int i = 0; i < zones.Count; i++)
                    sb.AppendLine($"{i + 1}. {ZoneLine(zones[i])}");
                Reply($"Безопасные зоны: {zones.Count}", sb.ToString());
            });
        }

        [Command("zone info", "Подробно о безопасной зоне, в которой вы стоите, или о зоне по номеру из !zone list: !zone info [номер]")]
        [Permission(MyPromoteLevel.Admin)]
        public void ZoneInfo(int number = 0)
        {
            RunOnGameThread(() =>
            {
                MySafeZone zone = FindZone(number);
                if (zone == null)
                    return;
                Vector3D center = zone.PositionComp.GetPosition();
                var sb = new StringBuilder();
                sb.AppendLine(ZoneLine(zone));
                sb.AppendLine($"Центр: GPS:Зона:{center.X:0}:{center.Y:0}:{center.Z:0}:");
                sb.AppendLine($"Видимая: {(((MyObjectBuilder_SafeZone)zone.GetObjectBuilder()).IsVisible ? "да" : "нет")}, EntityId {zone.EntityId}");
                sb.AppendLine($"Разрешено всем: {(zone.AllowedActions == 0 ? "ничего" : zone.AllowedActions.ToString())}");
                sb.AppendLine($"Игроки ({AccessName(zone.AccessTypePlayers)}): " + (zone.Players.Count == 0 ? "—" : string.Join(", ", zone.Players.Select(IdentityName))));
                sb.AppendLine($"Фракции ({AccessName(zone.AccessTypeFactions)}): " + (zone.Factions.Count == 0 ? "—" : string.Join(", ", zone.Factions.Select(f => f.Tag))));
                sb.AppendLine($"Гриды ({AccessName(zone.AccessTypeGrids)}): " + (zone.Entities.Count == 0 ? "—"
                    : string.Join(", ", zone.Entities.Select(id => MyEntities.TryGetEntityById(id, out MyCubeGrid grid) ? grid.DisplayName : id.ToString()))));
                sb.AppendLine($"Предметы на земле: {AccessName(zone.AccessTypeFloatingObjects)}");
                sb.AppendLine($"Гридов внутри: {zone.GetGridsInside().Count}");
                Reply("Безопасная зона", sb.ToString());
            });
        }

        [Command("zone create", "Создать безопасную зону-сферу вокруг грида, на который вы смотрите, или вокруг себя: !zone create <радиус>")]
        [Permission(MyPromoteLevel.Admin)]
        public void ZoneCreate(int radius)
        {
            RunOnGameThread(() =>
            {
                IMyCharacter character = Context.Player?.Character;
                if (character == null)
                {
                    Respond("Команду нужно выполнять из игры, находясь в персонаже.");
                    return;
                }
                if (radius < MySafeZone.MIN_RADIUS || radius > MySafeZone.MAX_RADIUS)
                {
                    Respond($"Радиус должен быть от {MySafeZone.MIN_RADIUS:0} до {MySafeZone.MAX_RADIUS:0} м: больше игра не позволяет.");
                    return;
                }
                MyCubeGrid grid = Grids.LookAtGrid(character);
                Vector3D center = grid?.PositionComp.WorldAABB.Center ?? character.GetPosition();

                // as an economy station zone: anyone may enter (empty black lists, so nobody is pushed out), nothing is allowed inside;
                // the lists and the allowed actions can be changed in the admin menu (Alt+F10)
                BoundingSphereD sphere = new BoundingSphereD(center, radius);
                List<MySafeZone> overlapping = ZonesInOrder().Where(z => !z.Contains(sphere, ContainmentType.Disjoint)).ToList();
                var zone = (MySafeZone)MySessionComponentSafeZones.CrateSafeZone(MatrixD.CreateWorld(center), MySafeZoneShape.Sphere, MySafeZoneAccess.Blacklist,
                    null, null, radius, enable: true, color: Color.SkyBlue.ToVector3());

                string around = grid != null ? $"вокруг «{grid.DisplayName}»" : "вокруг вас";
                var sb = new StringBuilder($"Безопасная зона радиусом {radius} м создана {around}. Пускает всех, внутри ничего не разрешено; настройки — в меню администратора.");
                if (grid != null && sphere.Contains(grid.PositionComp.WorldAABB) != ContainmentType.Contains)
                    sb.Append($"\nВнимание: грид не помещается в зону целиком, его радиус около {grid.PositionComp.WorldVolume.Radius:0} м.");
                if (overlapping.Count > 0)
                    sb.Append($"\nВнимание: зона пересекается с другими зонами ({overlapping.Count}): " + string.Join("; ", overlapping.Select(ZoneLine)) + ".");
                Respond(sb.ToString());
                RuSpaceToolsPlugin.Log.Info($"zone create: {CallerForLog} created safe zone {zone.EntityId}, radius {radius} m, {around} at {center}");
            });
        }

        [Command("zone remove", "Удалить безопасную зону, в которой вы стоите, или зону по номеру из !zone list, повтор в течение 10 секунд — подтверждение: !zone remove [номер]")]
        [Permission(MyPromoteLevel.Admin)]
        public void ZoneRemove(int number = 0)
        {
            RunOnGameThread(() =>
            {
                MySafeZone zone = FindZone(number);
                if (zone == null)
                    return;
                // the station module finds its zone to despawn the station grid: without the zone the grid would stay for good
                if (ZoneStation(zone, out _) != null)
                {
                    Respond("Это зона станции экономики: её удаляет игра вместе со станцией. Для станций есть !eco station remove.");
                    return;
                }

                string description = ZoneLine(zone);
                if (!pendingRemovals.Confirm(CallerId, zone.EntityId))
                {
                    Respond($"Будет удалена зона: {description}. Повторите команду для подтверждения в течение {pendingRemovals.Seconds} секунд.");
                    return;
                }

                // A block's zone goes by turning the block off: vanilla then removes the zone itself, as on a power loss,
                // keeping its settings and the paid time for when the block is turned on again.
                string note = "";
                if (zone.SafeZoneBlockId != 0 && MyEntities.TryGetEntityById(zone.SafeZoneBlockId, out MyFunctionalBlock block))
                {
                    block.Enabled = false;
                    note = $" Блок «{block.DisplayNameText}» выключен: если его включат, зона с оплаченным временем появится снова." +
                        (block.CubeGrid.IsNpcSpawnedGrid ? " На NPC-гриде игра может создать зону заново при загрузке грида." : "");
                }
                if (!zone.MarkedForClose)
                    zone.Close();

                Respond($"Зона удалена: {description}.{note}");
                RuSpaceToolsPlugin.Log.Info($"zone remove: {CallerForLog} removed safe zone {zone.EntityId}: {description}");
            });
        }
    }
}
