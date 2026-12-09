using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // Grid owners, factions and authorship ("built by" with its PCU).
    //
    // A grid's owner is derived by the game (MyCubeGridOwnershipManager): BigOwners are the identities owning the most
    // FUNCTIONAL blocks (owner 0 never counts), SmallOwners everyone owning at least one block.
    internal static class Ownership
    {
        public static IMyFaction Faction(long identityId)
        {
            return MySession.Static.Factions.TryGetPlayerFaction(identityId);
        }

        // Two players without a faction are not "the same faction".
        public static bool SameFaction(long a, long b)
        {
            IMyFaction faction = Faction(a);
            return faction != null && faction == Faction(b);
        }

        // The first non-zero big owner, 0 for an ownerless grid.
        public static long MainOwner(MyCubeGrid grid)
        {
            List<long> owners = grid.BigOwners;
            if (owners.Count > 0 && owners[0] != 0)
                return owners[0];
            return owners.Count > 1 ? owners[1] : 0;
        }

        // The player alone owns most of the grid's functional blocks.
        public static bool IsSoleOwner(MyCubeGrid grid, long identityId)
        {
            return grid.BigOwners.Count == 1 && grid.BigOwners[0] == identityId;
        }

        // The player is one of the big owners, or shares a faction with the main owner.
        public static bool IsOwnerOrFactionMate(MyCubeGrid grid, long identityId)
        {
            return grid.BigOwners.Contains(identityId) || SameFaction(identityId, MainOwner(grid));
        }

        // The check the game makes when building (admins with "ignore PCU" pass): making the player the author of these
        // grids (TakeOver) must stay within the world limits. Returns the refusal, or null. action: "захват", "покупка".
        public static string CheckWorldLimits(IEnumerable<MyCubeGrid> grids, long identityId, string action)
        {
            // Only blocks whose author counts against a different limits object take new room: with GLOBALLY limits all
            // players share one object (only NPC-built blocks count), with PER_FACTION the player's own faction shares one.
            MyBlockLimits newLimits = MySession.Static.Players.TryGetIdentity(identityId)?.BlockLimits;
            Dictionary<long, bool> sharesLimits = new Dictionary<long, bool>();
            Dictionary<string, int> blocksPerType = new Dictionary<string, int>();
            int pcu = 0, blocks = 0;
            foreach (MySlimBlock block in grids.SelectMany(g => g.CubeBlocks))
            {
                if (block.BuiltBy == identityId)
                    continue;
                if (!sharesLimits.TryGetValue(block.BuiltBy, out bool shared))
                {
                    MyBlockLimits oldLimits = MySession.Static.Players.TryGetIdentity(block.BuiltBy)?.BlockLimits;
                    shared = oldLimits != null && ReferenceEquals(oldLimits, newLimits);
                    sharesLimits[block.BuiltBy] = shared;
                }
                if (shared)
                    continue;
                pcu += block.ComponentStack.IsFunctional ? block.BlockDefinition.PCU : MyCubeBlockDefinition.PCU_CONSTRUCTION_STAGE_COST;
                blocks++;
                string limitType = block.BlockDefinition.GetLimitType();
                if (limitType != null)
                    blocksPerType[limitType] = blocksPerType.TryGetValue(limitType, out int n) ? n + 1 : 1;
            }

            switch (MySession.Static.IsWithinWorldLimits(blocksPerType, null, identityId, pcu, blocks))
            {
                case MySession.LimitResult.Passed:
                    return null;
                case MySession.LimitResult.PCU:
                    return $"Недостаточно PCU: {action} добавит {pcu}, доступно {newLimits?.PCU ?? 0}.";
                case MySession.LimitResult.MaxBlocksPerPlayer:
                    return $"Превышен лимит блоков: {action} добавит {blocks} блоков.";
                case MySession.LimitResult.BlockTypeLimit:
                    return "Превышен лимит на количество блоков одного из типов.";
                case MySession.LimitResult.NoFaction:
                    return "На сервере лимиты считаются по фракциям: сначала вступите во фракцию.";
                default:
                    return "Будут превышены лимиты мира.";
            }
        }

        // Makes the player the author of every block (moving the PCU) and stops the game from despawning an NPC grid.
        // Authorship moves the way MyBlockLimits does it on the server: MyCubeGrid.TransferBlocksBuiltByID updates the
        // blocks and the limits, TransferBlocksBuiltByIDClient tells the clients.
        public static void TakeOver(MyCubeGrid grid, long newAuthor)
        {
            foreach (long oldAuthor in grid.CubeBlocks.Select(b => b.BuiltBy).Where(id => id != newAuthor).Distinct().ToList())
            {
                grid.TransferBlocksBuiltByID(oldAuthor, newAuthor);
                MyMultiplayer.RaiseStaticEvent(x => MyBlockLimits.TransferBlocksBuiltByIDClient, grid.EntityId, oldAuthor, newAuthor);
            }

            // NPC claim timer (MyNPCGridClaimSessionComponent removes NPC-built blocks when it runs out) and global
            // encounter despawn: clearing the flag unregisters the grid from both
            if (grid.IsNpcSpawnedGrid)
                grid.IsNpcSpawnedGrid = false;
            // OnGridChanged makes MyEncounterGenerator persist a random encounter and MyNeutralShipSpawner stop
            // tracking (and despawning) a cargo ship
            grid.RaiseGridChanged();
        }
    }
}
