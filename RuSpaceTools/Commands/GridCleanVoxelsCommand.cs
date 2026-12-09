using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ParallelTasks;
using Sandbox;
using Sandbox.Engine.Multiplayer;
using Sandbox.Engine.Voxels;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Components;
using VRage.Voxels;
using VRageMath;

namespace RuSpaceTools
{
    // !grid cleanvoxels: cuts the voxels out of the cells taken by the blocks of the caller's and ownerless static grids in the looked-at group.
    // Each cut is a box turned with its grid, made the way vanilla Voxel Hand makes one: MyVoxelGenerator.CutOutShape on the
    // server and the broadcast PerformVoxelOperationBox_Implementation event that repeats it on the clients.
    // The boxes are made and the voxels counted on a background thread, the cuts are spread over ticks. A big grid is cleaned
    // in portions of CleanVoxelsMaxM3, nearest boxes first, the rest is left for the next commands.
    public class GridCleanVoxelsCommand : PluginCommandModule
    {
        private const float LookRange = 100;
        // Longest side of one box. Cutting scans the box's world AABB, which for a turned grid grows as the cube of the side,
        // so long rows of blocks are split. With a volume limit the side is smaller, so that one box fits into a portion.
        private const double MaxBoxSide = 20;
        // A shape cuts fully only 1 m inside its faces and fades to nothing 1 m outside (MyShape.SignedDistanceToDensity).
        // Cuts do not add up (each leaves the smaller content), so two boxes meeting at a face would leave a half-full
        // film there; a box grows by this much through every face that other blocks of the grid continue behind.
        private const double Fade = 1;
        // voxels in the AABBs of the cuts done in one tick (at least one cut a tick)
        private const long CutVoxelsPerTick = 20000;
        // what one cut costs besides its voxels: the storage write, the notifications and the event to every client
        private const long CutOverheadVoxels = 2000;
        // Clients run every box operation as a parallel task (MyFakes.VOXELHAND_PARALLEL), and CutOutShape reads and writes
        // back its whole range, so two overlapping cuts running at once on a client lose one of them there. A cut waits this
        // long after any cut it overlaps was sent; vanilla avoids it by refusing an operation while one is in progress.
        private const int CutSpacingTicks = 30;
        // what CutOutShape reads and writes around the shape's AABB (one voxel, rounded to whole voxels)
        private const double CutRangeMargin = 2;
        // queued cuts looked at in one tick, so a long queue waiting on its neighbours costs little
        private const int CutCandidatesPerTick = 200;
        // SentisOptimisations' VoxelProtectorPatch silently drops every cut whose center is this close to a working protector
        private const double ProtectorRadius = 300;

        private static readonly Vector3I[] Axes = { Vector3I.UnitX, Vector3I.UnitY, Vector3I.UnitZ };

        private static readonly MethodInfo boxOperationMethod = typeof(MyVoxelBase).GetMethod("PerformVoxelOperationBox_Implementation",
            BindingFlags.Instance | BindingFlags.NonPublic);

        // SentisOptimisations' VoxelProtectorPatch.Protectors, null without the plugin
        private static readonly Lazy<FieldInfo> protectorsField = new Lazy<FieldInfo>(() => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("SentisOptimisationsPlugin.VoxelProtectorPatch", false))
            .FirstOrDefault(t => t != null)
            ?.GetField("Protectors", BindingFlags.Static | BindingFlags.Public));

        private static readonly Cooldowns cooldowns = new Cooldowns();
        // the counted request waiting for the confirming repeat
        private static readonly Confirmations<Request> pending = new Confirmations<Request>("grid cleanvoxels", 10);
        // paid cuts, done a few a tick so neither the server nor the clients get them all at once
        private static readonly List<Cut> queue = new List<Cut>();
        // cuts sent in the last CutSpacingTicks: the range they touch and the tick they were sent
        private static readonly List<(MyVoxelBase Map, BoundingBoxD Range, int Tick)> recent = new List<(MyVoxelBase, BoundingBoxD, int)>();
        private static int tick;
        // one count at a time on the whole server: the identity of the player it is for, 0 when none
        private static long countingFor;

        private struct Cut
        {
            public MyVoxelBase Map;
            public BoundingBoxD Box;
            public MatrixD Matrix;
            public BoundingBoxD World;
            public long Voxels;
        }

