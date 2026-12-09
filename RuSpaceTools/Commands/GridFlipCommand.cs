using System;
using System.Collections.Generic;
using System.Linq;
using Havok;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SpaceEngineers.Game.ModAPI.Ingame;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRageMath;

namespace RuSpaceTools
{
    // !grid flip: puts an overturned grid (usually a rover) back on its wheels. The group is saved, closed and spawned again
    // above the same place, turned so the cockpit stands upright in gravity; the same way SentisOptimisations' FixShip
    // re-creates grids, since vanilla Teleport can only move a grid, not turn it.
    public class GridFlipCommand : PluginCommandModule
    {
        // how far above the old center the free spot is searched for
        private const double MaxLift = 50;

        private static readonly Cooldowns cooldowns = new Cooldowns();
        // the grid waiting for the confirming repeat
        private static readonly Confirmations<long> confirmations = new Confirmations<long>("grid flip", 10);

        [Command("grid flip", "Перевернуть свой грид, на который вы смотрите, кокпитом вверх (например, опрокинутый ровер), повтор в течение 10 секунд — подтверждение")]
        [Permission(MyPromoteLevel.None)]
        public void Flip()
        {
            if (!Enabled(Config.GridFlip) || !HasCharacter() || !CooldownOver(cooldowns))
                return;
            long playerId = Context.Player.IdentityId;
            bool admin = IsAdmin;

            List<MyCubeGrid> group = Grids.LookAtMechanicalGroup(Context.Player.Character);
            if (group.Count == 0)
            {
                Respond("Грид не найден. Смотрите на грид, который хотите перевернуть.");
                return;
            }
            MyCubeGrid grid = Grids.Largest(group);

            if (group.Any(g => g.IsStatic))
            {
                Respond("Статичные структуры не переворачиваются.");
                return;
            }
            if (!NotAdminProtected(group))
                return;
            if (!admin && !Ownership.IsSoleOwner(grid, playerId))
            {
                Respond($"Вы должны владеть большинством рабочих блоков грида «{grid.DisplayName}».");
                return;
            }
            // connectors and locked landing gear join other grids physically: they would have to be flipped too
            if (Grids.PhysicalGroup(grid).Count > group.Count)
            {
                Respond("Грид пристыкован коннектором или шасси к другому гриду. Отстыкуйте его.");
                return;
            }
            List<string> seated = Grids.SeatedPlayers(group);
            if (seated.Count > 0)
            {
                Respond("В креслах или криокамерах есть игроки: " + string.Join(", ", seated) + ".");
                return;
            }
            List<MyCockpit> cockpits = group.SelectMany(g => g.GetFatBlocks<MyCockpit>()).Where(c => !(c is MyCryoChamber)).ToList();
            MyCockpit cockpit = cockpits.FirstOrDefault(c => c.IsMainCockpit) ?? cockpits.FirstOrDefault();
            if (cockpit == null)
            {
                Respond("На гриде нет кокпита.");
                return;
            }

            BoundingSphereD sphere = group.Select(g => g.PositionComp.WorldVolume).Aggregate(BoundingSphereD.CreateMerged);
            Vector3D gravity = MyGravityProviderSystem.CalculateNaturalGravityInPoint(sphere.Center);
            if (gravity.LengthSquared() < 0.01)
            {
                Respond("Переворот работает только в гравитации планеты.");
                return;
            }
            Vector3D up = -Vector3D.Normalize(gravity);

            // keep the heading: the cockpit's forward laid flat; a grid standing on its nose takes its old up instead
            MatrixD cockpitMatrix = cockpit.WorldMatrix;
            Vector3D forward = Vector3D.Reject(cockpitMatrix.Forward, up);
            if (forward.LengthSquared() < 0.01)
                forward = Vector3D.Reject(cockpitMatrix.Up, up);
            forward.Normalize();
            MatrixD rotation = MatrixD.Transpose(MatrixD.CreateWorld(Vector3D.Zero, cockpitMatrix.Forward, cockpitMatrix.Up))
                * MatrixD.CreateWorld(Vector3D.Zero, forward, up);

            // The lowest spot straight above where a sphere around the whole group touches no voxel or other grid:
            // turned around its center, the group stays inside it whatever the slope under it.
            Vector3D? center = FindFreeCenter(sphere, up, group);
            if (center == null)
            {
                Respond($"Нет свободного места над гридом в пределах {MaxLift} м.");
                return;
            }
            double lift = Vector3D.Distance(sphere.Center, center.Value);

            // full mass of the group with cargo, as the ship HUD shows it; admins flip for free
            double tons = grid.GetCurrentMass(GridLinkTypeEnum.Physical) / 1000.0;
            long cost = admin ? 0 : FlipCost(tons);
            long balance = Money.Balance(playerId);
            if (balance < cost)
            {
                Respond($"Недостаточно денег: переворот стоит {cost:n0} SC, у вас {balance:n0} SC.");
                return;
            }

            // the first time (or another grid, or too late) only asks; all checks run again on the repeat
            if (!confirmations.Confirm(playerId, grid.EntityId))
            {
                Respond($"«{grid.DisplayName}» будет пересоздан и выровнен по гравитации, " +
                    $"на {lift:0} м выше. Масса {tons:0.#} т." + (cost > 0 ? $" Стоимость {cost:n0} SC." : "") +
                    $" Повторите команду для подтверждения в течение {confirmations.Seconds} секунд.");
                return;
            }

            Money.Take(playerId, cost);

            MatrixD transform = MatrixD.CreateTranslation(-sphere.Center) * rotation * MatrixD.CreateTranslation(center.Value);
            List<MyObjectBuilder_EntityBase> builders = new List<MyObjectBuilder_EntityBase>();
            foreach (MyCubeGrid g in group)
            {
                var builder = (MyObjectBuilder_CubeGrid)g.GetObjectBuilder(true);
                builder.PositionAndOrientation = new MyPositionAndOrientation(g.WorldMatrix * transform);
                builder.LinearVelocity = Vector3.Zero;
                builder.AngularVelocity = Vector3.Zero;
                // a lock to the ground would hold the grid in the air
                foreach (MyObjectBuilder_LandingGear gear in builder.CubeBlocks.OfType<MyObjectBuilder_LandingGear>())
                {
                    gear.IsLocked = false;
                    gear.LockMode = LandingGearMode.Unlocked;
                    gear.AttachedEntityId = null;
                    gear.MasterToSlave = null;
                }
                builders.Add(builder);
            }

            foreach (MyCubeGrid g in group)
                g.Close();

            // new ids (the old entities are only closed at the end of the frame); a respawn ship stays one
            List<long> oldIds = group.Select(g => g.EntityId).ToList();
            MyAPIGateway.Entities.RemapObjectBuilderCollection(builders);
            foreach (MyIdentity identity in MySession.Static.Players.GetAllIdentities().Where(i => i.RespawnShips != null))
            {
                for (int i = 0; i < oldIds.Count; i++)
                {
                    if (identity.RespawnShips.Remove(oldIds[i]))
                        identity.RespawnShips.Add(builders[i].EntityId);
                }
            }
            foreach (MyObjectBuilder_EntityBase builder in builders)
            {
                MyAPIGateway.Entities.CreateFromObjectBuilderParallel(builder, completionCallback: entity =>
                {
                    ((MyCubeGrid)entity).DetectDisconnectsAfterFrame();
                    MyAPIGateway.Entities.AddEntity(entity);
                });
            }

            if (!admin)
                cooldowns.Start(playerId, Config.GridFlipCooldownSeconds);
            RuSpaceToolsPlugin.Log.Info($"grid flip: {CallerForLog} flipped grid {grid.EntityId} {grid.DisplayName}, " +
                $"lifted {lift:0.#} m, mass {tons:0.#} t, paid {cost} SC");
        }

