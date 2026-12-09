using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using VRage.Game.ModAPI;
using VRage.Groups;
using VRageMath;

namespace RuSpaceTools
{
    // Finding grids and their groups.
    internal static class Grids
    {
        // The looked-at grid with everything on its rotors, pistons, hinges and wheels; empty when nothing is hit.
        public static List<MyCubeGrid> LookAtMechanicalGroup(IMyCharacter character, float range = 5000)
        {
            return Nodes(LookAt(character, range, MyCubeGridGroups.Static.Mechanical, out var group) != null ? group : null);
        }

        // The looked-at grid with everything joined to it physically (subgrids, connectors, locked landing gear); empty when nothing is hit.
        public static List<MyCubeGrid> LookAtPhysicalGroup(IMyCharacter character, float range = 500)
        {
            return Nodes(LookAt(character, range, MyCubeGridGroups.Static.Physical, out var group) != null ? group : null);
        }

        // Only the looked-at grid (no subgrids, no connected grids), or null.
        public static MyCubeGrid LookAtGrid(IMyCharacter character, float range = 500)
        {
            return LookAt(character, range, MyCubeGridGroups.Static.Physical, out _);
        }

        // The grid with everything joined to it physically, the grid itself included.
        public static List<MyCubeGrid> PhysicalGroup(MyCubeGrid grid)
        {
            return MyCubeGridGroups.Static.GetGroups(GridLinkTypeEnum.Physical).GetGroupNodes(grid);
        }

        // The grid with the most blocks.
        public static MyCubeGrid Largest(IEnumerable<MyCubeGrid> grids)
        {
            return grids.OrderByDescending(g => g.BlocksCount).First();
        }

        // Locked against edits or damage by the administration.
        public static bool IsAdminProtected(IEnumerable<MyCubeGrid> grids)
        {
            return grids.Any(g => !g.Editable || !g.DestructibleBlocks);
        }

        // Names of the players in the seats and cryo chambers of the grids, offline players in cryo included.
        public static List<string> SeatedPlayers(IEnumerable<MyCubeGrid> grids)
        {
            return grids.SelectMany(g => g.GetFatBlocks<MyCockpit>())
                .Where(c => c.Pilot != null)
                .Select(c => c.Pilot.DisplayName)
                .ToList();
        }

        private static List<MyCubeGrid> Nodes<TGroupData>(MyGroups<MyCubeGrid, TGroupData>.Group group)
            where TGroupData : IGroupData<MyCubeGrid>, new()
        {
            return group == null ? new List<MyCubeGrid>() : group.Nodes.Select(node => node.NodeData).ToList();
        }

        // The closest grid hit by a ray from the character's head (the cross hairs, or the ALT look direction), with its group.
        private static MyCubeGrid LookAt<TGroupData>(IMyCharacter character, float range,
            MyGroups<MyCubeGrid, TGroupData> groups, out MyGroups<MyCubeGrid, TGroupData>.Group closestGroup)
            where TGroupData : IGroupData<MyCubeGrid>, new()
        {
            Matrix head = character.GetHeadMatrix(true, true, false);
            Vector3D from = head.Translation + head.Forward * 0.5f;
            Vector3D to = head.Translation + head.Forward * (range + 0.5f);
            RayD ray = new RayD(from, head.Forward);

            MyCubeGrid closest = null;
            closestGroup = null;
            double closestDistance = double.MaxValue;
            foreach (var group in groups.Groups)
            {
                foreach (var node in group.Nodes)
                {
                    MyCubeGrid grid = node.NodeData;
                    // the cheap box test before the block raycast
                    if (grid?.Physics == null || !ray.Intersects(grid.PositionComp.WorldAABB).HasValue)
                        continue;
                    Vector3I? hit = ((IMyCubeGrid)grid).RayCastBlocks(from, to);
                    if (!hit.HasValue)
                        continue;
                    double distance = Vector3D.Distance(from, grid.GridIntegerToWorld(hit.Value));
                    if (distance < closestDistance)
                    {
                        closestDistance = distance;
                        closest = grid;
                        closestGroup = group;
                    }
                }
            }
            return closest;
        }
    }
}
