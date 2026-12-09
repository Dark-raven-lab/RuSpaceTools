using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // !fixrespawn: makes the player's respawn ship an ordinary grid, so the game doesn't delete it on the next respawn.
    public class FixRespawnCommand : PluginCommandModule
    {
        private static readonly Cooldowns cooldowns = new Cooldowns();

        [Command("fixrespawn", "Сделать свой респаун-корабль, на который вы смотрите или в кокпите которого сидите, обычным гридом, чтобы игра его не удалила")]
        [Permission(MyPromoteLevel.None)]
        public void FixRespawn()
        {
            if (!Enabled(Config.FixRespawn) || !HasCharacter())
                return;
            // world setting off: the game never deletes respawn ships, nothing to release
            if (!MySession.Static.Settings.RespawnShipDelete)
            {
                Respond("Удаление респаун-кораблей на сервере отключено, команда не нужна.");
                return;
            }
            long playerId = Context.Player.IdentityId;
            int wait = cooldowns.SecondsLeft(playerId);
            if (wait > 0)
            {
                Respond($"Команда будет доступна через {wait} сек.");
                return;
            }

            // The game deletes respawn ships by the identity's RespawnShips list (MySessionComponentTrash.CloseRespawnShip),
            // not by the grid's IsRespawnGrid flag. Only the player's own list is touched, so other players' grids are out of reach.
            MyIdentity identity = MySession.Static.Players.TryGetIdentity(playerId);
            if (identity?.RespawnShips == null || identity.RespawnShips.Count == 0)
            {
                Respond("У вас нет респаун-кораблей.");
                return;
            }

            // seated in a cockpit: the grid it is on, otherwise the looked-at grid; either with its physical group (subgrids, docked grids)
            List<MyCubeGrid> grids = Context.Player.Controller?.ControlledEntity is MyCockpit cockpit
                ? Grids.PhysicalGroup(cockpit.CubeGrid)
                : Grids.LookAtPhysicalGroup(Context.Player.Character);
            if (grids == null || grids.Count == 0)
            {
                Respond("Грид не найден. Смотрите на свой респаун-корабль или сядьте в его кокпит.");
                return;
            }

            List<string> released = new List<string>();
            foreach (MyCubeGrid grid in grids)
            {
                if (!identity.RespawnShips.Remove(grid.EntityId))
                    continue;
                // no longer a respawn ship: drop the HUD "will be deleted" warning and the lightning immunity too
                grid.IsRespawnGrid = false;
                released.Add(grid.DisplayName);
                RuSpaceToolsPlugin.Log.Info($"fixrespawn: {CallerForLog} released respawn ship {grid.EntityId} {grid.DisplayName}");
            }
            if (released.Count == 0)
            {
                Respond("Этот грид не ваш респаун-корабль.");
                return;
            }

            cooldowns.Start(playerId, Config.RespawnCooldownInSeconds);
            Respond($"{string.Join(", ", released)}: больше не респаун-корабль и не будет удалён игрой при новом возрождении.");
        }
    }
}
