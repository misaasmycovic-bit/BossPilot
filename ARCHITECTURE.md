# Архитектура BossPilot

* `BossPilot/build.txt`, `description.txt`, `Localization/{ru-RU,en-US}.hjson` — версия, описание и переводы.
* `BossPilot/Pilot.cs` — F6, цикл управления, поиск босса и цели, лечение, опрос мира и ввод.
* `BossPilot/Attack.cs`, `Combat.cs` — модели оружия, наблюдение за взмахами и снарядами, выбор оружия, прицеливание и атака.
* `BossPilot/Protection.cs` — чтение здоровья, брони, щитов и категорий урона из tModLoader. Данные передаются через Motion.Health и Harm у Hazard, FireRay и ShapeMap.Area.
* `BossPilot/BattlePlan.cs` — расчёт дистанции Spacing, проверка таймеров Immunity, оценка последствий контактов Injury и торможения Recovery. Не зависит от Terraria.
* `BossPilot/Navigation.cs`, `Escape.cs` — прогноз угроз, выбор манёвра, выход из-под препятствий.
* `BossPilot/Threats.cs`, `Defense.cs`, `Survival.cs` — распознавание снарядов, лучей и зон урона, арена, Стена плоти, крюк и слизень.
* `BossPilot/Dodge.cs` — рост области урона, сопоставление выстрелов, прогноз серий с затуханием и проверкой совпадений с фазовыми предупреждениями.
* `BossPilot/Windup.cs` — наблюдения за движением и AI по слоту NPC. При разрыве наблюдений, смене типа или телепортации история сбрасывается. В .bpr попадают готовые прогнозы Hazard с Confidence. В старых записях отсутствие этого поля сохраняет прежний полный вес.
* `BossPilot/RiskMap.cs` — карта риска в мировых координатах. Слои по 12 тиков, ячейки по 16 пикселей, проверка выходов до 48 пикселей. Кэш живёт один вызов Choose. Учитывает перемещение между срезами, форму угрозы, лучи, особые зоны, стены и лаву. Mechanics.cs даёт траектории сегментов и оценку взрыва.
* `BossPilot/BeamSearch.cs` — до четырёх лучших продолжений на шаг. Navigation.Evaluate заново проводит каждый путь через общую физику и проверку угроз. В Plan.Sequence сохраняется цепочка, в Route.Sequence может остаться её часть без рывка. Stability.cs исключает такую часть из обычного сглаживания ввода.
* `BossPilot/Confinement.cs` — препятствия и угрозы по восьми направлениям сейчас и через 12 и 24 тика. Проверяет сужение и принадлежность сегментов одной семье, предлагает выход.
* `BossPilot/BossRhythm.cs` — отдельные циклы разгона и стрельбы для каждого наблюдаемого босса. Pilot.cs передаёт изменения состояния, Threats.cs — замеченные запуски.
* `BossPilot/ProjectileMotion.cs` — классификация движения и связь осколков с родительским снарядом. Mechanics.ShotMotion интегрирует скорость. Для повторов сохраняются модель в Hazard.Model и готовые предупреждения в Threats.
* `BossPilot/Dash.cs` — действующий рывок, ввод Terraria и Calamity, проверка прохода через снаряд.
* `BossPilot/DamageLog.cs` — обработка OnHurt и текстовый журнал попаданий.
* `BossPilot/CalamityInput.cs` — автоматические нажатия ярости и адреналина Calamity.
* `Tests/{Tests.csproj,Program.cs}` — симулятор. `Checks/ProbePilot/{build.txt,Check.cs,Localization/}` — отдельный мод для проверки в tModLoader.
* `Results/{Navigation,Items,Build}.txt` — протоколы. `README.ru.md` — установка и использование. `AGENTS.md` — порядок работы.

## Один игровой тик

1. Pilot.SetControls получает состояние игрока и мира. Overhaul.cs и Mechanics.cs дополняют общий прогноз признаками конкретных атак. Перед добавлением новой эвристики проверь существующие предупреждения и прогноз серий в Dodge.cs, чтобы не учитывать атаку дважды.
2. Equipment.cs, Observation.cs и Learning.cs дают характеристики движения по экипировке и наблюдениям. Mobility.cs оценивает запас способов спасения.
3. Navigation.Choose разделяет экстренный прогноз (18 тиков), проверку пути (60) и выбор позиции (180). Для посадки геометрия проверяется до 112 тиков. Подвижные угрозы после 60 тиков влияют на стоимость позиции. Планировщик получает рельеф, состояние движения, босса и угрозы. Сравнивает траектории, включая продолжение из Stability.cs. В игру передаётся первая команда, на следующем тике обстановка оценивается заново.
4. Replay.cs сохраняет входные данные и решения. DamageLog.cs обрабатывает попадание. Tests/RecordedTerrain.cs и Tests/Branch.cs нужны для альтернативного движения, Tests/Viewer.html открывает запись локально.