        // one grid to clean, as it was when counted
        private class GridBoxes
        {
            public MyCubeGrid Grid;
            public MatrixD Matrix;
            public int Blocks;
            // the cells of each block, read on the game thread; the boxes are made from them on the background thread
            public List<(Vector3I Min, Vector3I Max)> BlockCells;
            public List<(BoundingBoxD Local, BoundingBoxD World)> Boxes;
        }

        // a voxel map near the grids, with everything the background thread needs read on the game thread
        private class MapRegion
        {
            public MyVoxelBase Map;
            public VRage.Game.Voxels.IMyStorage Storage;
            public BoundingBoxD WorldAABB;
            public MatrixD WorldMatrixInv;
            // storage voxel coordinate → world (MyVoxelCoordSystems.VoxelCoordToWorldPosition)
            public MatrixD StorageToWorld;
            public Vector3D StorageOffset;
            public Vector3I Limit;
        }

        private class Request
        {
            public MyCubeGrid Main;
            public List<GridBoxes> Grids;
            public List<Cut> Cuts;
            // in content units, 255 = 1 m³
            public long Removed;
            public long Cost;
            // the boxes counted are only the nearest part, some were left for the next commands
            public bool Partial;
            // set by the background thread instead of cuts
            public string Error;

            public override string ToString() => $"grid {Main?.EntityId} {Main?.DisplayName}, {Removed / 255.0:0.#} m3, {Cost} SC";
        }

