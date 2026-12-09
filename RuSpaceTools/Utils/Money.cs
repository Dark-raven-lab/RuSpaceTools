using Sandbox.Game.GameSystems.BankingAndCurrency;

namespace RuSpaceTools
{
    // Bank accounts of players (by identity) and factions (by faction id).
    internal static class Money
    {
        // 0 when there is no account
        public static long Balance(long ownerId)
        {
            return MyBankingSystem.Static.TryGetAccountInfo(ownerId, out MyAccountInfo info) ? info.Balance : 0;
        }

        public static bool HasAccount(long ownerId)
        {
            return MyBankingSystem.Static.TryGetAccountInfo(ownerId, out _);
        }

        // No balance check: callers check it before they ask for the confirmation.
        public static void Take(long ownerId, long amount)
        {
            if (amount > 0)
                MyBankingSystem.ChangeBalance(ownerId, -amount);
        }

        public static void Give(long ownerId, long amount)
        {
            if (amount > 0)
                MyBankingSystem.ChangeBalance(ownerId, amount);
        }

        // "1 234 567 SC" in the server's currency
        public static string Format(long amount)
        {
            return $"{amount:n0} {MyBankingSystem.BankingSystemDefinition.CurrencyShortName}";
        }
    }
}
