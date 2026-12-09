using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game;
using VRage.Game.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // !planet gps: a GPS mark at the center of every planet, its parameters in the description.
    public class PlanetCommands : PluginCommandModule
    {
        private const string PlanetGpsPrefix = "[Планета] ";
        private static readonly Color PlanetGpsColor = Color.White;

        private class PlanetMark
        {
            public Vector3D Center;
            public string Name;
            public string Description;
        }

        // !planet gps for one player, used on join (PlanetGpsOnJoin). False when the world has no planets.
        internal static bool SyncPlanetGps(long identityId, out int added, out int updated, out int removed)
        {
            added = updated = removed = 0;
            List<PlanetMark> marks = PlanetMarks();
            if (marks.Count == 0)
                return false;
            SyncPlanetGps(identityId, marks, ref added, ref updated, ref removed);
            return true;
        }

        // Marks for all planets. Planets of one type are numbered by their distance from the world origin.
        private static List<PlanetMark> PlanetMarks()
        {
            List<PlanetMark> marks = new List<PlanetMark>();
            var byType = MyEntities.GetEntities().OfType<MyPlanet>()
                .Where(p => !p.MarkedForClose)
                .GroupBy(PlanetType)
                .OrderBy(g => g.Key);
            foreach (var group in byType)
            {
                List<MyPlanet> planets = group.OrderBy(p => p.WorldMatrix.Translation.LengthSquared()).ToList();
                for (int i = 0; i < planets.Count; i++)
                {
                    marks.Add(new PlanetMark
                    {
                        Center = Vector3D.Round(planets[i].WorldMatrix.Translation, 0),
                        Name = PlanetGpsPrefix + group.Key + (planets.Count > 1 ? " " + (i + 1) : ""),
                        Description = PlanetDescription(planets[i]),
                    });
                }
            }
            return marks;
        }

        private static string PlanetType(MyPlanet planet)
        {
            return planet.Generator?.Id.SubtypeName ?? planet.StorageName;
        }

        private static string PlanetDescription(MyPlanet planet)
        {
            // decimal comma, as the rest of the Russian text expects
            CultureInfo ru =CultureInfo.GetCultureInfo("ru-RU");
            MyPlanetGeneratorDefinition generator = planet.Generator;
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("Тип: " + PlanetType(planet));
            sb.AppendLine("Название в мире: " + planet.StorageName);
            sb.AppendLine(string.Format(ru,"Радиус: {0:0.#} км (от {1:0.#} до {2:0.#} км)",
                planet.AverageRadius / 1000, planet.MinimumRadius / 1000, planet.MaximumRadius / 1000));
            // stored per planet in the save, not taken from the definition
            sb.AppendLine(string.Format(ru,"Гравитация на поверхности: {0:0.##} g", planet.GetInitArguments.SurfaceGravity));
            // the component is registered under its base type
            var gravity = planet.Components.Get<MyGravityProviderComponent>();
            if (gravity != null)
                sb.AppendLine(string.Format(ru,"Граница гравитации: {0:0.#} км от центра", gravity.GravityLimit / 1000));

            if (planet.HasAtmosphere)
            {
                // the game measures it from the average radius: air density falls linearly from full there to zero at the top
                sb.AppendLine(string.Format(ru,"Атмосфера: есть, до {0:0.#} км над уровнем моря (средним радиусом)", planet.AtmosphereAltitude / 1000));
                if (generator != null)
                {
                    MyPlanetAtmosphere atmosphere = generator.Atmosphere;
                    sb.AppendLine("Пригодна для дыхания: " + (atmosphere.Breathable ? "да" : "нет"));
                    sb.AppendLine(string.Format(ru,"Кислород: {0:0.#} %, плотность атмосферы на уровне моря: {1:0.##}", atmosphere.OxygenDensity * 100, atmosphere.Density));
                    sb.AppendLine(string.Format(ru,"Макс. ветер: {0:0.#} м/с", atmosphere.MaxWindSpeed));
                }
            }
            else
            {
                sb.AppendLine("Атмосферы нет");
            }

            if (generator != null)
            {
                sb.AppendLine("Температура у поверхности: " + TemperatureName(generator.DefaultSurfaceTemperature));
                sb.AppendLine("Сложность: " + DifficultyName(generator.Difficulty.String));
                if (generator.RadiationGain > 0)
                    sb.AppendLine(string.Format(ru,"Радиация: {0:0.##}", generator.RadiationGain));
                string ores = string.Join(", ", generator.OreMappings
                    .Select(m => MyDefinitionManager.Static.GetVoxelMaterialDefinition(m.Type)?.MinedOre)
                    .Where(ore => !string.IsNullOrEmpty(ore))
                    .Select(OreName)
                    .Distinct()
                    .OrderBy(ore => ore));
                sb.AppendLine("Руды: " + (ores.Length > 0 ? ores : "нет"));
            }
            // plain \n: the save is XML, which loads \r\n back as \n, and the comparison in SyncPlanetGps
            // would then see every mark as changed after a restart
            return sb.ToString().Replace("\r\n", "\n").TrimEnd();
        }

        private static string TemperatureName(MyTemperatureLevel level)
        {
            switch (level)
            {
                case MyTemperatureLevel.ExtremeFreeze: return "сильный мороз";
                case MyTemperatureLevel.Freeze: return "холодно";
                case MyTemperatureLevel.Cozy: return "умеренно";
                case MyTemperatureLevel.Hot: return "жарко";
                case MyTemperatureLevel.ExtremeHot: return "сильная жара";
                default: return level.ToString();
            }
        }

        private static string DifficultyName(string id)
        {
            switch (id)
            {
                case "DifficultyEasy": return "лёгкая";
                case "DifficultyNormal": return "нормальная";
                case "DifficultyHard": return "сложная";
                default: return id;
            }
        }

        // vanilla ores; modded ones keep their own name
        private static string OreName(string ore)
        {
            switch (ore)
            {
                case "Iron": return "Железо";
                case "Nickel": return "Никель";
                case "Cobalt": return "Кобальт";
                case "Magnesium": return "Магний";
                case "Silicon": return "Кремний";
                case "Silver": return "Серебро";
                case "Gold": return "Золото";
                case "Platinum": return "Платина";
                case "Uranium": return "Уран";
                case "Ice": return "Лёд";
                case "Stone": return "Камень";
                case "Scrap": return "Металлолом";
                default: return ore;
            }
        }

        // Removes the player's planet marks with no planet at their spot, refreshes the rest and adds the missing ones.
        private static void SyncPlanetGps(long identityId, List<PlanetMark> marks, ref int added, ref int updated, ref int removed)
        {
            List<IMyGps> own = MyAPIGateway.Session.GPS.GetGpsList(identityId)
                .Where(g => (g.Name ?? "").StartsWith(PlanetGpsPrefix))
                .ToList();

            foreach (IMyGps gps in own.Where(g => !marks.Any(m => Vector3D.DistanceSquared(g.Coords, m.Center) < 1)).ToList())
            {
                MyAPIGateway.Session.GPS.RemoveGps(identityId, gps);
                own.Remove(gps);
                removed++;
            }

            foreach (PlanetMark mark in marks)
            {
                IMyGps gps = own.FirstOrDefault(g => Vector3D.DistanceSquared(g.Coords, mark.Center) < 1);
                if (gps == null)
                {
                    // hidden on the HUD: a diamond per planet clutters the screen, the player turns on the ones they need;
                    // an update below keeps whatever the player chose
                    gps = MyAPIGateway.Session.GPS.Create(mark.Name, mark.Description, mark.Center, false);
                    gps.GPSColor = PlanetGpsColor;
                    MyAPIGateway.Session.GPS.AddGps(identityId, gps);
                    added++;
                }
                else if (gps.Name != mark.Name || gps.Description != mark.Description || gps.GPSColor != PlanetGpsColor)
                {
                    // new parameters (a changed gravity, numbering after a planet was added, the colour) reach marks given earlier
                    gps.Name = mark.Name;
                    gps.Description = mark.Description;
                    gps.GPSColor = PlanetGpsColor;
                    MyAPIGateway.Session.GPS.ModifyGps(identityId, gps);
                    updated++;
                }
            }
        }

        [Command("planet gps", "GPS-метки центров всех планет с их параметрами игроку или всем: !planet gps [игрок|all]")]
        [Permission(MyPromoteLevel.Admin)]
        public void AddPlanetGps(string player = null)
        {
            RunOnGameThread(() =>
            {
                List<IMyIdentity> identities = GpsRecipients(player, "!planet gps <игрок|all>");
                if (identities == null)
                    return;

                List<PlanetMark> marks = PlanetMarks();
                if (marks.Count == 0)
                {
                    Respond("В мире нет планет.");
                    return;
                }

                int added = 0, updated = 0, removed = 0;
                foreach (IMyIdentity identity in identities)
                    SyncPlanetGps(identity.IdentityId, marks, ref added, ref updated, ref removed);

                string who = identities.Count == 1 ? identities[0].DisplayName : $"Игроков: {identities.Count}";
                Respond($"{who}, планет: {marks.Count}. Добавлено меток {added}, обновлено {updated}, удалено меток несуществующих планет {removed}.");
            });
        }
    }
}
