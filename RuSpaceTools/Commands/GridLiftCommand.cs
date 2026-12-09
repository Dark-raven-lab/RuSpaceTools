using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Havok;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using SpaceEngineers.Game.Entities.Blocks;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Voxels;
using VRageMath;
using IMyLandingGear = SpaceEngineers.Game.ModAPI.IMyLandingGear;

namespace RuSpaceTools
{
    // !grid lift: brings a grid that fell through the ground of a planet back to the surface. A grid counts as fallen when
    // the centre of its group's biggest grid is closer to the planet's centre than the lowest generated terrain
    // (MyPlanet.MinimumRadius), the whole physical group is dynamic and it moves faster than MinSpeed (it falls towards the
    // core and swings through it). The group is moved straight up along the planet's vertical with vanilla
    // MyCubeGrid.Teleport: same orientation, ids kept, pilots ride along; characters standing inside are moved too.
    // Teleport keeps the velocities, so they are zeroed after it, and once more half a second later when the grid still
    // moves fast (the pilot's client may send its old velocity back).
    //
    // Player: "!grid lift" in the cockpit of the grid, repeat within ConfirmSeconds to confirm.
    // Admin: "!grid lift list" - numbered list of fallen grids, "!grid lift <N>" - lifts the N-th one at once; the grid's
    // own position and planet are used. One command with an optional argument: "grid lift list" next to "grid lift"
    // would clash in Torch's command tree.
    //
    // The numbers here are repeated in the GridLift description in ConfigFile.cs: change both.
    public class GridLiftCommand : PluginCommandModule
    {
        private const double MinSpeed = 10;
        private const int ListMinutes = 10;
        // ground search along the vertical around the generated surface
        private const double GroundSearchM = 100;
        private const double GroundStepM = 0.5;
        // the ground is looked up under every CellM x CellM cell of the hull's footprint, at most MaxCells cells
        private const double CellM = 2;
        private const int MaxCells = 2000;
        // every part of the group ends this far over the ground under it
        private const double ClearanceM = 1;
        // how far over that a place free of other grids is looked for, a metre at a time
        private const double MaxLift = 300;
        private static readonly TimeSpan RezeroDelay = TimeSpan.FromSeconds(0.5);

        // the grid of the cockpit waiting for the confirming repeat
        private static readonly Confirmations<long> pending = new Confirmations<long>("grid lift", 30);
        // by the admin's identity (0 = the console): the root grids of the last list
        private static readonly Dictionary<long, (List<long> Ids, DateTime Expires)> lists = new Dictionary<long, (List<long>, DateTime)>();
        // lifted groups checked again RezeroDelay later
        private static readonly List<(List<long> GridIds, DateTime Due)> rezero = new List<(List<long>, DateTime)>();

        [Command("grid lift", "Поднять на поверхность грид, провалившийся под планету: сядьте в его кокпит, повтор в течение 30 секунд — подтверждение. Админ: !grid lift list — список таких гридов, !grid lift <номер> — поднять грид из списка")]
        [Permission(MyPromoteLevel.None)]
        public void Lift(string argument = null)
        {
            RunOnGameThread(() =>
            {
                if (!Enabled(Config.GridLift))
                    return;
                if (string.IsNullOrWhiteSpace(argument))
                {
                    PlayerLift();
                    return;
                }
                if (!IsAdmin)
                {
                    Respond("Список и подъём по номеру доступны только администрации. Чтобы поднять свой грид, сядьте в его кокпит и введите !grid lift без параметров.");
                    return;
                }
                if (argument.Equals("list", StringComparison.OrdinalIgnoreCase))
                    AdminList();
                else if (int.TryParse(argument, out int number))
                    AdminLift(number);
                else
                    Respond("Использование: !grid lift list — список, !grid lift <номер> — поднять грид из списка.");
            });
        }

