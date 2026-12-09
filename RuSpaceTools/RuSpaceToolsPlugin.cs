using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using System.Xml.Serialization;
using NLog;
using Torch;
using Torch.API;
using Torch.API.Managers;
using Torch.API.Plugins;
using Torch.API.Session;
using Torch.Session;

namespace RuSpaceTools
{
    // The plugin: the config (Instance\RuSpaceTools.xml, edited in the Torch UI and saved a second after the last change),
    // the per-tick update of the modules and their start and stop with the session.
    // Commands are found by Torch itself (CommandModule subclasses), patches too ([PatchShim]).
    public class RuSpaceToolsPlugin : TorchPluginBase, IWpfPlugin
    {
        public static readonly Logger Log = LogManager.GetCurrentClassLogger();

        public static ConfigFile Config { get; private set; }

        private const string ConfigFileName = "RuSpaceTools.xml";

        private static string configPath;
        private static ConfigControl control;
        private static readonly Timer saveTimer = new Timer(_ => SaveConfig());
        private static int ticks;
        // settings edited in the Torch UI since the last save
        private static readonly HashSet<string> changed = new HashSet<string>();

        public override void Init(ITorchBase torch)
        {
            base.Init(torch);
            Log.Info($"Loading RuSpaceTools {Version}");
            LoadConfig();
            EconomyLog.ApplyLogFolder();

            TorchSessionManager sessions = Torch.Managers.GetManager<TorchSessionManager>();
            if (sessions != null)
                sessions.SessionStateChanged += OnSessionStateChanged;
            else
                Log.Warn("No session manager loaded!");
        }

        public UserControl GetControl()
        {
            return control ?? (control = new ConfigControl { DataContext = Config });
        }

        public override void Update()
        {
            ticks++;
            HackNoise.Update();
            GridCleanVoxelsCommand.Update();
            GridLiftCommand.Update();
            if (ticks % 60 == 0)
            {
                GridSaleCommands.Update();
                PlanetGpsOnJoin.Update();
            }
            if (ticks % 100 == 0)
            {
                StationDiscovery.Update();
                StationBeacons.Update();
            }
        }

        private static void OnSessionStateChanged(ITorchSession session, TorchSessionState state)
        {
            Log.Info("Session-State is now " + state);
            if (state == TorchSessionState.Loaded)
            {
                EconomyLog.Start();
                HackNoise.Start();
                PlanetGpsOnJoin.Start();
                StationDiscovery.Start();
                Patches.StationSafeZoneBlacklist.ScheduleExistingZonesPass();
            }
            else if (state == TorchSessionState.Unloading)
            {
                EconomyLog.Stop();
                HackNoise.Stop();
                PlanetGpsOnJoin.Stop();
                StationDiscovery.Stop();
                StationBeacons.Stop();
                GridCleanVoxelsCommand.Clear();
                GridLiftCommand.Clear();
                Patches.StationNpcCount.Reset();
            }
        }

        // Reads the config (defaults when there is none) and writes it back, so new settings appear in the file.
        private void LoadConfig()
        {
            configPath = Path.Combine(StoragePath, ConfigFileName);
            bool exists = File.Exists(configPath);
            if (exists)
            {
                using (StreamReader reader = new StreamReader(configPath))
                    Config = (ConfigFile)new XmlSerializer(typeof(ConfigFile)).Deserialize(reader);
            }
            else
            {
                Config = new ConfigFile();
            }
            SaveConfig();
            Log.Info($"Config {(exists ? "loaded from" : "created with defaults at")} {configPath}; on: "
                + string.Join(", ", typeof(ConfigFile).GetProperties().Where(p => p.PropertyType == typeof(bool) && (bool)p.GetValue(Config)).Select(p => p.Name)));

            Config.PropertyChanged += (sender, args) =>
            {
                // every change restarts the one-second countdown to the save, which logs the changed settings
                lock (changed)
                    changed.Add(args.PropertyName);
                saveTimer.Change(1000, Timeout.Infinite);
                if (args.PropertyName == nameof(ConfigFile.EconLogFolder))
                    EconomyLog.ApplyLogFolder();
                else if (args.PropertyName == nameof(ConfigFile.StationNpcCount))
                    Patches.StationNpcCount.OnSettingChanged();
            };
        }

        private static void SaveConfig()
        {
            string[] names;
            lock (changed)
            {
                names = changed.ToArray();
                changed.Clear();
            }
            if (names.Length > 0)
                Log.Info("Settings changed: " + string.Join("; ", names.Select(name =>
                    $"{name} = {typeof(ConfigFile).GetProperty(name)?.GetValue(Config)}".Replace("\r", "").Replace("\n", " | "))));
            try
            {
                using (StreamWriter writer = new StreamWriter(configPath, false))
                    new XmlSerializer(typeof(ConfigFile)).Serialize(writer, Config);
            }
            catch (Exception e)
            {
                Log.Error(e, $"Failed to save {configPath}");
            }
        }
    }
}
