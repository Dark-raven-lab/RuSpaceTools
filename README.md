# RuSpaceTools

Плагин [Torch](https://torchapi.com/) для выделенного сервера Space Engineers 1 — сервера «[RU] Space - Scrapyard».
Тексты для игроков и админов — на русском.

- GUID плагина: `064541d2-6474-4b14-9f20-70ec452c7c4e`. Он прописан в списке плагинов `Torch.cfg` серверов, менять его
  нельзя: Torch перестанет считать плагин тем же.
- Версия — в [manifest.xml](manifest.xml), повышается при каждой сборке.
- Конфиг: `Instance\RuSpaceTools.xml`. Редактируется во вкладке плагина в Torch и сохраняется автоматически через
  секунду после изменения. Новые настройки дописываются в файл при запуске со значениями по умолчанию.
- Почти все функции по умолчанию выключены и включаются в настройках.

## Команды игроков

| Команда | Что делает |
|---|---|
| `!claim` | Стать автором (забрать PCU) механической группы гридов, на которую игрок смотрит с расстояния до 50 м, если нужная доля блоков уже его или расшарена на его фракцию. Владельцы блоков не меняются. |
| `!convert [ship\|station]` | Превратить грид, на который игрок смотрит, из статичной структуры в динамическую и обратно. |
| `!fixrespawn` | Сделать свой респаун-корабль обычным гридом, чтобы игра не удалила его при новом возрождении. |
| `!grid sell <цена>` / `!grid buy` / `!grid cancel` | Продажа гридов между игроками. Покупка — повтором в течение 30 секунд. |
| `!grid flip` | Перевернуть свой опрокинутый грид кокпитом вверх. Повтор в течение 10 секунд — подтверждение. Платно, с кулдауном. |
| `!grid cleanvoxels` | Удалить грунт внутри блоков своей или ничейной статичной структуры. Платно (база + за м³), порциями, с кулдауном. |
| `!grid lift` | Поднять на поверхность грид, провалившийся под планету. Игрок сидит в его кокпите, повтор в течение 30 секунд — подтверждение. |

## Команды админов

| Команда | Что делает |
|---|---|
| `!grid lift list` / `!grid lift <N>` | Список провалившихся гридов и подъём грида из списка по номеру, без подтверждения. |
| `!eco help` | Список команд экономики (собирается из описаний команд). |
| `!eco balance player <имя\|SteamID>` / `!eco balance faction <тег>` | Баланс игрока или фракции. Имя и тег — без учёта регистра. |
| `!eco factions` / `!eco types` / `!eco stations <тег>` / `!eco prefabs [тип]` | NPC-фракции экономики, их типы, станции и префабы станций. |
| `!eco station place <тег> [префаб]` | Поставить станцию NPC-фракции в 500 м по взгляду. |
| `!eco station info` / `remove` / `respawn` / `clear` | Информация о ближайшей станции, удаление, пересоздание из префаба, массовое удаление. |
| `!eco refresh` | Заменить товары всех станций и сбросить таймер экономики. |
| `!eco gps [игрок\|all] [радиус]` | GPS-метки станций экономики. |
| `!planet gps [игрок\|all]` | GPS-метки центров планет с их параметрами. |
| `!zone list` / `info [N]` / `create <R>` / `remove [N]` | Безопасные зоны мира: список, подробности, создание сферы, удаление. |
| `!hacknoise test [радиус]` / `!hacknoise status` | Проверка и состояние меток захвата. |

Полный список с описаниями — во вкладке «Команды» настроек плагина в Torch. Он строится из атрибутов `[Command]` и
`[Permission]` и поэтому всегда совпадает с кодом.

## Фоновые функции

- **Метки захвата (HackNoise).** Когда грид захватывают (NPC → игрок, NPC → никто, игрок → игрок), игроки поблизости
  получают временную GPS-метку «Обнаружена активность» рядом с гридом. Прежний владелец получает постоянную метку и
  сообщение. Перенесено из мода HackNoise.
- **Метки планет при входе.** Игрок при входе получает GPS-метки центров планет, как от `!planet gps`.
- **Лог экономики.** Каждое изменение баланса игроков и фракций пишется в `Econ-<дата>.log`. Можно включить сообщение
  игроку в чат.
- **Чёрный список в зонах станций.** В безопасные зоны торговых станций вносятся фракции из настроек (например пираты
  и пауки).
- **Экипаж станций.** Число NPC-персонажей на торговых станциях (заменяет мод «Keen NPC Stations - No Characters»).
- **Обнаружение станций.** Игрок, подлетевший к торговой станции ближе радиуса (по умолчанию 5 км), получает её
  GPS-метку «[Тип][ТЕГ] Имя», как от `!eco gps`, если у него нет никакой метки на координатах станции. Существующие
  метки не трогаются. Удалённая метка вернётся при следующем подлёте.
- **Тип станции на маяке и антенне.** Маяки и антенны торговых станций показывают на HUD «[Тип] Имя» (тег фракции HUD добавляет сам).
- **Блок Chat Broadcast.** Можно запретить режим «Все» и отправлять режим «Фракция» в обычный чат фракции.

## Файлы

### Корень репозитория

| Файл | Назначение |
|---|---|
| [manifest.xml](manifest.xml) | Манифест плагина для Torch: имя, GUID, версия. Кладётся в zip вместе с DLL. |
| [RuSpaceTools.sln](RuSpaceTools.sln) | Решение Visual Studio. |
| `Build/RuSpaceTools.zip` | Собранный плагин (в git не хранится). |

### Плагин и настройки

| Файл | Назначение |
|---|---|
| [RuSpaceToolsPlugin.cs](RuSpaceTools/RuSpaceToolsPlugin.cs) | Точка входа: загрузка и автосохранение конфига, `Update` каждый тик, запуск и остановка модулей по состоянию сессии. |
| [Config/ConfigFile.cs](RuSpaceTools/Config/ConfigFile.cs) | Все настройки. `[Display]` задаёт вкладку/группу (`GroupName = "Вкладка/Группа"`), порядок, название и подсказку. Имена свойств — это имена элементов в `RuSpaceTools.xml`, их нельзя менять без `[XmlElement]` со старым именем. |
| [Config/ConfigControl.cs](RuSpaceTools/Config/ConfigControl.cs) | Вкладка настроек в Torch, построенная из атрибутов `[Display]`, и вкладка «Команды». |
| [Properties/AssemblyInfo.cs](RuSpaceTools/Properties/AssemblyInfo.cs) | Атрибуты сборки. |

### Команды (`Commands/`)

Каждый модуль наследует `PluginCommandModule` (см. утилиты).

| Файл | Назначение |
|---|---|
| [ClaimCommand.cs](RuSpaceTools/Commands/ClaimCommand.cs) | `!claim`. |
| [ConvertCommand.cs](RuSpaceTools/Commands/ConvertCommand.cs) | `!convert`. |
| [FixRespawnCommand.cs](RuSpaceTools/Commands/FixRespawnCommand.cs) | `!fixrespawn`. |
| [GridSaleCommands.cs](RuSpaceTools/Commands/GridSaleCommands.cs) | `!grid sell`, `!grid buy`, `!grid cancel`; завершение просроченных продаж. |
| [GridFlipCommand.cs](RuSpaceTools/Commands/GridFlipCommand.cs) | `!grid flip`: пересоздание группы гридов над тем же местом кокпитом вверх. |
| [GridCleanVoxelsCommand.cs](RuSpaceTools/Commands/GridCleanVoxelsCommand.cs) | `!grid cleanvoxels`: подсчёт грунта в фоновом потоке, вырезание коробками по нескольку за тик. |
| [GridLiftCommand.cs](RuSpaceTools/Commands/GridLiftCommand.cs) | `!grid lift`: поиск провалившихся гридов, высота по грунту под корпусом, телепорт со сбросом скорости. |
| [EconomyCommands.cs](RuSpaceTools/Commands/EconomyCommands.cs) | `!eco help`, `!eco balance`. |
| [StationCommands.cs](RuSpaceTools/Commands/StationCommands.cs) | Админские команды станций экономики (`!eco station …`, `!eco factions`, `!eco gps` и др.). |
| [ZoneCommands.cs](RuSpaceTools/Commands/ZoneCommands.cs) | `!zone list/info/create/remove`. |
| [PlanetCommands.cs](RuSpaceTools/Commands/PlanetCommands.cs) | `!planet gps`: метки центров планет. |
| [HackNoiseCommands.cs](RuSpaceTools/Commands/HackNoiseCommands.cs) | `!hacknoise test`, `!hacknoise status`. |

### Фоновые модули (`Features/`)

| Файл | Назначение |
|---|---|
| [HackNoise.cs](RuSpaceTools/Features/HackNoise.cs) | Отслеживание захватов гридов, метки и уведомления владельцу. |
| [PlanetGpsOnJoin.cs](RuSpaceTools/Features/PlanetGpsOnJoin.cs) | Выдача меток планет игроку после входа на сервер. |
| [EconomyLog.cs](RuSpaceTools/Features/EconomyLog.cs) | Лог изменений баланса и сообщения в чат. |
| [StationDiscovery.cs](RuSpaceTools/Features/StationDiscovery.cs) | Метка станции игроку при входе в радиус станции. |
| [StationBeacons.cs](RuSpaceTools/Features/StationBeacons.cs) | Тип станции в HUD-тексте маяков и антенн при каждом появлении грида станции. |

### Патчи (`Patches/`, Torch PatchManager)

| Файл | Назначение |
|---|---|
| [StationSafeZoneBlacklist.cs](RuSpaceTools/Patches/StationSafeZoneBlacklist.cs) | Чёрный список фракций в зонах торговых станций (новых и уже существующих). |
| [StationNpcCount.cs](RuSpaceTools/Patches/StationNpcCount.cs) | Число NPC-экипажа станций через `MaxNPCCount` префабов. |
| [ChatBroadcasterPatch.cs](RuSpaceTools/Patches/ChatBroadcasterPatch.cs) | Ограничения блока Chat Broadcast. |

### Утилиты (`Utils/`)

| Файл | Назначение |
|---|---|
| [PluginCommandModule.cs](RuSpaceTools/Utils/PluginCommandModule.cs) | Базовый класс команд: проверки с ответом (`Enabled`, `HasCharacter`, `NotAdminProtected`, `CooldownOver`), `IsAdmin`, `Reply` (окно или консоль), `RunOnGameThread`, получатели GPS-меток, список всех команд. |
| [Confirmations.cs](RuSpaceTools/Utils/Confirmations.cs) | `Confirmations<T>` — ожидание повтора команды для подтверждения; `Cooldowns` — кулдауны по игрокам. |
| [Grids.cs](RuSpaceTools/Utils/Grids.cs) | Грид и его группа под прицелом, физическая группа, самый большой грид, админская защита, игроки в креслах. |
| [Ownership.cs](RuSpaceTools/Utils/Ownership.cs) | Фракции и владельцы гридов, проверка лимитов мира и передача авторства (PCU). |
| [Players.cs](RuSpaceTools/Utils/Players.cs) | Поиск игрока по имени (без учёта регистра), SteamID или identity id; имя с тегом фракции; сообщение в чат одному игроку. |
| [Money.cs](RuSpaceTools/Utils/Money.cs) | Баланс, списание и начисление кредитов. |
| [Stations.cs](RuSpaceTools/Utils/Stations.cs) | Фракции экономики, имя и цвет GPS-меток станций (общий шаблон для `!eco gps`, обнаружения и маяков). |

## Сборка

Проект берёт сборки игры и Torch из папки локального сервера Torch: свойство `TorchDir` в
[RuSpaceTools.csproj](RuSpaceTools/RuSpaceTools.csproj), по умолчанию `C:\Server-SE\Torch`. Собирается в Visual Studio 2022
или из командной строки:

```
MSBuild.exe RuSpaceTools\RuSpaceTools.csproj /p:Configuration=Release
MSBuild.exe RuSpaceTools\RuSpaceTools.csproj /p:TorchDir=D:\Torch
```

Новый `.cs` нужно добавить в csproj (`<Compile Include="…" />`), сам он не подхватывается.

Упаковка: `RuSpaceTools.dll` и [manifest.xml](manifest.xml) в корень `Build\RuSpaceTools.zip`. Zip копируется в
`Plugins\` сервера Torch и загружается при следующем запуске.

## Релиз

Сборку, упаковку и релиз делает [tools/release.ps1](tools/release.ps1):

```
powershell -ExecutionPolicy Bypass -File tools\release.ps1            # собрать, упаковать, скопировать на тестовый сервер
powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Publish   # то же, затем тег v<версия> и релиз на GitHub
```

Версия берётся из `<Version>` в [manifest.xml](manifest.xml): перед релизом её нужно повысить и закоммитить.
Для `-Publish` нужны GitHub CLI (`gh auth login`), чистое рабочее дерево и master, совпадающий с `origin/master`;
тег такой версии не должен существовать. В описание релиза попадают коммиты с прошлого релиза и SHA256 архива.

## Разработка

- Новая команда — класс-наследник `PluginCommandModule` в `Commands/`. Типовые проверки пишутся одной строкой:
  `if (!Enabled(Config.X) || !HasCharacter()) return;`.
- Отвечать игроку через `Respond(...)` (или `Reply(...)` для длинных текстов), а не `Context.Respond`: ответ попадает в
  лог сервера, по нему видно, почему команда отказала.
- Временно, на время обкатки рефакторинга, `Confirmations` пишет в лог строки `[confirm debug]` (метод `Debug` в
  [Confirmations.cs](RuSpaceTools/Utils/Confirmations.cs)). Убрать, когда команды поработают на сервере.
- Команды из консоли Torch выполняются не в игровом потоке, поэтому команды, доступные из консоли, оборачивают тело в
  `RunOnGameThread`. Команды игроков из чата и так приходят в игровом потоке.
- В Torch путь команды не может одновременно быть командой и иметь подкоманды (`grid lift` и `grid lift list`
  конфликтуют). Поэтому варианты делаются одной командой с необязательным аргументом.
- Команды с подтверждением используют `Confirmations<T>`: первый ввод запоминает цель, повтор в срок её подтверждает.
- Исходники в CRLF и UTF-8 с BOM.