        private void PlayerLift()
        {
            if (!HasCharacter())
                return;
            if (!(((MyCharacter)Context.Player.Character).Parent is MyCockpit cockpit) || cockpit.CubeGrid == null)
            {
                Respond("Сядьте в кокпит грида, который нужно поднять.");
                return;
            }
            long playerId = Context.Player.IdentityId;
            List<MyCubeGrid> group = Grids.PhysicalGroup(cockpit.CubeGrid);
            MyCubeGrid root = Root(group);

            if (!NotAdminProtected(group))
                return;
            // whoever owns it: a fallen grid has to come out, a stolen one too

            // the speed only on the first input: a grid swinging through the core slows down to nothing at the ends
            bool confirming = pending.IsPending(playerId, cockpit.CubeGrid.EntityId);
            string refusal = CheckFallen(group, root, !confirming, out MyPlanet planet, out double depth);
            if (refusal != null)
            {
                pending.Cancel(playerId);
                Respond(refusal);
                return;
            }

            if (!confirming)
            {
                pending.Ask(playerId, cockpit.CubeGrid.EntityId);
                Respond($"Грид «{root.DisplayName}» будет телепортирован на поверхность в том же положении, скорость будет сброшена. " +
                    $"Перед повторным вводом выровняйте грид по гравитации. Повторите команду в течение {pending.Seconds} секунд для подтверждения.");
                return;
            }
            pending.Cancel(playerId);

            string error = LiftGroup(group, root, planet, depth, out string log);
            if (error != null)
            {
                Respond(error);
                return;
            }
            Respond($"Грид «{root.DisplayName}» поднят на поверхность.");
            RuSpaceToolsPlugin.Log.Info($"grid lift: {CallerForLog} {log}");
        }

        private void AdminList()
        {
            var fallen = new List<(MyCubeGrid Root, List<MyCubeGrid> Group, MyPlanet Planet, double Depth)>();
            foreach (var physicalGroup in MyCubeGridGroups.Static.Physical.Groups)
            {
                List<MyCubeGrid> group = physicalGroup.Nodes.Select(n => n.NodeData).Where(g => g != null).ToList();
                // the cheap checks first: most of the world is static or standing still, no planet lookup for them
                if (group.Count == 0 || group.Any(g => g.MarkedForClose || g.Closed || g.IsPreview || g.IsStatic || g.Physics == null))
                    continue;
                MyCubeGrid root = Root(group);
                if (root.Physics.LinearVelocity.Length() <= MinSpeed)
                    continue;
                if (CheckFallen(group, root, true, out MyPlanet planet, out double depth) == null)
                    fallen.Add((root, group, planet, depth));
            }
            fallen = fallen.OrderByDescending(f => f.Depth).ToList();
            lists[CallerId] = (fallen.Select(f => f.Root.EntityId).ToList(), DateTime.Now.AddMinutes(ListMinutes));

            if (fallen.Count == 0)
            {
                Respond("Провалившихся гридов нет.");
                return;
            }
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < fallen.Count; i++)
            {
                var f = fallen[i];
                long owner = Ownership.MainOwner(f.Root);
                string pilots = string.Join(", ", f.Group.SelectMany(g => g.GetFatBlocks<MyCockpit>())
                    .Where(c => c.Pilot != null).Select(c => c.Pilot.DisplayName));
                sb.AppendLine(string.Format(ru, "{0}. «{1}» ({2}) — {3}, блоков {4}, планета {5}, {6:0} м ниже дна рельефа, скорость {7:0} м/с{8}",
                    i + 1, f.Root.DisplayName, f.Root.EntityId, owner == 0 ? "без владельца" : Players.Name(owner),
                    f.Group.Sum(g => g.BlocksCount), f.Planet.StorageName, f.Depth, f.Root.Physics.LinearVelocity.Length(),
                    pilots.Length > 0 ? ", в кокпите: " + pilots : ""));
            }
            sb.Append($"Поднять: !grid lift <номер>. Список действует {ListMinutes} минут.");
            Reply($"Провалившиеся гриды: {fallen.Count}", sb.ToString());
        }

        private void AdminLift(int number)
        {
            if (!lists.TryGetValue(CallerId, out var list) || DateTime.Now >= list.Expires)
            {
                Respond("Сначала получите список: !grid lift list.");
                return;
            }
            if (number < 1 || number > list.Ids.Count)
            {
                Respond($"В списке {list.Ids.Count} гридов, укажите номер от 1 до {list.Ids.Count}.");
                return;
            }
            long id = list.Ids[number - 1];
            if (!MyEntities.TryGetEntityById(id, out MyCubeGrid grid) || grid.MarkedForClose || grid.Closed)
            {
                Respond($"Грида №{number} ({id}) больше нет.");
                return;
            }
            List<MyCubeGrid> group = Grids.PhysicalGroup(grid);
            MyCubeGrid root = Root(group);
            string label = $"Грид №{number} «{root.DisplayName}» ({root.EntityId})";
            string log = null;
            string error = CheckFallen(group, root, true, out MyPlanet planet, out double depth)
                           ?? LiftGroup(group, root, planet, depth, out log);
            if (error != null)
            {
                Respond($"{label}: {error}");
                return;
            }
            Respond($"{label} поднят на поверхность.");
            RuSpaceToolsPlugin.Log.Info($"grid lift (admin): {CallerForLog} {log}");
        }

