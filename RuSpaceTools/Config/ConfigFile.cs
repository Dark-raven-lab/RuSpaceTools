using System.Xml.Serialization;
using Torch;
using Torch.Views;

namespace RuSpaceTools
{
    public class ConfigFile : ViewModel
    {
        // Properties marked with [Display] show up in the Torch UI (see ConfigControl).
        // GroupName is "Tab/Box"; display order is Order, tabs and boxes come in the order of their first setting.

        private string econName = "Server";
        private bool ecoChatMessages = true;
        private bool economyChangesInLog = true;

        [Display(GroupName = "Экономика/Сообщения и лог", Order = 100, Name = "Имя отправителя",
            Description = "Имя, от которого плагин пишет в чат сообщения об изменении баланса.")]
        public string EconName { get => econName; set => SetValue(ref econName, value); }

        [Display(GroupName = "Экономика/Сообщения и лог", Order = 110, Name = "Сообщения о балансе в чат",
            Description = "Писать игроку в чат «Баланс пополнен/уменьшен на N SC» при каждом изменении его баланса: торговля, контракты, банкомат, команды админов, другие плагины и моды.")]
        public bool EcoChatMessages { get => ecoChatMessages; set => SetValue(ref ecoChatMessages, value); }

        [Display(GroupName = "Экономика/Сообщения и лог", Order = 120, Name = "Лог изменений баланса",
            Description = "Записывать каждое изменение баланса игроков и фракций в отдельный файл Econ-<день>-<месяц>-<год>.log, каждый день новый файл.\nДля перевода между игроком и фракцией через игровое меню в строке фракции указывается identity id игрока.\nПапка задаётся настройкой ниже.")]
        public bool EconomyChangesInLog { get => economyChangesInLog; set => SetValue(ref economyChangesInLog, value); }

        private string econLogFolder = "Logs";

        [Display(GroupName = "Экономика/Сообщения и лог", Order = 125, Name = "Папка лога баланса",
            Description = "Куда писать лог изменений баланса. Относительный путь считается от папки Torch, можно указать абсолютный (например D:\\Logs\\Econ).\nПустое или неверное значение — папка Logs. Изменение применяется сразу, папка создаётся автоматически.")]
        public string EconLogFolder { get => econLogFolder; set => SetValue(ref econLogFolder, value); }

        private bool stationZoneBlacklist = true;
        private string stationZoneBlacklistTags = "SPRT,SPID";

        [Display(GroupName = "Экономика/Зоны станций", Order = 130, Name = "Чёрный список фракций в зонах станций",
            Description = "При создании безопасной зоны торговой станции плагин вносит в её чёрный список фракции из списка ниже. Персонажей и корабли этих фракций зона выталкивает, их действия внутри зоны запрещены.\nФракцию самой станции в её зону не вносим, иначе зона выкинула бы экипаж станции.\nНовые зоны станций получают список сразу. У уже существующих зон станций список приводится к настройке один раз при загрузке мира: недостающие фракции добавляются, лишние удаляются (в том числе внесённые вручную через F10), режим фракций ставится «чёрный список». Пустой список тегов очищает списки фракций всех зон станций при следующей загрузке.\nЕсли выключено — плагин зоны не трогает вообще, ни при создании, ни при загрузке. Зоны игроков не затрагиваются никогда.")]
        public bool StationZoneBlacklist { get => stationZoneBlacklist; set => SetValue(ref stationZoneBlacklist, value); }

        [Display(GroupName = "Экономика/Зоны станций", Order = 135, Name = "Теги фракций",
            Description = "Теги фракций через запятую, регистр не важен. SPRT — пираты (в том числе спавны MES и RivalAI), SPID — пауки и волки.\nФракции, которой нет в мире, пропускаются с предупреждением в логе.\nИзменение списка применяется к новым зонам сразу, к существующим — при следующей загрузке мира.")]
        public string StationZoneBlacklistTags { get => stationZoneBlacklistTags; set => SetValue(ref stationZoneBlacklistTags, value); }

        private int stationNpcCount = 0;

