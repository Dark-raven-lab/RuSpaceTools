using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // !claim: takes over the authorship ("built by", with its PCU) of a grid the player already mostly owns. Block owners
    // stay as they are: blocks the player doesn't own yet still have to be hacked, like after the vanilla NPC-grid claim.
    public class ClaimCommand : PluginCommandModule
    {
        // how far the player may stand from the grid
        private const int Range = 50;

        [Command("claim", "Стать автором (забрать PCU) грида, на который вы смотрите, если большая часть его блоков уже ваша")]
        [Permission(MyPromoteLevel.None)]
        public void Claim()
        {
            if (!Enabled(Config.Claim) || !HasCharacter())
                return;
            long playerId = Context.Player.IdentityId;
            // a faction is optional: without one the leader rules don't apply
            IMyFaction faction = Ownership.Faction(playerId);
            bool leader = faction != null && (faction.IsLeader(playerId) || faction.IsFounder(playerId));
            if (faction != null && Config.ClaimOnlyForLeaders && !leader)
            {
                Respond("Вы не основатель и не лидер фракции.");
                return;
            }

            // the grid with everything on its rotors, pistons and hinges: checked and transferred as one
            List<MyCubeGrid> grids = Grids.LookAtMechanicalGroup(Context.Player.Character, Range);
            if (grids.Count == 0)
            {
                Respond($"Грид не найден: смотрите на него с расстояния не больше {Range} м.");
                return;
            }
            if (Grids.IsAdminProtected(grids))
            {
                Respond("Грид под защитой администрации.");
                RuSpaceToolsPlugin.Log.Warn($"claim: {CallerForLog} tried to claim admin-protected grid {Describe(grids)}");
                return;
            }
            if (grids.Any(g => MySession.Static.Factions.GetStationByGridId(g.EntityId) != null))
            {
                Respond("Станции экономики захватить нельзя.");
                return;
            }

            // Every refusal comes before any authorship changes. The share is counted over the whole group, so subgrids
            // with only ownerless blocks (rotor tops, armor) go along with the main grid.
            int counted = 0, mine = 0, nonFunctional = 0;
            foreach (MyCubeBlock block in grids.SelectMany(g => g.GetFatBlocks()))
            {
                if (block.OwnerId == 0)
                    continue;
                // non-functional blocks don't count, except in the faction-only mode where any foreign block refuses the claim
                if (!block.IsFunctional && !Config.ClaimOnlyFactionGrids)
                {
                    nonFunctional++;
                    continue;
                }
                counted++;
                switch (block.GetUserRelationToOwner(playerId))
                {
                    case MyRelationsBetweenPlayerAndBlock.Owner:
                        mine++;
                        break;
                    case MyRelationsBetweenPlayerAndBlock.FactionShare:
                        if (faction != null && Config.ClaimFactionGridsOnlyLeaders && !leader)
                        {
                            Respond("Захватывать фракционные гриды могут только основатель и лидеры.");
                            return;
                        }
                        mine++;
                        break;
                    case MyRelationsBetweenPlayerAndBlock.Neutral:
                    case MyRelationsBetweenPlayerAndBlock.Enemies:
                    case MyRelationsBetweenPlayerAndBlock.Friends:
                        if (Config.ClaimOnlyFactionGrids)
                        {
                            Respond("Грид не принадлежит вашей фракции, захват невозможен.");
                            return;
                        }
                        break;
                }
            }
            if (counted == 0)
            {
                Respond("На гриде нет учитываемых блоков с владельцем.");
                return;
            }

            double percent = mine * 100.0 / counted;
            string share = $"ваша доля {percent:0.#}%, требуется {Config.ClaimPercent}%"
                + (nonFunctional > 0 ? $", нерабочие блоки не учитываются ({nonFunctional})" : "");
            if (percent < Config.ClaimPercent)
            {
                Respond($"Недостаточно блоков: {share}.");
                return;
            }
            // the PCU moves to the player
            string refusal = Ownership.CheckWorldLimits(grids, playerId, "захват");
            if (refusal != null)
            {
                Respond(refusal);
                return;
            }

            foreach (MyCubeGrid grid in grids)
                Ownership.TakeOver(grid, playerId);
            string names = string.Join(", ", grids.Select(g => $"«{g.DisplayName}»"));
            Respond((grids.Count == 1 ? $"Вы стали автором грида {names}" : $"Вы стали автором гридов ({grids.Count}): {names}")
                + $", их PCU теперь ваш; {share}. Владельцы блоков не менялись: чужие блоки нужно взломать.");
            RuSpaceToolsPlugin.Log.Info($"claim: {CallerForLog} claimed {Describe(grids)} with {percent:0.#}%");
        }

        private static string Describe(List<MyCubeGrid> grids)
        {
            return string.Join(", ", grids.Select(g => $"{g.EntityId} {g.DisplayName}"));
        }
    }
}