При добавлении состояния планировщика проверь запись, чтение старых .bpr и передачу состояния между тиками в симуляторе. Общие файлы подключаются явно в Tests/Tests.csproj. Отделяй чтение Terraria от воспроизводимых расчётов.

## Сборка и проверка

Из корня репозитория в Bash задай TML равным каталогу установленного tModLoader. Нужен SDK .NET 8.

```bash
SRC="$PWD/BossPilot"
(cd "$TML" && dotnet tModLoader.dll -server -build "$SRC" -tmlsavedirectory "$TML_SAVE")
dotnet run --project Tests/Tests.csproj -c Release -p:TMLPath="$TML"
```

TML_SAVE должен указывать на абсолютный путь к отдельному каталогу сохранений. Результат сборки — $TML_SAVE/Mods/BossPilot.tmod. Для отдельной записи добавь к последней команде `-- --replay hit.bpr` или `-- --branch hit.bpr 60 auto report.html`. Для игры достаточно мода BossPilot, ProbePilot служит для диагностики.


## Воспроизведение сравнения блока 1

```bash
dotnet build Tests/Tests.csproj -c Release -p:TMLPath="$TML"
DOTNET_TieredCompilation=0 dotnet Tests/bin/Release/net8.0/Tests.dll --block1
```

`Tests/ForecastTests.cs` проверяет сигналы, карту, перезарядку и повтор записи. `Tests/BlockScenarios.cs` запускает четыре серии. Для базы 0.9.8 использован коммит c80263b. В нём файлы лежат в корне, поэтому перед сборкой разложите их по папкам по карте выше. В копию Tests перенесите только BlockScenarios.cs. После объявления Check в старом Program.cs добавьте `if(args.Length==1 && args[0]=="--block1") { BlockScenarios.Run(player,Check,5); return; }`. К команде сборки базы добавьте `-p:DefineConstants=BASELINE`. Это отключает новый датчик подготовки атаки и требования к результату старой версии. Физика и сценарии одинаковы.

## Проверка блока 2

```bash
dotnet build Tests/Tests.csproj -c Release -p:TMLPath="$TML"
dotnet Tests/bin/Release/net8.0/Tests.dll --block2
DOTNET_TieredCompilation=0 dotnet Tests/bin/Release/net8.0/Tests.dll --compare /path/to/replays/*.bpr
```

Без аргументов симулятор включает Block2Tests. Для сравнения нужны .bpr с окнами тайлов. В копии 0.9.12 достаточно добавить Tests/LogComparison.cs и вызов из ветки `--compare` в Tests/Program.cs, затем собрать и запустить те же команды сравнения. Файлы подаются в одинаковом порядке.

Столбец changed показывает отличия от записи на сохранённой сетке тайлов, unsafe — число кадров без полностью безопасного плана. original60 и branch60 — тики пересечений в последних 60 кадрах на исходных и расчётных координатах. Ограничения окна карты и расчёта перезарядки перечислены в конце строки. При проверке точного совпадения исходной версии используйте `--replay` с ответами на фактические запросы рельефа. Ветвление и сравнение требуют отдельной геометрии для новых путей.

## Проверка блока 3

```bash
dotnet build Tests/Tests.csproj -c Release -p:TMLPath="$TML"
dotnet Tests/bin/Release/net8.0/Tests.dll --block3
DOTNET_TieredCompilation=0 dotnet Tests/bin/Release/net8.0/Tests.dll --compare /path/to/replays/*.bpr
```

Без аргументов выполняются и Block2Tests, и Block3Tests. Для сравнения повторите команду с DLL версии 0.9.16 и теми же файлами в том же порядке. Старые записи имеют нулевое Health.Life и неизвестную категорию. Тогда планировщик использует прежнюю оценку геометрии без предположений об иммунитете. Ветвление читает здоровье и таймеры каждого исходного кадра. Альтернативный урон в состояние следующего кадра не переносится.
