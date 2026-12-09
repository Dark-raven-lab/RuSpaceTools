using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game;
using VRage.Game.ModAPI;
using VRageMath;

namespace RuSpaceTools
{
    // Players selling grids to each other: !grid sell puts the looked-at grid up for sale with a temporary GPS for the players
    // around, !grid buy (twice, looking at the grid) pays the seller and transfers the grid. Sales live only until a restart.
    public class GridSaleCommands : PluginCommandModule
    {
        // the lifetime of a temporary GPS, hardcoded in the game, so the mark and the sale end together
        private const int SaleSeconds = 180;
        private const string Author = "Продажа гридов";

        private class Sale
        {
            public MyCubeGrid Grid;
            public long SellerId;
            public long Price;
            public DateTime Expires;
            public List<(long IdentityId, IMyGps Gps)> Marks = new List<(long, IMyGps)>();

            public override string ToString() => $"grid {Grid.EntityId} {Grid.DisplayName} of {SellerId} for {Price} SC";
        }

        // by the sold (largest) grid's EntityId
        private static readonly Dictionary<long, Sale> sales = new Dictionary<long, Sale>();
        // by the buyer's identity: the sale waiting for the confirming repeat
        private static readonly Confirmations<Sale> pendingBuys = new Confirmations<Sale>("grid buy", 30);

        // Why the seller can't sell (or no longer can) this grid, or null. Ownership is checked on the sold grid only,
        // subgrids go along with it.
        private static string CheckSellable(MyCubeGrid grid, List<MyCubeGrid> group, long sellerId)
        {
            if (Grids.IsAdminProtected(new[] { grid }))
                return "Грид под защитой администрации.";
            if (MySession.Static.Factions.GetStationByGridId(grid.EntityId) != null)
                return "Станции экономики продавать нельзя.";
            if (!Ownership.IsSoleOwner(grid, sellerId))
                return $"Продавец должен владеть большинством рабочих блоков грида «{grid.DisplayName}».";

            // offline players stay in cryo chambers, they would be sold along with the grid
            List<string> seated = Grids.SeatedPlayers(group);
            if (seated.Count > 0)
                return "В креслах или криокамерах есть игроки: " + string.Join(", ", seated) + ".";

            return null;
        }

        private static void Notify(long identityId, string text, Color color)
        {
            Players.SendChat(identityId, Author, text, color);
        }

        private static void EndSale(Sale sale)
        {
            foreach (var (identityId, gps) in sale.Marks)
                MyAPIGateway.Session.GPS.RemoveGps(identityId, gps);
            sales.Remove(sale.Grid.EntityId);
        }

        // Called from the plugin's Update: ends sales whose time ran out or whose grid is gone.
        public static void Update()
        {
            foreach (Sale sale in sales.Values.Where(s => s.Grid.MarkedForClose || DateTime.Now >= s.Expires).ToList())
            {
                EndSale(sale);
                RuSpaceToolsPlugin.Log.Info($"grid sale ended ({(sale.Grid.MarkedForClose ? "grid removed or changed" : "time is up")}): {sale}");
                Notify(sale.SellerId, sale.Grid.MarkedForClose
                    ? $"Грид «{sale.Grid.DisplayName}» удалён или изменён, продажа отменена."
                    : $"Время продажи грида «{sale.Grid.DisplayName}» истекло.", Color.Red);
            }
        }

        [Command("grid sell", "Выставить на продажу грид, на который вы смотрите: !grid sell <цена>")]
        [Permission(MyPromoteLevel.None)]
        public void Sell(string price)
        {
            if (!Enabled(Config.GridSale) || !HasCharacter())
                return;
            if (!long.TryParse(price, out long amount) || amount < 1)
            {
                Respond("Цена — целое число больше нуля, например: !grid sell 500000");
                return;
            }

            List<MyCubeGrid> group = Grids.LookAtMechanicalGroup(Context.Player.Character);
            if (group.Count == 0)
            {
                Respond("Грид не найден. Смотрите на грид, который хотите продать.");
                return;
            }
            MyCubeGrid grid = Grids.Largest(group);
            long sellerId = Context.Player.IdentityId;
            string refusal = CheckSellable(grid, group, sellerId);
            if (refusal != null)
            {
                Respond(refusal);
                return;
            }

            // selling again replaces the old sale; buyers waiting to confirm it have to look again
            if (sales.TryGetValue(grid.EntityId, out Sale old))
                EndSale(old);

            Sale sale = new Sale { Grid = grid, SellerId = sellerId, Price = amount, Expires = DateTime.Now.AddSeconds(SaleSeconds) };
            sales[grid.EntityId] = sale;

            // one fresh GPS per player: the server keeps the same instance for every recipient otherwise
            Vector3D position = grid.PositionComp.WorldAABB.Center;
            double radius = Config.GridSaleGpsRadius;
            string text = $"{Context.Player.DisplayName} продаёт грид «{grid.DisplayName}» за {amount:n0} SC. Смотрите на него и введите !grid buy.";
            foreach (MyPlayer player in MySession.Static.Players.GetOnlinePlayers())
            {
                if (player.Character == null || player.Character.IsDead
                    || Vector3D.Distance(player.Character.PositionComp.GetPosition(), position) > radius)
                    continue;

                IMyGps gps = MyAPIGateway.Session.GPS.Create($"Продаётся: {grid.DisplayName} — {amount:n0} SC",
                    "Смотрите на грид и введите !grid buy", position, true, true);
                MyAPIGateway.Session.GPS.AddGps(player.Identity.IdentityId, gps);
                sale.Marks.Add((player.Identity.IdentityId, gps));
                if (player.Identity.IdentityId != sellerId)
                    Notify(player.Identity.IdentityId, text, Color.Cyan);
            }

            Respond($"Грид «{grid.DisplayName}» выставлен на продажу за {amount:n0} SC на {SaleSeconds / 60} мин. " +
                $"Метку получили игроков: {sale.Marks.Count(m => m.IdentityId != sellerId)}. Снять с продажи: !grid cancel");
            RuSpaceToolsPlugin.Log.Info($"grid sell: {CallerForLog} put grid {grid.EntityId} {grid.DisplayName} up for {amount} SC");
        }

