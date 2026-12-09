using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using Torch.Mod;
using Torch.Mod.Messages;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // What the plugin's command modules share: the usual checks with their replies, dialogs, the game thread.
    // The checks reply themselves, so a command reads "if (!Enabled(...) || !HasCharacter()) return;".
    public abstract class PluginCommandModule : CommandModule
    {
        protected static ConfigFile Config => RuSpaceToolsPlugin.Config;

        // The Torch console counts as an admin.
        protected bool IsAdmin => Context.Player == null || Context.Player.PromoteLevel >= MyPromoteLevel.Admin;

        // The caller for the confirmations and lists: the identity, 0 for the console.
        protected long CallerId => Context.Player?.IdentityId ?? 0;

        // "Name (SteamId)" of the caller for the server log, "console" for the Torch console.
        protected string CallerForLog => Context.Player == null ? "console" : $"{Context.Player.DisplayName} ({Context.Player.SteamUserId})";

        protected bool Enabled(bool setting)
        {
            if (!setting)
                Respond("Команда отключена.");
            return setting;
        }

        // A player with a character in the world, not the console and not the respawn screen.
        protected bool HasCharacter()
        {
            if (Context.Player?.Character != null)
                return true;
            Respond("Команду может использовать только игрок.");
            return false;
        }

        protected bool NotAdminProtected(IEnumerable<MyCubeGrid> grids)
        {
            if (!Grids.IsAdminProtected(grids))
                return true;
            Respond("Грид под защитой администрации.");
            return false;
        }

        // Admins never wait.
        private protected bool CooldownOver(Cooldowns cooldowns)
        {
            if (IsAdmin)
                return true;
            int seconds = cooldowns.SecondsLeft(Context.Player.IdentityId);
            if (seconds <= 0)
                return true;
            Respond($"Команда будет доступна через {seconds} сек.");
            return false;
        }

        // Every reply goes through here and into the server log, so a refusal the player saw can be traced:
        // "GridFlipCommand.Flip: Name (SteamId) <- Грид под защитой администрации."
        protected void Respond(string text, [CallerMemberName] string method = null)
        {
            RuSpaceToolsPlugin.Log.Info($"{GetType().Name}.{method}: {CallerForLog} <- {OneLine(text)}");
            Context.Respond(text);
        }

        // Long texts: a dialog in the game, the chat log in the console. Only the title goes to the log.
        protected void Reply(string title, string text, [CallerMemberName] string method = null)
        {
            RuSpaceToolsPlugin.Log.Info($"{GetType().Name}.{method}: {CallerForLog} <- [окно] {OneLine(title)}");
            if (Context.Player == null)
                Context.Respond(title + "\n" + text);
            else
                ModCommunication.SendMessageTo(new DialogMessage(title, "", text), Context.Player.SteamUserId);
        }

        // Commands typed in the Torch console don't run on the game thread; this does. A failure is logged and reported
        // instead of being lost on the way back.
        protected void RunOnGameThread(Action action, [CallerMemberName] string command = null)
        {
            Context.Torch.InvokeBlocking(() =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    RuSpaceToolsPlugin.Log.Error(e, $"{GetType().Name}.{command} failed");
                    Respond("Ошибка при выполнении команды, подробности в логе сервера.", command);
                }
            });
        }

        // The Torch log is written in the system code page (CP1251 on the servers), which has no "≈", "²" or "³":
        // they would come out as "?".
        protected static string OneLine(string text)
        {
            return (text ?? "").Trim().Replace("\r", "").Replace("\n", " | ")
                .Replace("≈", "~").Replace("²", "2").Replace("³", "3");
        }

        // Who gets GPS marks: no argument — the caller, "all" — every player with a Steam account (online or not),
        // otherwise the named player. Null, after the reply, when there is nobody to send them to.
        protected List<IMyIdentity> GpsRecipients(string player, string consoleUsage)
        {
            if (player == null)
            {
                if (Context.Player != null)
                    return new List<IMyIdentity> { Context.Player.Identity };
                Respond("Из консоли укажите игрока или all: " + consoleUsage);
                return null;
            }
            if (player.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                // bots and NPCs have no Steam id
                return MySession.Static.Players.GetAllIdentities()
                    .Where(i => MySession.Static.Players.TryGetSteamId(i.IdentityId) != 0)
                    .Cast<IMyIdentity>()
                    .ToList();
            }
            IMyIdentity identity = Players.Find(player);
            if (identity != null)
                return new List<IMyIdentity> { identity };
            Respond($"Игрок {player} не найден.");
            return null;
        }

        // The plugin's chat commands, read from the [Command] and [Permission] attributes the way Torch reads them when it
        // registers them (no [Permission] means admin), sorted by the command text.
        public static List<(string Text, string Description, MyPromoteLevel Level)> AllCommands()
        {
            return typeof(PluginCommandModule).Assembly.GetExportedTypes()
                .Where(t => t.IsSubclassOf(typeof(CommandModule)))
                .SelectMany(t => t.GetMethods())
                .Select(m => (Command: m.GetCustomAttribute<CommandAttribute>(), Level: m.GetCustomAttribute<PermissionAttribute>()?.PromoteLevel ?? MyPromoteLevel.Admin))
                .Where(c => c.Command != null)
                .Select(c => ("!" + string.Join(" ", c.Command.Path), c.Command.Description, c.Level))
                .OrderBy(c => c.Item1)
                .ToList();
        }
    }
}