        [Display(GroupName = "Экономика/Экипаж станций", Order = 140, Name = "NPC на торговой станции",
            Description = "Сколько NPC-персонажей (экипаж) игра держит на каждой торговой станции. 0 — станции без экипажа, -1 (или любое отрицательное) — как задано в игре (у станций игры по 4). Станциям, у которых в игре экипажа нет, плагин его не добавляет.\nЗаменяет мод «Keen NPC Stations - No Characters» (3800989207) — после установки плагина мод нужно убрать из мира.\nПри загрузке мира с 0 игра сама удаляет экипаж, оставшийся с прошлой сессии.\nВо время работы сервера: увеличение (например с 0 до 3) за несколько секунд заселяет все станции, у которых экипажа ещё нет; уменьшение действует на станции, которые появятся после него, а у остальных — после рестарта.")]
        public int StationNpcCount { get => stationNpcCount; set => SetValue(ref stationNpcCount, value); }

        private bool stationDiscovery = true;
        private double stationDiscoveryRadius = 5000;
        private bool stationDiscoveryChat = true;
        private bool stationDiscoveryPirates = true;
        private bool stationBeaconType = true;

        [Display(GroupName = "Экономика/Обнаружение станций", Order = 150, Name = "Метка при обнаружении станции",
            Description = "Когда игрок подлетает к торговой станции ближе радиуса ниже, плагин проверяет его GPS-метки. Если на координатах станции (с точностью до метра) у игрока нет ни одной метки — создаёт метку «[Тип][ТЕГ] Имя станции» с цветом по типу фракции, как !eco gps.\nЛюбая метка на этих координатах (своя, из датапада, контракта, рынка) считается меткой станции: плагин её не трогает, название и цвет игрок может менять.\nПроверка один раз при входе в радиус: удалённая игроком метка вернётся при следующем подлёте (после отлёта дальше радиуса + 500 м).\nИгроки без персонажа (мёртвые, на экране возрождения) не проверяются.")]
        public bool StationDiscovery { get => stationDiscovery; set => SetValue(ref stationDiscovery, value); }

        [Display(GroupName = "Экономика/Обнаружение станций", Order = 152, Name = "Радиус обнаружения, м",
            Description = "На каком расстоянии от станции игрок её обнаруживает. Выходом из радиуса считается удаление дальше радиуса + 500 м.")]
        public double StationDiscoveryRadius { get => stationDiscoveryRadius; set => SetValue(ref stationDiscoveryRadius, value); }

        [Display(GroupName = "Экономика/Обнаружение станций", Order = 154, Name = "Сообщение в чат",
            Description = "Писать игроку в чат об обнаруженной станции, когда плагин создаёт новую метку. Отправитель — «Имя отправителя» из раздела «Сообщения и лог».")]
        public bool StationDiscoveryChat { get => stationDiscoveryChat; set => SetValue(ref stationDiscoveryChat, value); }

        [Display(GroupName = "Экономика/Обнаружение станций", Order = 156, Name = "Метки пиратских станций",
            Description = "Создавать метки и для станций фракций с типом Pirate.")]
        public bool StationDiscoveryPirates { get => stationDiscoveryPirates; set => SetValue(ref stationDiscoveryPirates, value); }

        [Display(GroupName = "Экономика/Обнаружение станций", Order = 158, Name = "Тип станции на маяке и антенне",
            Description = "Маяки и антенны торговой станции показывают на HUD текст «[Тип] Имя станции» (поле «Текст на HUD» блока; имя блока не меняется), маяки — и в списке целей прыжкового двигателя. Тег фракции HUD добавляет сам.\nГрид станции пересоздаётся каждый раз, когда игрок прилетает в её район, подпись ставится при каждом появлении грида.\nПри выключении подпись убирается с маяков и антенн, которые подписал плагин.")]
        public bool StationBeaconType { get => stationBeaconType; set => SetValue(ref stationBeaconType, value); }

        private bool claim = false;
        private int claimPercent = 70;
        private bool claimOnlyForLeaders = true;
        private bool claimOnlyFactionGrids = false;
        private bool claimFactionGridsOnlyLeaders = false;

        [Display(GroupName = "Гриды/Захват гридов (!claim)", Order = 300, Name = "Команда !claim",
            Description = "Разрешить игрокам становиться автором грида, на который они смотрят с расстояния до 50 м, если достаточная доля его блоков принадлежит им или расшарена на их фракцию (или на всех).\nГрид проверяется вместе с сабгридами на роторах, поршнях и шарнирах: доля считается по всем их блокам сразу. Если хоть один грид группы защищён админом или является станцией экономики, команда ничего не меняет.\nПереходит только «Построено кем» вместе с PCU, как при ванильном «Заявить права» для NPC-гридов; владельцы блоков не меняются, чужие блоки игрок взламывает сам. Если игроку не хватит PCU или лимита блоков, команда не выполняется. У NPC-гридов снимаются таймеры удаления игры: таймер присвоения NPC-грида, исчезновение глобальной и случайной встречи и грузового корабля.\nКоманда: !claim. Игрок без фракции тоже может ей пользоваться.")]
        public bool Claim { get => claim; set => SetValue(ref claim, value); }