        // Why the group is not a fallen grid, or null; the planet is the one closest to the group itself.
        private static string CheckFallen(List<MyCubeGrid> group, MyCubeGrid root, bool checkSpeed, out MyPlanet planet, out double depth)
        {
            depth = 0;
            Vector3D centre = root.PositionComp.WorldAABB.Center;
            planet = MyGamePruningStructure.GetClosestPlanet(centre);
            if (planet == null)
                return "Грид не у планеты.";
            if (group.Any(g => g.IsStatic || g.Physics == null))
                return "Статичные структуры не поднимаются.";
            depth = planet.MinimumRadius - Vector3D.Distance(centre, planet.PositionComp.GetPosition());
            if (depth <= 0)
                return "Грид не под поверхностью планеты.";
            if (checkSpeed && root.Physics.LinearVelocity.Length() <= MinSpeed)
                return $"Грид не падает: его скорость не больше {MinSpeed:0} м/с.";
            return null;
        }

        // Moves the group straight up onto the ground over it. Returns why it failed, or null with the log line.
        private static string LiftGroup(List<MyCubeGrid> group, MyCubeGrid root, MyPlanet planet, double depth, out string log)
        {
            log = null;

            // Teleport also moves everything joined to the group by a constraint from outside: a landing gear locked to the
            // rock would drag the planet's voxel physics along. Unlock such gears; refuse when one stays locked.
            UnlockAnchoredGears(group);
            if (HeldByAnchor(group))
                return "Грид держится шасси за грунт или статичную структуру, а шасси не удаётся отпустить.";

            Vector3D planetCentre = planet.PositionComp.GetPosition();
            Vector3D centre = root.PositionComp.WorldAABB.Center;
            Vector3D up = Vector3D.Normalize(centre - planetCentre);

            // The new centre: every part of the hull ClearanceM over the ground under that very part. The penetration test
            // then only keeps clear of other grids and objects (the voxel physics at the destination is not built yet, it
            // would not see the slopes anyway).
            Vector3D start = planetCentre + up * FootprintHeight(group, centre, up, planet, planetCentre, out int cells);
            double lift = 0;
            using (Hull hull = new Hull(group))
            {
                while (lift <= MaxLift && hull.Penetrates(start + up * lift - centre))
                    lift++;
            }
            if (lift > MaxLift)
                return $"Нет свободного места на поверхности над гридом в пределах {MaxLift:0} м.";

            Vector3D target = start + up * lift;
            Vector3D delta = target - centre;
            double speed = root.Physics.LinearVelocity.Length();
            List<MyCharacter> characters = CharactersInside(group);

            MatrixD matrix = root.WorldMatrix;
            matrix.Translation += delta;
            root.Teleport(matrix);
            Stop(group);
            foreach (MyCharacter character in characters)
            {
                MatrixD characterMatrix = character.WorldMatrix;
                characterMatrix.Translation += delta;
                character.Teleport(characterMatrix);
                Zero(character);
            }
            rezero.Add((group.Select(g => g.EntityId).ToList(), DateTime.Now + RezeroDelay));

            string moved = characters.Count == 0 ? "none" : string.Join(", ", characters.Select(c => c.DisplayName));
            log = FormattableString.Invariant(
                $"lifted grid {root.EntityId} {root.DisplayName} ({group.Count} grids, {group.Sum(g => g.BlocksCount)} blocks) on {planet.StorageName}: ") +
                FormattableString.Invariant(
                $"from {depth:0} m under MinimumRadius at {speed:0.#} m/s, moved {delta.Length():0} m to {target.X:0}:{target.Y:0}:{target.Z:0} ") +
                FormattableString.Invariant($"(ground under {cells} cells); characters moved: {moved}");
            return null;
        }

        // Locked landing gears of the group attached to the rock or a static grid are told to unlock (only working gears can).
        private static void UnlockAnchoredGears(List<MyCubeGrid> group)
        {
            foreach (IMyLandingGear gear in group.SelectMany(g => g.GetFatBlocks<MyLandingGear>()))
            {
                if (gear.IsLocked && IsAnchor(gear.GetAttachedEntity()))
                    gear.Unlock();
            }
        }

