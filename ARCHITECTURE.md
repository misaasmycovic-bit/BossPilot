# Архитектура BossPilot

* `BossPilot/build.txt`, `description.txt`, `Localization/{ru-RU,en-US}.hjson` — версия, описание и переводы.
* `BossPilot/Pilot.cs` — F6, цикл управления, поиск босса и цели, лечение, опрос мира и ввод.
* `BossPilot/Attack.cs`, `Combat.cs` — модели оружия, наблюдение за взмахами и снарядами, выбор оружия, прицеливание и атака.
* `BossPilot/Navigation.cs`, `Escape.cs` — прогноз угроз, выбор манёвра, выход из-под препятствий.
* `BossPilot/Threats.cs`, `Defense.cs`, `Survival.cs` — распознавание снарядов, лучей и зон урона, арена, Стена плоти, крюк и слизень.
* `BossPilot/Dodge.cs` — рост области урона, сопоставление выстрелов, прогноз серий.
* `BossPilot/Dash.cs` — действующий рывок, ввод Terraria и Calamity, проверка прохода через снаряд.
* `BossPilot/DamageLog.cs` — обработка OnHurt и текстовый журнал попаданий.
* `BossPilot/CalamityInput.cs` — автоматические нажатия ярости и адреналина Calamity.
* `Tests/{Tests.csproj,Program.cs}` — симулятор. `Checks/ProbePilot/{build.txt,Check.cs,Localization/}` — отдельный мод для проверки в tModLoader.
* `Results/{Navigation,Items,Build}.txt` — протоколы. `README.ru.md` — установка и использование. `AGENTS.md` — порядок работы.

## Один игровой тик

1. Pilot.SetControls получает состояние игрока и мира. Overhaul.cs и Mechanics.cs дополняют общий прогноз признаками конкретных атак. Перед добавлением новой эвристики проверь существующие предупреждения и прогноз серий в Dodge.cs, чтобы не учитывать атаку дважды.
2. Equipment.cs, Observation.cs и Learning.cs дают характеристики движения по экипировке и наблюдениям. Mobility.cs оценивает запас способов спасения.
3. Navigation.Choose получает рельеф, состояние движения, босса и угрозы. Сравнивает траектории, включая продолжение из Stability.cs. В игру передаётся первая команда, на следующем тике обстановка оценивается заново.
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