        [Display(GroupName = "Гриды/Захват гридов (!claim)", Order = 310, Name = "Нужная доля блоков, %",
            Description = "Сколько процентов блоков с владельцем должно принадлежать игроку или быть расшарено на его фракцию, чтобы !claim сработал.\nБлоки без владельца (броня) не учитываются.")]
        public int ClaimPercent { get => claimPercent; set => SetValue(ref claimPercent, value); }

        [Display(GroupName = "Гриды/Захват гридов (!claim)", Order = 320, Name = "Только для лидеров",
            Description = "Из членов фракций командой !claim могут пользоваться только основатель и лидеры. На игроков без фракции не влияет.")]
        public bool ClaimOnlyForLeaders { get => claimOnlyForLeaders; set => SetValue(ref claimOnlyForLeaders, value); }

        [Display(GroupName = "Гриды/Захват гридов (!claim)", Order = 330, Name = "Только гриды своей фракции",
            Description = "!claim отказывает, если на гриде есть хотя бы один блок другого игрока не из фракции (нейтрала, друга или врага).\nВ этом режиме нефункциональные блоки тоже засчитываются; без него они не учитываются.")]
        public bool ClaimOnlyFactionGrids { get => claimOnlyFactionGrids; set => SetValue(ref claimOnlyFactionGrids, value); }

        [Display(GroupName = "Гриды/Захват гридов (!claim)", Order = 340, Name = "Фракционные блоки только лидерам",
            Description = "Забирать гриды, где есть блоки, расшаренные на фракцию, могут только основатель и лидеры фракции.\nИмеет смысл, когда «Только для лидеров» выключено.")]
        public bool ClaimFactionGridsOnlyLeaders { get => claimFactionGridsOnlyLeaders; set => SetValue(ref claimFactionGridsOnlyLeaders, value); }

        private bool playerMakeShip = false;
        private bool convertInGravity = false;

        [Display(GroupName = "Гриды/Корабль и станция", Order = 350, Name = "Команда !convert",
            Description = "Разрешить игрокам превращать грид, на который они смотрят, из станции в корабль и обратно: !convert меняет тип на противоположный, !convert ship — в корабль, !convert station — в станцию.\nКонвертируется только этот грид, без подгридов и пристыкованных гридов. Доступны свои гриды, гриды своей фракции и ничейные гриды. Малые гриды и гриды под защитой администрации (сняты флаги Editable или Destructible) не конвертируются.\nВ станцию — только на скорости до 10 м/с; в корабль игра не даст, если грид касается планеты или астероида.")]
        public bool PlayerMakeShip { get => playerMakeShip; set => SetValue(ref playerMakeShip, value); }

        [Display(GroupName = "Гриды/Корабль и станция", Order = 360, Name = "!convert в гравитации",
            Description = "Разрешить !convert, когда игрок находится в естественной гравитации планеты. Если выключено, команда работает только в космосе.")]
        [XmlElement("convertInGravity")] // the element name of the saved configs
        public bool ConvertInGravity { get => convertInGravity; set => SetValue(ref convertInGravity, value); }

        private bool fixRespawn = true;
        private int respawnCooldownInSeconds = 20 * 60;

        [Display(GroupName = "Гриды/Респаун-корабли (!fixrespawn)", Order = 365, Name = "Команда !fixrespawn",
            Description = "Разрешить игрокам командой !fixrespawn превращать свой респаун-корабль, на который они смотрят (или в кокпите которого сидят), в обычный грид, чтобы игра не удалила его при следующем возрождении в респаун-корабле.\nРаботает только для собственных респаун-кораблей игрока. После этого грид теряет защиту респаун-корабля от молний.")]
        public bool FixRespawn { get => fixRespawn; set => SetValue(ref fixRespawn, value); }

        [Display(GroupName = "Гриды/Респаун-корабли (!fixrespawn)", Order = 368, Name = "Кулдаун !fixrespawn, сек",
            Description = "Сколько секунд игрок ждёт после успешного !fixrespawn до следующего использования.")]
        public int RespawnCooldownInSeconds { get => respawnCooldownInSeconds; set => SetValue(ref respawnCooldownInSeconds, value); }

