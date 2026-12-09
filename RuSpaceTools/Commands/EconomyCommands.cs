using System;
using System.Linq;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // !eco help and !eco balance; the station commands are in StationCommands.cs.
    public class EconomyCommands : PluginCommandModule
    {
        [Command("eco help", "Список команд экономики")]
        [Permission(MyPromoteLevel.Admin)]
        public void Help()
        {
            // from the command attributes, so the list follows the code
            Respond("\n" + string.Join("\n", AllCommands()
                .Where(c => c.Text.StartsWith("!eco ") && c.Text != "!eco help")
                .Select(c => $"{c.Text} — {c.Description}")));
        }

        [Command("eco balance", "Баланс игрока или фракции: !eco balance player <имя|SteamID> или !eco balance faction <тег>")]
        [Permission(MyPromoteLevel.Admin)]
        public void Balance(string type = null, string target = null)
        {
            if (string.IsNullOrWhiteSpace(target))
                type = null;
            switch (type?.ToLowerInvariant())
            {
                case "player":
                    MyIdentity identity = Players.Find(target);
                    Respond(identity == null
                        ? $"Игрок {target} не найден."
                        : $"{identity.DisplayName} — баланс игрока: {Money.Format(Money.Balance(identity.IdentityId))}");
                    break;
                case "faction":
                    // the tag in any case
                    IMyFaction faction = MySession.Static.Factions.TryGetFactionByTag(target.Trim())
                        ?? MySession.Static.Factions.Select(pair => pair.Value)
                            .FirstOrDefault(f => string.Equals(f.Tag, target.Trim(), StringComparison.OrdinalIgnoreCase));
                    Respond(faction == null
                        ? $"Фракция {target} не найдена."
                        : $"[{faction.Tag}] {faction.Name} — баланс фракции: {Money.Format(Money.Balance(faction.FactionId))}");
                    break;
                default:
                    Respond("Использование: !eco balance player <имя|SteamID> или !eco balance faction <тег>");
                    break;
            }
        }
    }
}