        // base + per ton (proportional), capped by the maximum when it is set
        private static long FlipCost(double tons)
        {
            ConfigFile config = Config;
            double cost = Math.Max(0, config.GridFlipCost) + Math.Max(0, config.GridFlipCostPerTon) * tons;
            if (config.GridFlipCostMax > 0)
                cost = Math.Min(cost, config.GridFlipCostMax);
            return (long)Math.Round(cost);
        }

        // Steps up one meter at a time from the group's center until its bounding sphere hits nothing but the group itself,
        // characters, floating objects and safe zones; one more meter of clearance on top. Null when there is no room.
        private static Vector3D? FindFreeCenter(BoundingSphereD sphere, Vector3D up, List<MyCubeGrid> group)
        {
            HashSet<IMyEntity> own = new HashSet<IMyEntity>(group);
            HkShape shape = new HkSphereShape((float)sphere.Radius);
            try
            {
                Quaternion rotation = Quaternion.Identity;
                for (double lift = 1; lift <= MaxLift; lift++)
                {
                    Vector3D position = sphere.Center + up * lift;
                    if (!MyEntities.IsShapePenetrating(shape, ref position, ref rotation,
                        entity => own.Contains(entity) || entity is MyCharacter || entity is MyFloatingObject, allowSafezones: true))
                        return position + up;
                }
                return null;
            }
            finally
            {
                shape.RemoveReference();
            }
        }
    }
}