        [Command("grid cleanvoxels", "Удалить грунт внутри блоков своей или ничейной статичной структуры, на которую вы смотрите, повтор в течение 10 секунд — подтверждение и оплата")]
        [Permission(MyPromoteLevel.None)]
        public void CleanVoxels()
        {
            ConfigFile config = Config;
            if (!Enabled(config.CleanVoxels) || !HasCharacter())
                return;
            if (boxOperationMethod == null)
            {
                Respond("Команда не работает с этой версией игры.");
                RuSpaceToolsPlugin.Log.Error("grid cleanvoxels: MyVoxelBase.PerformVoxelOperationBox_Implementation not found");
                return;
            }
            // CutOutShape does nothing then, the money would be gone for nothing
            if (!MySession.Static.EnableVoxelDestruction)
            {
                Respond("В этом мире выключено разрушение вокселей.");
                return;
            }
            if (!CooldownOver(cooldowns))
                return;
            long playerId = Context.Player.IdentityId;
            bool admin = IsAdmin;
            List<MyCubeGrid> group = Grids.LookAtMechanicalGroup(Context.Player.Character, LookRange)
                .Where(g => g.Physics != null)
                .ToList();
            if (group.Count == 0)
            {
                Respond($"Грид не найден. Смотрите на свой грид с расстояния до {LookRange:0} м.");
                return;
            }
            if (!NotAdminProtected(group))
                return;
            // only static grids: the cuts are made where the grid was when counted, a ship or a rotor top may have moved since
            List<MyCubeGrid> statics = group.Where(g => g.IsStatic).ToList();
            if (statics.Count == 0)
            {
                Respond("Команда работает только для статичных структур.");
                return;
            }
            // only the caller's own and ownerless grids are cleaned, other players' grids of the group are left as they are
            List<MyCubeGrid> own = admin ? statics : statics.Where(g => g.BigOwners.Count == 0 || Ownership.IsSoleOwner(g, playerId)).ToList();
            if (own.Count == 0)
            {
                Respond("Грид принадлежит не вам.");
                return;
            }
            MyCubeGrid main = Grids.Largest(own);

            // the repeat within the time, at the same grids that have not changed: the count of the first input is used again
            if (pending.TryGet(playerId, out Request previous) && previous.Main == main && IsUnchanged(previous.Grids, own))
            {
                Finish(previous, admin);
                return;
            }

            if (countingFor != 0)
            {
                Respond(countingFor == playerId ? "Грунт ещё считается, подождите." : "Сервер считает грунт для другого игрока, повторите через пару секунд.");
                return;
            }

            bool limited = !admin && config.CleanVoxelsMaxM3 > 0;
            long maxRemoved = limited ? config.CleanVoxelsMaxM3 * 255 : long.MaxValue;
            // a box completely in the ground, faces grown by Fade on both sides, still within one portion
            double maxSide = limited ? Math.Min(MaxBoxSide, Math.Pow(config.CleanVoxelsMaxM3, 1 / 3.0) - 2 * Fade) : MaxBoxSide;

            Request request = new Request { Main = main, Grids = new List<GridBoxes>() };
            BoundingBoxD all = BoundingBoxD.CreateInvalid();
            foreach (MyCubeGrid g in own)
            {
                request.Grids.Add(new GridBoxes
                {
                    Grid = g,
                    Matrix = g.WorldMatrix,
                    Blocks = g.BlocksCount,
                    BlockCells = g.GetBlocks().Select(b => (b.Min, b.Max)).ToList(),
                });
                all.Include(g.PositionComp.WorldAABB);
            }
            all.Inflate(Fade);
            List<MyVoxelBase> maps = new List<MyVoxelBase>();
            MyGamePruningStructure.GetAllVoxelMapsInBox(ref all, maps);
            List<MapRegion> regions = maps.Select(m => m.RootVoxel)
                .Where(m => m != null && !m.MarkedForClose && m.Storage != null)
                .Distinct()
                .Select(m => new MapRegion
                {
                    Map = m,
                    Storage = m.Storage,
                    WorldAABB = m.PositionComp.WorldAABB,
                    WorldMatrixInv = m.PositionComp.WorldMatrixNormalizedInv,
                    StorageToWorld = MatrixD.CreateTranslation(-(Vector3D)m.SizeInMetresHalf) * m.PositionComp.WorldMatrixRef,
                    StorageOffset = new Vector3D(m.StorageMin) + m.SizeInMetresHalf,
                    Limit = m.Storage.Size - 1,
                })
                .ToList();
            if (regions.Count == 0)
            {
                RespondNoVoxels(main);
                return;
            }

            Vector3D from = Context.Player.Character.PositionComp.GetPosition();
            countingFor = playerId;
            try
            {
                // a background thread, not a game worker: a big grid can take a while
                Parallel.StartBackground(() =>
                {
                    try
                    {
                        foreach (GridBoxes boxes in request.Grids)
                        {
                            boxes.Boxes = SplitIntoBoxes(boxes.BlockCells, boxes.Grid.GridSize, maxSide)
                                .Select(b => (b, b.TransformFast(boxes.Matrix)))
                                .ToList();
                            boxes.BlockCells = null;
                        }
                        CountRemoved(request, regions, maxRemoved, from);
                    }
                    catch (Exception e)
                    {
                        request.Error = "Не удалось посчитать воксели.";
                        RuSpaceToolsPlugin.Log.Error(e, "grid cleanvoxels: count failed");
                    }
                    finally
                    {
                        // back on the game thread; nothing there catches exceptions of invoked actions, they would crash the server
                        MySandboxGame.Static.Invoke(() =>
                        {
                            countingFor = 0;
                            try
                            {
                                Finish(request, admin);
                            }
                            catch (Exception e)
                            {
                                RuSpaceToolsPlugin.Log.Error(e, "grid cleanvoxels: finish failed");
                            }
                        }, "grid cleanvoxels");
                    }
                });
            }
            catch
            {
                countingFor = 0;
                throw;
            }
        }

