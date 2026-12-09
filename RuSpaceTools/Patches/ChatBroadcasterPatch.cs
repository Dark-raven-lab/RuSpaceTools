using System;
using System.Reflection;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Gui;
using Sandbox.ModAPI.Ingame;
using SpaceEngineers.Game.EntityComponents.Blocks;
using Torch.Managers.PatchManager;
using VRage.Game.ModAPI;
using VRage.GameServices;

namespace RuSpaceTools.Patches
{
    // The Chat Broadcast block, both settings off by default:
    //   DisableChatEveryoneBlock — in the "Everyone" mode no character is a valid target, so nobody gets the messages;
    //   SendFactionBroadcastsToFactionChat — the "Faction" mode posts to the owner's faction chat instead of going
    //   through antennas (nothing is sent when the owner has no faction).
    [PatchShim]
    public static class ChatBroadcasterPatch
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

        public static void Patch(PatchContext ctx)
        {
            ctx.GetPattern(Find(typeof(MyChatBroadcastEntityComponent), "IsValidTarget", Instance))
                .Suffixes.Add(Find(typeof(ChatBroadcasterPatch), nameof(IsValidTargetSuffix), Static));
            ctx.GetPattern(Find(typeof(MyChatBroadcastEntityComponent), "TransmitMessageOverAntenna", Instance))
                .Prefixes.Add(Find(typeof(ChatBroadcasterPatch), nameof(TransmitPrefix), Static));
        }

        private static MethodInfo Find(Type type, string name, BindingFlags flags)
        {
            return type.GetMethod(name, flags) ?? throw new MissingMethodException(type.FullName, name);
        }

        private static void IsValidTargetSuffix(MyChatBroadcastEntityComponent __instance, ref bool __result)
        {
            if (RuSpaceToolsPlugin.Config.DisableChatEveryoneBlock && __instance.BroadcastTarget == BroadcastTarget.Everyone)
                __result = false;
        }

        // false skips the antenna transmission
        private static bool TransmitPrefix(MyChatBroadcastEntityComponent __instance, string message)
        {
            if (!RuSpaceToolsPlugin.Config.SendFactionBroadcastsToFactionChat || __instance.BroadcastTarget != BroadcastTarget.Faction
                || !(__instance.Entity is MyFunctionalBlock block))
                return true;

            IMyFaction faction = Ownership.Faction(block.OwnerId);
            if (faction != null)
                MyMultiplayer.Static.SendChatMessage(message, ChatChannel.Faction, faction.FactionId,
                    new ChatMessageCustomData { AuthorName = __instance.CustomName, SenderId = (ulong)block.EntityId });
            return false;
        }
    }
}
