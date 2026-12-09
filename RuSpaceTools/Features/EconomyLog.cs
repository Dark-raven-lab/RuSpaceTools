using System;
using System.IO;
using System.Linq;
using NLog;
using NLog.Config;
using NLog.Targets;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Game.World;
using VRage.Game.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // Every balance change of players and factions: a line in Econ-<day>-<month>-<year>.log and, for an online player,
    // a chat message "Баланс пополнен/уменьшен на N SC". Changes come from trading, contracts, the ATM, admin commands,
    // other plugins and mods alike (MyBankingSystem.OnAccountBalanceChanged).
    public static class EconomyLog
    {
        private const string LoggerName = "Econ";
        private static readonly Logger log = LogManager.GetLogger(LoggerName);
        private static bool started;

        private static ConfigFile Config => RuSpaceToolsPlugin.Config;

        public static void Start()
        {
            ApplyLogFolder();
            if (!started)
                MyBankingSystem.Static.OnAccountBalanceChanged += OnBalanceChanged;
            started = true;
            RuSpaceToolsPlugin.Log.Info($"Economy log started: file log {(Config.EconomyChangesInLog ? "on" : "off")}, chat messages {(Config.EcoChatMessages ? "on" : "off")}");
        }

        public static void Stop()
        {
            if (started && MyBankingSystem.Static != null)
                MyBankingSystem.Static.OnAccountBalanceChanged -= OnBalanceChanged;
            if (started)
                RuSpaceToolsPlugin.Log.Info("Economy log stopped");
            started = false;
        }

        // Points the "Econ" logger at the configured folder: relative to the Torch folder or absolute, Logs when empty or invalid.
        public static void ApplyLogFolder()
        {
            LoggingConfiguration configuration = LogManager.Configuration;
            if (configuration == null)
                return;
            for (int i = configuration.LoggingRules.Count - 1; i >= 0; i--)
            {
                if (configuration.LoggingRules[i].LoggerNamePattern == LoggerName)
                    configuration.LoggingRules.RemoveAt(i);
            }
            string folder = LogFolder(Config?.EconLogFolder);
            FileTarget target = new FileTarget
            {
                // NLog puts the date in: a new file every day
                FileName = Path.Combine(folder, "Econ-${date:format=d-M-yyyy}.log"),
                Layout = "${var:logStamp} ${var:logContent}",
            };
            // first and final: the lines don't reach the main Torch log
            configuration.LoggingRules.Insert(0, new LoggingRule(LoggerName, LogLevel.Debug, target) { Final = true });
            LogManager.Configuration.Reload();
            RuSpaceToolsPlugin.Log.Info($"Economy log file: {Path.Combine(folder, $"Econ-{DateTime.Now:d-M-yyyy}.log")}");
        }

        // The full path of the configured folder, Logs when it is empty or invalid.
        private static string LogFolder(string folder)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(folder))
                    return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, folder.Trim()));
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                RuSpaceToolsPlugin.Log.Error($"Invalid log folder '{folder}', using Logs: {e.Message}");
            }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
        }

        private static void OnBalanceChanged(MyAccountInfo before, MyAccountInfo after)
        {
            ConfigFile config = Config;
            long change = after.Balance - before.Balance;
            if (config == null || change == 0)
                return;
            string amount = $"{Math.Abs(change):n0}";

            if (config.EconomyChangesInLog)
            {
                IMyFaction faction = MySession.Static.Factions.TryGetFactionById(after.OwnerIdentifier);
                if (faction != null)
                {
                    // the account log only gets an entry on player<->faction transfers (naming the other side), not on ChangeBalance
                    string by = IsNewLogEntry(before, after) ? " by " + after.Log.Last().ChangeIdentifier : "";
                    log.Info($"FACTIONLOG Faction balance {(change < 0 ? "decreased" : "increased")} {faction.Tag} {after.OwnerIdentifier} " +
                        $"amount: {amount} SC.{by} New Total {after.Balance:n0}");
                }
                else
                {
                    ulong steamId = MySession.Static.Players.TryGetSteamId(after.OwnerIdentifier);
                    if (steamId > 0)
                        log.Info($"Player Balance {(change < 0 ? "decreased" : "increased")} by: {amount} from {before.Balance:n0} SC to {after.Balance:n0} SC. " +
                            $"steam id: {steamId} identity id: {after.OwnerIdentifier}");
                }
            }

            // players only: a faction id is no identity
            if (config.EcoChatMessages && MySession.Static.Players.TryGetIdentity(after.OwnerIdentifier) != null)
            {
                string text = $"{(change < 0 ? "Баланс уменьшен на " : "Баланс пополнен на ")}{amount} {MyBankingSystem.BankingSystemDefinition.CurrencyShortName}";
                Players.SendChat(after.OwnerIdentifier, config.EconName, text, change < 0 ? Color.Red : Color.Cyan);
            }
        }

        // The account log is capped, so the last entries are compared, not the lengths.
        private static bool IsNewLogEntry(MyAccountInfo before, MyAccountInfo after)
        {
            if (after.Log == null || after.Log.Length == 0)
                return false;
            if (before.Log == null || before.Log.Length == 0)
                return true;
            return !before.Log[before.Log.Length - 1].Equals(after.Log[after.Log.Length - 1]);
        }
    }
}