        private bool gridSale = false;
        private int gridSaleGpsRadius = 1000;

        [Display(GroupName = "Гриды/Продажа гридов (!grid)", Order = 370, Name = "Продажа гридов",
            Description = "Разрешить игрокам продавать гриды друг другу.\n!grid sell <цена> — выставить грид, на который смотрите: продаётся самый большой грид механической группы вместе с подгридами (роторы, поршни, шарниры, колёса). Продавец должен владеть большинством рабочих блоков этого грида; в креслах и криокамерах не должно быть игроков.\nИгроки рядом получают временную GPS-метку и сообщение в чат. Продажа длится 3 минуты (столько живёт временная метка игры), потом снимается; продавцу приходит уведомление. Удаление грида тоже снимает продажу.\n!grid buy — покупатель смотрит на грид: первый ввод показывает цену, повтор в течение 30 секунд — покупка. Деньги переходят продавцу (он может быть не в игре), грид со всеми блоками и «Построено кем» (с PCU) — покупателю, только ему, без доступа фракции; если не хватит PCU или лимита блоков, покупка не выполняется.\n!grid cancel — снять свои гриды с продажи. После рестарта продажи забываются.")]
        public bool GridSale { get => gridSale; set => SetValue(ref gridSale, value); }

        [Display(GroupName = "Гриды/Продажа гридов (!grid)", Order = 375, Name = "Радиус метки, м",
            Description = "Игроки в этом радиусе от грида в момент выставления получают GPS-метку продажи и сообщение в чат. Тем, кто подлетит позже, метка не рассылается.")]
        public int GridSaleGpsRadius { get => gridSaleGpsRadius; set => SetValue(ref gridSaleGpsRadius, value); }

        private bool gridFlip = false;
        private int gridFlipCooldownSeconds = 60;

        [Display(GroupName = "Гриды/Переворот гридов (!grid flip)", Order = 380, Name = "Команда !grid flip",
            Description = "Разрешить переворачивать грид, на который смотрит игрок, например опрокинутый ровер: грид вместе с подгридами (колёса, роторы, поршни) удаляется и появляется заново над тем же местом, кокпит выровнен по гравитации и смотрит в прежнем направлении по горизонтали; дальше грид падает и встаёт на колёса.\nВысота подбирается так, чтобы грид не попал в воксели и другие гриды, на склонах и неровной поверхности тоже; если свободного места выше нет — отказ.\nТолько динамические гриды (малые и большие) с кокпитом, только в гравитации планеты. Игрок должен владеть большинством рабочих блоков грида, админ — любым. В креслах и криокамерах не должно быть игроков, грид не должен быть пристыкован коннектором. Шасси при этом отстыковываются.\nПервый ввод показывает, на сколько метров поднимется грид; переворот выполняется повторным вводом в течение 10 секунд, глядя на тот же грид.\nГрид получает новые EntityId: метки GPS, привязанные к гриду, перестают работать; статус респаун-корабля сохраняется.")]
        public bool GridFlip { get => gridFlip; set => SetValue(ref gridFlip, value); }

        [Display(GroupName = "Гриды/Переворот гридов (!grid flip)", Order = 385, Name = "Кулдаун, сек",
            Description = "Сколько секунд игрок ждёт после успешного !grid flip до следующего использования. На админов не действует.")]
        public int GridFlipCooldownSeconds { get => gridFlipCooldownSeconds; set => SetValue(ref gridFlipCooldownSeconds, value); }

        // the XML tag stays GridFlipCost so the server keeps its value; it is the base price now
        private long gridFlipCost = 10000;
        private long gridFlipCostPerTon = 1000;
        private long gridFlipCostMax = 0;

        [Display(GroupName = "Гриды/Переворот гридов (!grid flip)", Order = 390, Name = "Базовая стоимость, SC",
            Description = "Стоимость переворота = базовая стоимость + цена за тонну × полная масса грида с подгридами и грузом (как на HUD), не больше максимальной.\nПервый ввод показывает массу и стоимость и проверяет баланс, повторный проверяет баланс ещё раз и списывает.\nАдмины переворачивают бесплатно. Все три поля 0 — бесплатно для всех.")]
        public long GridFlipCost { get => gridFlipCost; set => SetValue(ref gridFlipCost, value); }