        // The rest of the command on the game thread, once the request is counted: checks, the question or the payment.
        private void Finish(Request request, bool admin)
        {
            // dead, left the game or the session is unloading
            if (Context.Player?.Character == null || MySession.Static == null)
                return;
            ConfigFile config = Config;
            long playerId = Context.Player.IdentityId;
            MyCubeGrid main = request.Main;
            if (request.Error != null)
            {
                Respond(request.Error);
                return;
            }
            double volume = request.Removed / 255.0;
            if (volume < 0.5)
            {
                RespondNoVoxels(main);
                return;
            }
            long cubicMeters = (long)Math.Ceiling(volume);

            // checked before payment: both would make the game skip the cut after the money is gone
            if (IsNearProtector(request.Cuts))
            {
                Respond("Рядом работает защита вокселей, грунт здесь удалить нельзя.");
                return;
            }
            long characterId = Context.Player.Character.EntityId;
            ulong steamId = Context.Player.SteamUserId;
            if (request.Cuts.Any(c => !MySessionComponentSafeZones.IsActionAllowed(c.World, MySafeZoneAction.Drilling, characterId, steamId)))
            {
                Respond("Грид в безопасной зоне, где запрещено бурение.");
                return;
            }

            // admins clean for free
            long cost = admin ? 0 : Math.Max(0, config.CleanVoxelsBaseCost) + cubicMeters * Math.Max(0, config.CleanVoxelsCostPerM3);
            long balance = Money.Balance(playerId);
            if (balance < cost)
            {
                Respond($"Недостаточно денег: удаление стоит {cost:n0} SC, у вас {balance:n0} SC.");
                return;
            }

            // the first time (or another grid, another price, or too late) only asks
            if (!pending.TryGet(playerId, out Request asked) || asked.Main != main || asked.Cost != cost)
            {
                request.Cost = cost;
                pending.Ask(playerId, request);
                Respond($"Будет удалено ≈{cubicMeters:n0} м³ вокселей внутри грида.\n" +
                    (cost > 0 ? $" Стоимость {cost:n0} SC.\n" : "") + $"Повторите для подтверждения в течение {pending.Seconds} секунд.");
                return;
            }
            pending.Cancel(playerId);

            Money.Take(playerId, cost);
            queue.AddRange(request.Cuts);

            if (!admin)
                cooldowns.Start(playerId, config.CleanVoxelsCooldownSeconds);
            Respond($"Воксели внутри блоков «{main.DisplayName}» удаляются." + (!request.Partial ? "" :
                admin || config.CleanVoxelsCooldownSeconds <= 0 ? " Для остального повторите команду." : $" Для остального повторите команду через {config.CleanVoxelsCooldownSeconds} сек."));
            RuSpaceToolsPlugin.Log.Info($"grid cleanvoxels: {CallerForLog} cleaned grid {main.EntityId} {main.DisplayName}, " +
                $"{request.Grids.Count} grid(s), {request.Cuts.Count} cut(s), {volume:0.#} m3{(request.Partial ? " (portion)" : "")}, paid {cost} SC");
        }

        private void RespondNoVoxels(MyCubeGrid main)
        {
            Respond($"Внутри блоков грида «{main.DisplayName}» нет вокселей.");
        }

        // Called every tick from the plugin.
        public static void Update()
        {
            tick++;
            recent.RemoveAll(r => tick - r.Tick >= CutSpacingTicks);
            long budget = CutVoxelsPerTick;
            for (int i = 0; i < queue.Count && i < CutCandidatesPerTick && budget > 0; )
            {
                Cut cut = queue[i];
                MyVoxelBase map = cut.Map;
                BoundingBoxD range = cut.World.GetInflated(CutRangeMargin);
                if (recent.Any(r => r.Map == map && r.Range.Intersects(range)))
                {
                    i++;
                    continue;
                }
                queue.RemoveAt(i);
                if (map.MarkedForClose || map.Storage == null)
                    continue;
                budget -= cut.Voxels + CutOverheadVoxels;
                recent.Add((map, range, tick));
                try
                {
                    var shape = new MyShapeBox { Transformation = cut.Matrix, Boundaries = cut.Box };
                    map.BeforeContentChanged = true;
                    MyVoxelGenerator.CutOutShape(map, shape, true);
                    MyMultiplayer.RaiseEvent(map.RootVoxel,
                        x => (Action<BoundingBoxD, MatrixD, byte, MyVoxelBase.OperationType>)Delegate.CreateDelegate(
                            typeof(Action<BoundingBoxD, MatrixD, byte, MyVoxelBase.OperationType>), x, boxOperationMethod),
                        cut.Box, cut.Matrix, (byte)0, MyVoxelBase.OperationType.Cut);
                }
                catch (Exception e)
                {
                    RuSpaceToolsPlugin.Log.Error(e, "grid cleanvoxels: cut failed");
                }
            }
        }

        // the session is unloading: its voxel maps are gone
        public static void Clear()
        {
            queue.Clear();
            recent.Clear();
            pending.Clear();
            countingFor = 0;
        }

        // the same grids, with as many blocks, not moved by more than a centimeter or turned
        private static bool IsUnchanged(List<GridBoxes> counted, List<MyCubeGrid> grids)
        {
            if (counted.Count != grids.Count)
                return false;
            foreach (GridBoxes boxes in counted)
            {
                MyCubeGrid g = boxes.Grid;
                if (g.MarkedForClose || !grids.Contains(g) || g.BlocksCount != boxes.Blocks)
                    return false;
                MatrixD now = g.WorldMatrix;
                if (Vector3D.DistanceSquared(now.Translation, boxes.Matrix.Translation) > 0.0001 ||
                    Vector3D.Dot(now.Forward, boxes.Matrix.Forward) < 0.99999 || Vector3D.Dot(now.Up, boxes.Matrix.Up) < 0.99999)
                    return false;
            }
            return true;
        }

