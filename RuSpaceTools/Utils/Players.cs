using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // Player identities and messages to them.
    internal static class Players
    {
        // A player, online or not, by name (the exact spelling first, then ignoring case), Steam id or identity id; null when none.
        public static MyIdentity Find(string nameOrId)
        {
            if (string.IsNullOrWhiteSpace(nameOrId))
                return null;
            nameOrId = nameOrId.Trim();
            ICollection<MyIdentity> identities = MySession.Static.Players.GetAllIdentities();
            MyIdentity identity = identities.FirstOrDefault(i => i.DisplayName == nameOrId);
            if (identity == null && ulong.TryParse(nameOrId, out ulong id))
                identity = identities.FirstOrDefault(i => MySession.Static.Players.TryGetSteamId(i.IdentityId) == id || i.IdentityId == (long)id);
            return identity ?? identities.FirstOrDefault(i => string.Equals(i.DisplayName, nameOrId, StringComparison.OrdinalIgnoreCase));
        }

        // "[TAG] Name" of an identity, its id when there is none.
        public static string Name(long identityId)
        {
            string name = MySession.Static.Players.TryGetIdentity(identityId)?.DisplayName ?? identityId.ToString();
            IMyFaction faction = Ownership.Faction(identityId);
            return faction != null ? $"[{faction.Tag}] {name}" : name;
        }

        // A chat line from the given author to one online player; nothing for an offline one, since a message without
        // a target is a broadcast.
        public static void SendChat(long identityId, string author, string text, Color color)
        {
            if (!MySession.Static.Players.IsPlayerOnline(identityId))
                return;
            ScriptedChatMsg message = new ScriptedChatMsg
            {
                Author = author,
                Text = text,
                Font = MyFontEnum.White,
                Color = color,
                Target = identityId,
            };
            MyMultiplayerBase.SendScriptedChatMessage(ref message);
        }
    }
}