        [Display(GroupName = "Гриды/Переворот гридов (!grid flip)", Order = 391, Name = "Цена за тонну, SC",
            Description = "Сколько кредитов добавляется за каждую тонну полной массы, пропорционально: 12,4 т × 1000 = 12 400 SC.")]
        public long GridFlipCostPerTon { get => gridFlipCostPerTon; set => SetValue(ref gridFlipCostPerTon, value); }

        [Display(GroupName = "Гриды/Переворот гридов (!grid flip)", Order = 392, Name = "Максимальная стоимость, SC",
            Description = "Верхний предел стоимости переворота. 0 — без ограничения.")]
        public long GridFlipCostMax { get => gridFlipCostMax; set => SetValue(ref gridFlipCostMax, value); }

        private bool cleanVoxels = false;
        private int cleanVoxelsCooldownSeconds = 300;
        private long cleanVoxelsBaseCost = 10000;
        private long cleanVoxelsCostPerM3 = 100;
        private long cleanVoxelsMaxM3 = 5000;

        [Display(GroupName = "Гриды/Удаление грунта (!grid cleanvoxels)", Order = 392, Name = "Команда !grid cleanvoxels",
            Description = "Разрешить игрокам удалять грунт (воксели планет и астероидов) внутри блоков своей или ничейной статичной структуры, на которую они смотрят с расстояния до 100 м, например вросшей в склон базы.\nОбрабатываются только статичные структуры, где игрок владеет большинством рабочих блоков, и ничейные (без рабочих блоков с владельцем). Динамические гриды (корабли, подгриды на роторах, поршнях и шарнирах) и гриды других игроков той же группы не затрагиваются. Админ может чистить любые статичные структуры.\nУдаляется грунт в клетках блоков. Снаружи у граней блоков грунт тоже может частично просесть: так игра сглаживает край любого выреза. Руда не выдаётся.\nГриды под защитой администрации не обрабатываются. Отказ, если в мире выключено разрушение вокселей, если рядом работает защита вокселей SentisOptimisations (300 м) или грид в безопасной зоне, где запрещено бурение.\nПервый ввод показывает объём грунта и стоимость; удаление выполняется повторным вводом в течение 10 секунд, глядя на тот же грид.\nБольшой грид чистится частями, начиная с ближайшей к игроку: см. «Максимум за раз».")]
        public bool CleanVoxels { get => cleanVoxels; set => SetValue(ref cleanVoxels, value); }

        [Display(GroupName = "Гриды/Удаление грунта (!grid cleanvoxels)", Order = 394, Name = "Кулдаун, сек",
            Description = "Сколько секунд игрок ждёт после успешного !grid cleanvoxels до следующего использования. На админов не действует.")]
        public int CleanVoxelsCooldownSeconds { get => cleanVoxelsCooldownSeconds; set => SetValue(ref cleanVoxelsCooldownSeconds, value); }

        [Display(GroupName = "Гриды/Удаление грунта (!grid cleanvoxels)", Order = 396, Name = "Базовая стоимость, SC",
            Description = "Сколько кредитов списывается за каждое удаление, к этому прибавляется стоимость за объём. Админы удаляют бесплатно.")]
        public long CleanVoxelsBaseCost { get => cleanVoxelsBaseCost; set => SetValue(ref cleanVoxelsBaseCost, value); }

        [Display(GroupName = "Гриды/Удаление грунта (!grid cleanvoxels)", Order = 397, Name = "Стоимость за м³, SC",
            Description = "Сколько кредитов стоит каждый кубометр удаляемого грунта (объём округляется вверх). Считается только настоящий грунт, пустота внутри блоков бесплатна.")]
        public long CleanVoxelsCostPerM3 { get => cleanVoxelsCostPerM3; set => SetValue(ref cleanVoxelsCostPerM3, value); }

        [Display(GroupName = "Гриды/Удаление грунта (!grid cleanvoxels)", Order = 398, Name = "Максимум за раз, м³",
            Description = "Сколько грунта удаляет одна команда. Если внутри блоков грунта больше, удаляется ближайшая к игроку часть, остальное — следующими командами (каждая со своей оплатой и кулдауном).\nЧем меньше значение, тем мельче части, на которые режется грид. На админов не действует. 0 — без ограничения: весь грунт удаляется одной командой.")]
        public long CleanVoxelsMaxM3 { get => cleanVoxelsMaxM3; set => SetValue(ref cleanVoxelsMaxM3, value); }

        private bool gridLift = false;