        // The grid's occupied cells merged into boxes in grid-local meters: rows along X, then rows stacked along Y,
        // then layers along Z, no side longer than maxSide (at least one cell). A face with other occupied cells right behind it grows by Fade.
        private static List<BoundingBoxD> SplitIntoBoxes(List<(Vector3I Min, Vector3I Max)> blocks, float gridSize, double maxSide)
        {
            HashSet<Vector3I> occupied = new HashSet<Vector3I>(blocks.SelectMany(b => Cells(b.Min, b.Max - b.Min + 1)));
            HashSet<Vector3I> cells = new HashSet<Vector3I>(occupied);
            int maxCells = Math.Max(1, (int)(maxSide / gridSize));
            List<BoundingBoxD> boxes = new List<BoundingBoxD>();
            foreach (Vector3I start in occupied.OrderBy(c => c.Z).ThenBy(c => c.Y).ThenBy(c => c.X))
            {
                if (!cells.Contains(start))
                    continue;
                // grow along X, then Y, then Z while the whole next layer is still free
                Vector3I size = Vector3I.One;
                foreach (Vector3I axis in Axes)
                    while (Vector3I.Dot(size, axis) < maxCells && Cells(start + size * axis, Layer(size, axis)).All(cells.Contains))
                        size += axis;
                foreach (Vector3I cell in Cells(start, size))
                    cells.Remove(cell);

                Vector3D min = (new Vector3D(start) - 0.5) * gridSize;
                Vector3D max = (new Vector3D(start + size - 1) + 0.5) * gridSize;
                // the layer of cells just outside each face
                foreach (Vector3I axis in Axes)
                {
                    if (Cells(start - axis, Layer(size, axis)).Any(occupied.Contains))
                        min -= Fade * new Vector3D(axis);
                    if (Cells(start + size * axis, Layer(size, axis)).Any(occupied.Contains))
                        max += Fade * new Vector3D(axis);
                }
                boxes.Add(new BoundingBoxD(min, max));
            }
            return boxes;
        }

        // the size of a one-cell layer across the axis of a box of the given size
        private static Vector3I Layer(Vector3I size, Vector3I axis)
        {
            return size + (Vector3I.One - size) * axis;
        }

        private static IEnumerable<Vector3I> Cells(Vector3I corner, Vector3I size)
        {
            for (int z = 0; z < size.Z; z++)
                for (int y = 0; y < size.Y; y++)
                    for (int x = 0; x < size.X; x++)
                        yield return corner + new Vector3I(x, y, z);
        }

        // The storage voxel range CutOutShape works on for a shape with this world AABB (MyVoxelGenerator.WorldAABBToVoxelStorageMinMax).
        private static void ToStorageRange(MapRegion region, BoundingBoxD world, out Vector3I min, out Vector3I max)
        {
            BoundingBoxD local = world.TransformFast(region.WorldMatrixInv);
            local.Translate(region.StorageOffset);
            min = Vector3I.Floor(local.Min);
            max = Vector3I.Ceiling(local.Max);
            Vector3I.Clamp(ref min, ref Vector3I.Zero, ref region.Limit, out min);
            Vector3I.Clamp(ref max, ref Vector3I.Zero, ref region.Limit, out max);
        }