        // Whether a body of the group is held by a constraint to the rock or to a static grid (the group itself is all dynamic).
        private static bool HeldByAnchor(List<MyCubeGrid> group)
        {
            foreach (IMyEntity entity in WithChildren(group))
            {
                if (!(entity.Physics is MyPhysicsBody body))
                    continue;
                foreach (HkConstraint constraint in body.Constraints)
                {
                    IMyEntity a = constraint.RigidBodyA.GetEntity(0u);
                    if (IsAnchor(a == entity ? constraint.RigidBodyB.GetEntity(0u) : a))
                        return true;
                }
            }
            return false;
        }

        private static bool IsAnchor(IMyEntity entity)
        {
            IMyEntity top = entity?.GetTopMostParent();
            return top is MyVoxelBase || top is MyCubeGrid grid && grid.IsStatic;
        }

        // The group's grids as penetration shapes, each in its own orientation; tested moved by a delta.
        private sealed class Hull : IDisposable
        {
            private readonly List<(HkShape Shape, Vector3D Position, Quaternion Rotation)> boxes = new List<(HkShape, Vector3D, Quaternion)>();
            private readonly Func<IMyEntity, bool> ignore;

            public Hull(List<MyCubeGrid> group)
            {
                HashSet<MyCubeGrid> own = new HashSet<MyCubeGrid>(group);
                // anything but the group itself, characters (moved along) and floating objects is in the way
                ignore = entity => entity?.GetTopMostParent() is MyCubeGrid g && own.Contains(g) || entity is MyCharacter || entity is MyFloatingObject;
                // the biggest first: the most likely to hit, which ends the test of a step early
                foreach (MyCubeGrid grid in group.OrderByDescending(g => g.BlocksCount))
                {
                    BoundingBox box = grid.PositionComp.LocalAABB;
                    MatrixD matrix = grid.WorldMatrix;
                    boxes.Add((new HkBoxShape(box.HalfExtents), Vector3D.Transform((Vector3D)box.Center, matrix), Quaternion.CreateFromRotationMatrix(matrix)));
                }
            }

            public bool Penetrates(Vector3D delta)
            {
                foreach (var box in boxes)
                {
                    Vector3D position = box.Position + delta;
                    Quaternion rotation = box.Rotation;
                    if (MyEntities.IsShapePenetrating(box.Shape, ref position, ref rotation, ignore, allowSafezones: true))
                        return true;
                }
                return false;
            }

            public void Dispose()
            {
                foreach (var box in boxes)
                    box.Shape.RemoveReference();
            }
        }

        // Characters on foot inside the boxes of the group's grids (pilots move with their cockpits).
        private static List<MyCharacter> CharactersInside(List<MyCubeGrid> group)
        {
            BoundingBoxD all = group.Select(g => g.PositionComp.WorldAABB).Aggregate((a, b) => a.Include(b));
            List<MyEntity> entities = new List<MyEntity>();
            MyGamePruningStructure.GetTopMostEntitiesInBox(ref all, entities);
            List<MyCharacter> inside = new List<MyCharacter>();
            foreach (MyEntity entity in entities)
            {
                if (!(entity is MyCharacter character) || character.IsDead || character.MarkedForClose)
                    continue;
                Vector3D position = character.PositionComp.GetPosition();
                if (group.Any(grid => ((BoundingBoxD)grid.PositionComp.LocalAABB).Inflate(1)
                        .Contains(Vector3D.Transform(position, grid.PositionComp.WorldMatrixNormalizedInv)) != ContainmentType.Disjoint))
                    inside.Add(character);
            }
            return inside;
        }

        // the grids of the group with their blocks and subparts
        private static IEnumerable<IMyEntity> WithChildren(IEnumerable<MyCubeGrid> group)
        {
            foreach (MyCubeGrid grid in group)
            {
                HashSet<IMyEntity> entities = new HashSet<IMyEntity> { grid };
                grid.Hierarchy.GetChildrenRecursive(entities);
                foreach (IMyEntity entity in entities)
                    yield return entity;
            }
        }

        // Teleport gives every body its old velocity back: stop the grids and all bodies of their blocks.
        private static void Stop(IEnumerable<MyCubeGrid> group)
        {
            foreach (IMyEntity entity in WithChildren(group))
            {
                if (entity.Physics != null && entity.Physics.Enabled)
                    Zero(entity);
            }
        }

        private static void Zero(IMyEntity entity)
        {
            if (entity.Physics == null)
                return;
            entity.Physics.LinearVelocity = Vector3.Zero;
            entity.Physics.AngularVelocity = Vector3.Zero;
        }