        [Display(GroupName = "Гриды/Подъём из планеты (!grid lift)", Order = 399, Name = "Команда !grid lift",
            Description = "Разрешить поднимать на поверхность грид, провалившийся под планету.\nГрид считается провалившимся, если центр самого большого грида его группы ниже самой низкой точки рельефа планеты (минимального радиуса), вся группа динамическая (ни одной статичной структуры, в том числе пристыкованной) и грид падает быстрее 10 м/с.\nГруппа переносится целиком (колёса, роторы, поршни, гриды на шасси и коннекторах) строго вверх, на поверхность над гридом, в той же ориентации; каждая часть корпуса — в 1 м над грунтом под ней (грунт ищется под ячейками около 2×2 м), выше, если место занято другими гридами (до 300 м). Скорость сбрасывается в 0. Игроки в креслах и стоящие внутри грида переносятся вместе с ним. Шасси, примагниченные к грунту или статичной структуре, отпускаются; если не отпускаются — отказ.\nИгрок: сесть в кокпит грида и ввести !grid lift; первый ввод предупреждает, повторный в течение 30 секунд — подъём (скорость проверяется только при первом вводе). Владелец грида не важен: поднять можно и чужой грид, в кокпите которого сидит игрок.\nАдмин: !grid lift list — список провалившихся гридов по номерам, !grid lift <номер> — поднять грид из списка сразу, без подтверждения. Бесплатно, без кулдауна.")]
        public bool GridLift { get => gridLift; set => SetValue(ref gridLift, value); }

        private bool disableChatEveryoneBlock = false;
        private bool sendFactionBroadcastsToFactionChat = false;

        [Display(GroupName = "Чат и игроки/Блок Chat Broadcast", Order = 500, Name = "Запретить режим «Все»",
            Description = "Блок трансляции чата в режиме «Все» (Everyone) перестаёт доставлять сообщения кому-либо.")]
        public bool DisableChatEveryoneBlock { get => disableChatEveryoneBlock; set => SetValue(ref disableChatEveryoneBlock, value); }

        [Display(GroupName = "Чат и игроки/Блок Chat Broadcast", Order = 510, Name = "Режим «Фракция» в чат фракции",
            Description = "Сообщения блока в режиме «Фракция» уходят в обычный фракционный чат владельца блока, а не через антенны.\nЕсли владелец блока не во фракции, сообщение не отправляется.")]
        public bool SendFactionBroadcastsToFactionChat { get => sendFactionBroadcastsToFactionChat; set => SetValue(ref sendFactionBroadcastsToFactionChat, value); }

        private bool planetGpsOnJoin = false;

        [Display(GroupName = "Чат и игроки/Метки планет", Order = 520, Name = "Метки планет при входе игрока",
            Description = "Когда персонаж игрока появляется в мире после входа на сервер, он получает GPS-метки центров всех планет, как от !planet gps: недостающие добавляются, изменившиеся обновляются, метки исчезнувших планет удаляются.\nВыдаётся при каждом входе, поэтому удалённые игроком метки вернутся. Метки скрыты на HUD, сообщение в чат не отправляется. Если персонаж не появился за 10 минут, метки не выдаются до следующего входа.")]
        public bool PlanetGpsOnJoin { get => planetGpsOnJoin; set => SetValue(ref planetGpsOnJoin, value); }

        // HackNoise: temporary GPS markers near captured grids, see HackNoise.cs.
        private bool hackBroadcastToPlayers = false;
        private double hackBroadcastRadius = 25000;
        private double hackBroadcastEscalation = 2;
        private double hackBroadcastRadiusMax = 200000;

        [Display(GroupName = "Захваты/Рассылка GPS-метки", Order = 600, Name = "Рассылка GPS-метки игрокам",
            Description = "Когда грид захватывают (см. «Что считается захватом»), игроки в радиусе рассылки получают временную GPS-метку «Обнаружена активность» в случайной точке рядом с гридом. Метка живёт 3 минуты (столько живёт временная метка игры).\nЕсли выключено, метки получают только администраторы в игре, на любом расстоянии, с подробностями захвата в описании метки — для проверки перед включением. Уведомление владельцу от этой настройки не зависит.")]
        public bool HackBroadcastToPlayers { get => hackBroadcastToPlayers; set => SetValue(ref hackBroadcastToPlayers, value); }