        [Command("grid cancel", "Снять с продажи свои гриды")]
        [Permission(MyPromoteLevel.None)]
        public void Cancel()
        {
            if (Context.Player == null)
            {
                Respond("Команду может использовать только игрок.");
                return;
            }

            List<Sale> mine = sales.Values.Where(s => s.SellerId == Context.Player.IdentityId).ToList();
            if (mine.Count == 0)
            {
                Respond("У вас нет гридов на продаже.");
                return;
            }
            foreach (Sale sale in mine)
            {
                EndSale(sale);
                RuSpaceToolsPlugin.Log.Info($"grid cancel: {CallerForLog} cancelled the sale of {sale}");
            }
            Respond("Снято с продажи: " + string.Join(", ", mine.Select(s => s.Grid.DisplayName)));
        }

        [Command("grid buy", "Купить грид, на который вы смотрите: первый ввод показывает цену, повтор в течение 30 секунд — покупка")]
        [Permission(MyPromoteLevel.None)]
        public void Buy()
        {
            if (!Enabled(Config.GridSale) || !HasCharacter())
                return;

            long buyerId = Context.Player.IdentityId;
            List<MyCubeGrid> group = Grids.LookAtMechanicalGroup(Context.Player.Character);
            Sale sale = group.Select(g => sales.TryGetValue(g.EntityId, out Sale s) ? s : null).FirstOrDefault(s => s != null);
            if (sale == null || DateTime.Now >= sale.Expires)
            {
                // the sale this buyer was confirming has been bought by someone else, cancelled or has ended
                if (pendingBuys.TryGet(buyerId, out Sale stale)
                    && (!sales.TryGetValue(stale.Grid.EntityId, out Sale current) || current != stale || DateTime.Now >= current.Expires))
                {
                    pendingBuys.Cancel(buyerId);
                    Respond("Грид уже продан или продажа закончилась.");
                    return;
                }
                Respond("Смотрите на грид, который продаётся.");
                return;
            }
            if (sale.SellerId == buyerId)
            {
                Respond("Это ваш грид. Снять с продажи: !grid cancel");
                return;
            }
            MyCubeGrid grid = sale.Grid;

            // first time (or another grid, or too late): show the deal and wait for the repeat
            if (!pendingBuys.Confirm(buyerId, sale))
            {
                string seller = MySession.Static.Players.TryGetIdentity(sale.SellerId)?.DisplayName ?? "?";
                Respond($"Грид «{grid.DisplayName}», продавец {seller}, цена {sale.Price:n0} SC.\n" +
                    $"Гридов в группе: {group.Count}, блоков: {group.Sum(g => g.BlocksCount)}, PCU: {group.Sum(g => g.BlocksPCU)}. " +
                    $"До конца продажи: {(int)(sale.Expires - DateTime.Now).TotalSeconds} с.\n" +
                    $"Чтобы купить, смотрите на этот грид и введите !grid buy ещё раз в течение {pendingBuys.Seconds} секунд.");
                return;
            }

            // the group as it is now: subgrids may have been added or removed since the sale started
            string refusal = CheckSellable(grid, group, sale.SellerId)
                ?? Ownership.CheckWorldLimits(group, buyerId, "покупка");
            if (refusal != null)
            {
                Respond(refusal);
                return;
            }
            long balance = Money.Balance(buyerId);
            if (balance < sale.Price)
            {
                Respond($"Недостаточно денег: нужно {sale.Price:n0} SC, у вас {balance:n0} SC.");
                return;
            }
            // without the seller's account the payment would only be taken from the buyer
            if (!Money.HasAccount(sale.SellerId))
            {
                Respond("У продавца нет банковского счёта, покупка невозможна.");
                return;
            }

            Money.Take(buyerId, sale.Price);
            Money.Give(sale.SellerId, sale.Price);
            foreach (MyCubeGrid g in group)
            {
                g.ChangeGridOwner(buyerId, MyOwnershipShareModeEnum.None);
                Ownership.TakeOver(g, buyerId);
            }
            // the game deletes the seller's respawn ships when they next respawn in a ship (CloseRespawnShip)
            MyIdentity sellerIdentity = MySession.Static.Players.TryGetIdentity(sale.SellerId);
            foreach (MyCubeGrid g in group)
            {
                if (sellerIdentity?.RespawnShips != null && sellerIdentity.RespawnShips.Remove(g.EntityId))
                    g.IsRespawnGrid = false;
            }
            EndSale(sale);

            string done = $"Сделка состоялась: грид «{grid.DisplayName}» продан игроку {Context.Player.DisplayName} за {sale.Price:n0} SC, права на грид переданы.";
            Notify(sale.SellerId, done, Color.Cyan);
            Respond(done);
            RuSpaceToolsPlugin.Log.Info($"grid buy: {CallerForLog} bought grid {grid.EntityId} {grid.DisplayName} " +
                $"from {sellerIdentity?.DisplayName} ({sale.SellerId}) for {sale.Price} SC");
        }
    }
}
