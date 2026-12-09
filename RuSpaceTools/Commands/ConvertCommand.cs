using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // !convert: turns the looked-at grid from a static structure into a ship or back.
    // One command with an optional argument: separate "convert ship"/"convert station" commands next to "convert" would
    // clash in Torch's command tree (a path can't be both a command and have subcommands).
    public class ConvertCommand : PluginCommandModule
    {
        [Command("convert", "Конвертировать грид, на который вы смотрите: !convert, !convert ship или !convert station")]
        [Permission(MyPromoteLevel.None)]
        public void Convert(string mode = "")
        {
            if (!Enabled(Config.PlayerMakeShip) || !HasCharacter())
                return;
            mode = mode.ToLowerInvariant();
            if (mode != "" && mode != "ship" && mode != "station")
            {
                Respond("Используйте !convert, !convert ship или !convert station.");
                return;
            }
            if (!Config.ConvertInGravity && MyGravityProviderSystem.IsPositionInNaturalGravity(Context.Player.GetPosition()))
            {
                Respond("Команда не работает в гравитации планеты.");
                return;
            }

            // only the grid under the cross hairs: no subgrids and no grids on connectors
            MyCubeGrid grid = Grids.LookAtGrid(Context.Player.Character);
            if (grid == null)
            {
                Respond("Грид не найден");
                return;
            }
            if (!NotAdminProtected(new[] { grid }))
                return;
            // own grids, faction members' grids and ownerless grids (no block has an owner)
            if (Ownership.MainOwner(grid) != 0 && !Ownership.IsOwnerOrFactionMate(grid, Context.Player.IdentityId))
            {
                Respond("Это не ваш грид.");
                return;
            }
            if (grid.GridSizeEnum == MyCubeSize.Small)
            {
                Respond("Малые гриды не конвертируются.");
                return;
            }

            bool toShip = mode == "ship" || (mode == "" && grid.IsStatic);
            if (toShip)
            {
                if (!grid.IsStatic)
                {
                    Respond(grid.DisplayName + " уже динамическая структура.");
                    return;
                }
                // the game refuses while the grid touches a planet or an asteroid
                grid.RequestConversionToShip(null);
                RuSpaceToolsPlugin.Log.Info($"convert: {CallerForLog} requested grid {grid.EntityId} {grid.DisplayName} -> ship");
                Respond(grid.DisplayName + " конвертирован в динамическую структуру. Если грид касается планеты или астероида, игра не даст это сделать.");
                return;
            }

            if (grid.IsStatic)
            {
                Respond(grid.DisplayName + " уже статичная структура.");
                return;
            }
            if (grid.Physics.Speed > 10)
            {
                Respond(grid.DisplayName + " в движении. Конвертация невозможна.");
                return;
            }
            grid.Physics.Clear();
            grid.Physics.ClearSpeed();
            grid.OnConvertedToStationRequest();
            RuSpaceToolsPlugin.Log.Info($"convert: {CallerForLog} converted grid {grid.EntityId} {grid.DisplayName} -> station");
            Respond(grid.DisplayName + " конвертирован в статичную структуру.");
        }
    }
}