        [Display(GroupName = "Захваты/Рассылка GPS-метки", Order = 610, Name = "Дальность рассылки, м",
            Description = "Метку получают игроки, чей живой персонаж (или кокпит, в котором он сидит) ближе этого расстояния к захваченному гриду. Игроки на экране возрождения метку не получают.")]
        public double HackBroadcastRadius { get => hackBroadcastRadius; set => SetValue(ref hackBroadcastRadius, value); }

        [Display(GroupName = "Захваты/Рассылка GPS-метки", Order = 620, Name = "Множитель рассылки",
            Description = "Если ближе дальности рассылки к новому захвату ещё жива метка прошлого захвата (метка живёт 3 минуты), дальность рассылки новой метки = самая большая дальность таких меток × множитель, но не больше максимальной дальности. Частые захваты в одном районе слышны всё дальше. Разброс GPS-метки увеличивается во столько же раз, что и дальность.\n1 — выключено.")]
        public double HackBroadcastEscalation { get => hackBroadcastEscalation; set => SetValue(ref hackBroadcastEscalation, value); }

        [Display(GroupName = "Захваты/Рассылка GPS-метки", Order = 630, Name = "Максимальная дальность рассылки, м",
            Description = "Предел, до которого множитель увеличивает дальность рассылки. Если он меньше обычной дальности, действует обычная.")]
        public double HackBroadcastRadiusMax { get => hackBroadcastRadiusMax; set => SetValue(ref hackBroadcastRadiusMax, value); }

        private bool hackTriggerNpcToPlayer = true;
        private bool hackTriggerNpcToNobody = false;
        private bool hackTriggerPlayerToPlayer = true;
        private bool hackIgnoreSameFaction = true;
        private int hackMinGridBlocks = 100;
        private double hackRevealChance = 100;

        [Display(GroupName = "Захваты/Что считается захватом", Order = 650, Name = "NPC → игрок",
            Description = "Большинство рабочих блоков грида NPC перешло к игроку (взлом, приварка своих блоков).")]
        public bool HackTriggerNpcToPlayer { get => hackTriggerNpcToPlayer; set => SetValue(ref hackTriggerNpcToPlayer, value); }

        [Display(GroupName = "Захваты/Что считается захватом", Order = 655, Name = "NPC → никто",
            Description = "У NPC на гриде не осталось ни одного блока, потому что их срезали гриндером (срезанный блок теряет владельца).\nСбитый оружием NPC-грид сюда не попадает: оружие владельца не меняет. Не считается и удаление NPC-блоков скриптами (RivalAI у NPC-SY), оружием или админом.")]
        public bool HackTriggerNpcToNobody { get => hackTriggerNpcToNobody; set => SetValue(ref hackTriggerNpcToNobody, value); }

        [Display(GroupName = "Захваты/Что считается захватом", Order = 660, Name = "Игрок → игрок",
            Description = "Один из прежних владельцев-игроков выпал из владельцев грида, а владеет им теперь другой игрок.\n«Игрок → никто» не считается никогда: это не отличить от разборки своего грида.")]
        public bool HackTriggerPlayerToPlayer { get => hackTriggerPlayerToPlayer; set => SetValue(ref hackTriggerPlayerToPlayer, value); }

        [Display(GroupName = "Захваты/Что считается захватом", Order = 665, Name = "Не считать внутри фракции",
            Description = "Переход грида «игрок → игрок» между членами одной фракции захватом не считается.")]
        public bool HackIgnoreSameFaction { get => hackIgnoreSameFaction; set => SetValue(ref hackIgnoreSameFaction, value); }

        [Display(GroupName = "Захваты/Что считается захватом", Order = 670, Name = "Минимум блоков в гриде",
            Description = "Захваты гридов, где блоков меньше, не дают ни метки, ни уведомления владельцу. Считаются все блоки, включая броню.")]
        public int HackMinGridBlocks { get => hackMinGridBlocks; set => SetValue(ref hackMinGridBlocks, value); }

        [Display(GroupName = "Захваты/Что считается захватом", Order = 675, Name = "Шанс GPS-метки, %",
            Description = "С какой вероятностью захват даёт метку (0–100). На уведомление владельцу и !hacknoise test не влияет.")]
        public double HackRevealChance { get => hackRevealChance; set => SetValue(ref hackRevealChance, value); }

        private string hackMarkerName = "Обнаружена активность";
        private string hackMarkerDescription = "Обнаружен захват чужого грида. Вероятно пираты. Соблюдайте осторожность.";
        private string hackMarkerColor = "255,140,0";
        private double hackMarkerRadius = 1000;
        private double hackPlanetAltitude = 500;