        // Plugin Update, every tick: lifted groups that move fast again RezeroDelay later are stopped once more.
        public static void Update()
        {
            if (rezero.Count == 0)
                return;
            DateTime now = DateTime.Now;
            for (int i = rezero.Count - 1; i >= 0; i--)
            {
                if (rezero[i].Due > now)
                    continue;
                List<MyCubeGrid> grids = new List<MyCubeGrid>();
                foreach (long id in rezero[i].GridIds)
                {
                    if (MyEntities.TryGetEntityById(id, out MyCubeGrid grid) && !grid.MarkedForClose && grid.Physics != null)
                        grids.Add(grid);
                }
                rezero.RemoveAt(i);
                if (grids.Count == 0)
                    continue;
                MyCubeGrid root = Root(grids);
                double speed = root.Physics.LinearVelocity.Length();
                if (speed <= MinSpeed)
                    continue;
                Stop(grids);
                RuSpaceToolsPlugin.Log.Info($"grid lift: grid {root.EntityId} {root.DisplayName} moved at {speed:0.#} m/s after the lift, stopped again");
            }
        }

        public static void Clear()
        {
            pending.Clear();
            lists.Clear();
            rezero.Clear();
        }

        // Distance from the planet's centre for the group's centre such that every part of the group, kept in its
        // orientation and moved along the vertical, is ClearanceM over the ground under that part. The planet's curvature
        // across a hull is left out (centimetres).
        private static double FootprintHeight(List<MyCubeGrid> group, Vector3D centre, Vector3D up, MyPlanet planet, Vector3D planetCentre, out int cellCount)
        {
            Vector3D east = Vector3D.CalculatePerpendicularVector(up);
            Vector3D north = Vector3D.Cross(up, east);
            double cell = CellSize(group, centre, east, north);
            Dictionary<(int, int), double> lowest = LowestPerCell(group, centre, up, east, north, cell);
            cellCount = lowest.Count;

            VoxelReader voxels = new VoxelReader(planet);
            double height = double.MinValue;
            foreach (var pair in lowest)
            {
                Vector3D over = planetCentre + up * planet.MaximumRadius + east * ((pair.Key.Item1 + 0.5) * cell) + north * ((pair.Key.Item2 + 0.5) * cell);
                Vector3D ground = GroundUnder(planet.GetClosestSurfacePointGlobal(ref over), up, voxels);
                height = Math.Max(height, Vector3D.Dot(ground - planetCentre, up) + ClearanceM - pair.Value);
            }
            return height;
        }

        // CellM, or bigger when the hull's extent across the vertical would give more than MaxCells cells
        private static double CellSize(List<MyCubeGrid> group, Vector3D centre, Vector3D east, Vector3D north)
        {
            double minEast = double.MaxValue, maxEast = double.MinValue, minNorth = double.MaxValue, maxNorth = double.MinValue;
            foreach (MyCubeGrid grid in group)
            {
                MatrixD matrix = grid.WorldMatrix;
                foreach (Vector3 corner in grid.PositionComp.LocalAABB.GetCorners())
                {
                    Vector3D offset = Vector3D.Transform(corner, matrix) - centre;
                    double e = Vector3D.Dot(offset, east), n = Vector3D.Dot(offset, north);
                    minEast = Math.Min(minEast, e);
                    maxEast = Math.Max(maxEast, e);
                    minNorth = Math.Min(minNorth, n);
                    maxNorth = Math.Max(maxNorth, n);
                }
            }
            return Math.Max(CellM, Math.Sqrt((maxEast - minEast) * (maxNorth - minNorth) / MaxCells));
        }