        // On a background thread. Takes the boxes nearest to the player first and counts what CutOutShape would take out with them,
        // one after another: the same voxel ranges and formula; a voxel keeps the least content any taken box leaves in it,
        // so it is counted once. A box that would go over maxRemoved (unless it is the first) ends the portion.
        // Fills the request's cuts (boxes that take out anything more), Removed and Partial.
        private static void CountRemoved(Request request, List<MapRegion> regions, long maxRemoved, Vector3D from)
        {
            request.Cuts = new List<Cut>();
            MyStorageData data = new MyStorageData();
            Dictionary<MapRegion, Dictionary<Vector3I, byte>> left = regions.ToDictionary(r => r, r => new Dictionary<Vector3I, byte>());
            // what the current box would change, applied only when it is taken
            var changes = new List<(Dictionary<Vector3I, byte> Left, Vector3I Voxel, byte NewLeft)>();
            var boxCuts = new List<Cut>();

            var order = request.Grids
                .SelectMany(g => g.Boxes.Select(b => (Grid: g, Box: b)))
                .OrderBy(b => Vector3D.DistanceSquared(b.Box.World.Center, from))
                .ToList();
            var worldToGrid = request.Grids.ToDictionary(g => g, g => MatrixD.Invert(g.Matrix));
            foreach (var (grid, (box, world)) in order)
            {
                Vector3D center = box.Center;
                Vector3D half = box.HalfExtents;
                long boxRemoved = 0;
                changes.Clear();
                boxCuts.Clear();
                foreach (MapRegion region in regions)
                {
                    if (!region.WorldAABB.Intersects(world))
                        continue;
                    ToStorageRange(region, world, out Vector3I min, out Vector3I max);
                    // in the air or in space
                    if (region.Storage is MyStorageBase storage)
                    {
                        BoundingBoxI range = new BoundingBoxI(min, max);
                        if (storage.Intersect(ref range, 0, false) == ContainmentType.Disjoint)
                            continue;
                    }

                    data.Resize(min, max);
                    MyVoxelRequestFlags flags = MyVoxelRequestFlags.ConsiderContent;
                    region.Storage.ReadRange(data, MyStorageDataTypeFlags.Content, 0, min, max, ref flags);
                    byte[] content = data[MyStorageDataTypeEnum.Content];
                    Dictionary<Vector3I, byte> mapLeft = left[region];
                    MatrixD toGrid = region.StorageToWorld * worldToGrid[grid];
                    long removedBefore = boxRemoved;
                    int index = 0;
                    for (int z = min.Z; z <= max.Z; z++)
                        for (int y = min.Y; y <= max.Y; y++)
                            for (int x = min.X; x <= max.X; x++, index++)
                            {
                                byte voxel = content[index];
                                if (voxel == 0)
                                    continue;
                                Vector3D p = Vector3D.Transform(new Vector3D(x, y, z), toGrid);
                                // MyShapeBox.GetVolume
                                float distance = (float)(Vector3D.Abs(p - center) - half).Max();
                                if (distance >= 1f)
                                    continue;
                                float volume = MathHelper.Clamp(-distance, -1f, 1f) * 0.5f + 0.5f;
                                int rest = Math.Min((int)(255f - volume * 255f), voxel);
                                // what other boxes leave is never above the content
                                if (rest >= voxel)
                                    continue;
                                Vector3I key = new Vector3I(x, y, z);
                                int before = mapLeft.TryGetValue(key, out byte previous) ? previous : voxel;
                                if (rest < before)
                                {
                                    boxRemoved += before - rest;
                                    changes.Add((mapLeft, key, (byte)rest));
                                }
                            }
                    if (boxRemoved > removedBefore)
                    {
                        long voxels = (long)(max.X - min.X + 1) * (max.Y - min.Y + 1) * (max.Z - min.Z + 1);
                        boxCuts.Add(new Cut { Map = region.Map, Box = box, Matrix = grid.Matrix, World = world, Voxels = voxels });
                    }
                }
                if (boxRemoved == 0)
                    continue;
                if (request.Cuts.Count > 0 && request.Removed + boxRemoved > maxRemoved)
                {
                    request.Partial = true;
                    return;
                }
                foreach (var change in changes)
                    change.Left[change.Voxel] = change.NewLeft;
                request.Removed += boxRemoved;
                request.Cuts.AddRange(boxCuts);
            }
        }

        // Whether any cut is near a working protector, as SentisOptimisations sees them; none without the plugin.
        private static bool IsNearProtector(List<Cut> cuts)
        {
            if (!(protectorsField.Value?.GetValue(null) is IEnumerable protectors))
                return false;
            const double radiusSquared = ProtectorRadius * ProtectorRadius;
            foreach (object item in protectors)
            {
                if (!(item is IMyFunctionalBlock block) || !block.Enabled || !block.IsFunctional)
                    continue;
                Vector3D position = block.GetPosition();
                if (cuts.Any(c => Vector3D.DistanceSquared(position, c.World.Center) < radiusSquared))
                    return true;
            }
            return false;
        }
    }
}