        [Display(GroupName = "Захваты/GPS-метка", Order = 680, Name = "Название GPS-метки",
            Description = "К названию само добавляется время сервера, например «Обнаружена активность 14:05».")]
        public string HackMarkerName { get => hackMarkerName; set => SetValue(ref hackMarkerName, value); }

        [Display(GroupName = "Захваты/GPS-метка", Order = 685, Name = "Описание GPS-метки",
            Description = "Текст в описании GPS-метки, можно оставить пустым.")]
        public string HackMarkerDescription { get => hackMarkerDescription; set => SetValue(ref hackMarkerDescription, value); }

        [Display(GroupName = "Захваты/GPS-метка", Order = 690, Name = "Цвет GPS-метки",
            Description = "Три числа 0–255 через запятую: R,G,B. Неверное значение — оранжевый 255,140,0.")]
        public string HackMarkerColor { get => hackMarkerColor; set => SetValue(ref hackMarkerColor, value); }

        [Display(GroupName = "Захваты/GPS-метка", Order = 695, Name = "Разброс GPS-метки, м",
            Description = "Метка ставится в случайной точке не дальше этого расстояния от грида. Когда множитель рассылки увеличивает дальность, разброс растёт во столько же раз.\nНа планете, если грид ниже этой высоты, точка выбирается по кругу вдоль поверхности и поднимается на «Высоту над планетой»; выше — как в космосе, в шаре вокруг грида.")]
        public double HackMarkerRadius { get => hackMarkerRadius; set => SetValue(ref hackMarkerRadius, value); }

        [Display(GroupName = "Захваты/GPS-метка", Order = 700, Name = "Высота над планетой, м",
            Description = "На какой высоте над поверхностью ставится метка на планете.")]
        public double HackPlanetAltitude { get => hackPlanetAltitude; set => SetValue(ref hackPlanetAltitude, value); }

        private bool hackOwnerAlertEnabled = true;
        private double hackOwnerNearbyDistance = 1000;
        private string hackOwnerMarkerName = "! {0} — потеря контроля";
        private string hackOwnerMarkerDescription = "Вы потеряли контроль над гридом {0}: его захватили или он перестал работать.";
        private string hackOwnerChatText = "Ваша сетка захвачена! {0}. Проверьте GPS";

        [Display(GroupName = "Захваты/Уведомление владельцу", Order = 710, Name = "Уведомлять владельца",
            Description = "Игрок, который перестал владеть гридом (большинством его рабочих блоков), и при этом грид не перешёл к его фракции, получает постоянную красную GPS-метку на гриде (даже если он не в игре) и сообщение в чат, если в игре.\nСрабатывает и когда грид просто перестал работать (например, сбит оружием).")]
        public bool HackOwnerAlertEnabled { get => hackOwnerAlertEnabled; set => SetValue(ref hackOwnerAlertEnabled, value); }

        [Display(GroupName = "Захваты/Уведомление владельцу", Order = 715, Name = "Владелец рядом, м",
            Description = "Владелец, чей персонаж ближе этого расстояния к гриду, не уведомляется: он и так видит, что происходит, или разбирает грид сам.")]
        public double HackOwnerNearbyDistance { get => hackOwnerNearbyDistance; set => SetValue(ref hackOwnerNearbyDistance, value); }

        [Display(GroupName = "Захваты/Уведомление владельцу", Order = 720, Name = "Название GPS-метки владельцу",
            Description = "{0} — имя грида. При ошибке в фигурных скобках используется текст по умолчанию.")]
        public string HackOwnerMarkerName { get => hackOwnerMarkerName; set => SetValue(ref hackOwnerMarkerName, value); }

        [Display(GroupName = "Захваты/Уведомление владельцу", Order = 722, Name = "Описание GPS-метки владельцу",
            Description = "{0} — имя грида, можно оставить пустым. Ниже текста само добавляется время сервера. При ошибке в фигурных скобках текст выводится как есть.")]
        public string HackOwnerMarkerDescription { get => hackOwnerMarkerDescription; set => SetValue(ref hackOwnerMarkerDescription, value); }

        [Display(GroupName = "Захваты/Уведомление владельцу", Order = 725, Name = "Сообщение владельцу в чат",
            Description = "{0} — имя грида. При ошибке в фигурных скобках используется текст по умолчанию.")]
        public string HackOwnerChatText { get => hackOwnerChatText; set => SetValue(ref hackOwnerChatText, value); }

    }
}