        // The lowest point of the hull in each cell of the horizontal plane, along the vertical from the centre. The boxes'
        // faces are sampled about every cell size (the lowest point of a box over any spot lies on its surface).
        private static Dictionary<(int, int), double> LowestPerCell(List<MyCubeGrid> group, Vector3D centre, Vector3D up, Vector3D east, Vector3D north, double cell)
        {
            Dictionary<(int, int), double> lowest = new Dictionary<(int, int), double>();
            foreach (MyCubeGrid grid in group)
            {
                BoundingBox box = grid.PositionComp.LocalAABB;
                MatrixD matrix = grid.WorldMatrix;
                Vector3 size = box.Size;
                int nx = Math.Max(1, (int)Math.Ceiling(size.X / cell));
                int ny = Math.Max(1, (int)Math.Ceiling(size.Y / cell));
                int nz = Math.Max(1, (int)Math.Ceiling(size.Z / cell));
                // the box corner and the three steps, projected once: a sample is a sum, not a transform
                Vector3D origin = Vector3D.Transform((Vector3D)box.Min, matrix) - centre;
                Vector3D sx = Vector3D.TransformNormal(new Vector3D(size.X / nx, 0, 0), matrix);
                Vector3D sy = Vector3D.TransformNormal(new Vector3D(0, size.Y / ny, 0), matrix);
                Vector3D sz = Vector3D.TransformNormal(new Vector3D(0, 0, size.Z / nz), matrix);
                Vector3D o = Project(origin, east, north, up), px = Project(sx, east, north, up), py = Project(sy, east, north, up), pz = Project(sz, east, north, up);
                for (int ix = 0; ix <= nx; ix++)
                for (int iy = 0; iy <= ny; iy++)
                {
                    // inside the x and y faces only the two z faces are on the surface
                    bool inner = ix > 0 && ix < nx && iy > 0 && iy < ny;
                    for (int iz = 0; iz <= nz; iz += inner ? nz : 1)
                    {
                        Vector3D p = o + px * ix + py * iy + pz * iz;
                        var key = ((int)Math.Floor(p.X / cell), (int)Math.Floor(p.Y / cell));
                        if (!lowest.TryGetValue(key, out double current) || p.Z < current)
                            lowest[key] = p.Z;
                    }
                }
            }
            return lowest;
        }

        // (east, north, up) components of a vector
        private static Vector3D Project(Vector3D v, Vector3D east, Vector3D north, Vector3D up) =>
            new Vector3D(Vector3D.Dot(v, east), Vector3D.Dot(v, north), Vector3D.Dot(v, up));

        // The first rock walking down the vertical from GroundSearchM over the generated surface, the generated surface when
        // there is none (a pit dug deeper than that). As in SentisGameplayImprovements' FallInVoxelDetector (Apache-2.0, despc).
        private static Vector3D GroundUnder(Vector3D generated, Vector3D up, VoxelReader voxels)
        {
            for (double h = GroundSearchM; h > -GroundSearchM; h -= GroundStepM)
            {
                Vector3D point = generated + up * h;
                if (voxels.IsRock(point))
                    return point + up * GroundStepM;
            }
            return generated;
        }

        // The planet's rock content, read in 32-voxel cubes as the column walks reach them: neighbouring columns share them
        // and a column stops at its first rock, so only what is walked is read.
        private sealed class VoxelReader
        {
            private const int Shift = 5;
            private readonly MyPlanet planet;
            private readonly Vector3I size;
            private readonly Dictionary<Vector3I, (MyStorageData Data, Vector3I Min)> chunks = new Dictionary<Vector3I, (MyStorageData, Vector3I)>();

            public VoxelReader(MyPlanet planet)
            {
                this.planet = planet;
                size = planet.Storage.Size;
            }

            public bool IsRock(Vector3D point)
            {
                Vector3I voxel = Vector3I.Floor(point - planet.PositionLeftBottomCorner) + planet.StorageMin;
                if (voxel.X < 0 || voxel.Y < 0 || voxel.Z < 0 || voxel.X >= size.X || voxel.Y >= size.Y || voxel.Z >= size.Z)
                    return false;
                Vector3I key = new Vector3I(voxel.X >> Shift, voxel.Y >> Shift, voxel.Z >> Shift);
                if (!chunks.TryGetValue(key, out var chunk))
                {
                    Vector3I min = new Vector3I(key.X << Shift, key.Y << Shift, key.Z << Shift);
                    Vector3I max = Vector3I.Min(min + ((1 << Shift) - 1), size - 1);
                    MyStorageData data = new MyStorageData(MyStorageDataTypeFlags.Content);
                    data.Resize(min, max);
                    planet.Storage.ReadRange(data, MyStorageDataTypeFlags.Content, 0, min, max);
                    chunks[key] = chunk = (data, min);
                }
                Vector3I local = voxel - chunk.Min;
                return chunk.Data.Content(ref local) >= 128;
            }
        }

        // the group's biggest grid; ties by entity id, so the same grid every time
        private static MyCubeGrid Root(List<MyCubeGrid> group)
        {
            MyCubeGrid root = group[0];
            foreach (MyCubeGrid grid in group)
            {
                if (grid.BlocksCount > root.BlocksCount || grid.BlocksCount == root.BlocksCount && grid.EntityId < root.EntityId)
                    root = grid;
            }
            return root;
        }
    }
}
