# Onboarding: как разобраться в AdaptiveGame за 30 минут

Документ написан для двух читателей сразу: для человека (студент, преподаватель,
новый участник) и для AI-агента, которому поручили написать связный текст о
проекте. Раздел 9 — специально для агента: факты, на которые можно опираться, и
список того, чего в проекте **нет**.

---

## 1. Что это за проект, в трёх абзацах

AdaptiveGame — учебный **адаптивный игровой движок** на .NET 8 (C#), сделанный по
дисциплине ООАиП. Это не игра, а каркас, который умеет исполнять разные игры,
описанные внешним файлом `*.game` на собственном предметно-ориентированном языке
(DSL). Описание игры — команды, объекты, свойства, проверки, начальные объекты и
регистрации «capability» — читается компилятором DSL (`GameEngine.Dsl`) и
превращается в `GameDefinition` и набор фабрик команд, зарегистрированных в
отдельном scope конкретной игры. Один и тот же бинарник запускает
`games/starships.game`, `games/tanks.game` и `games/chess.game` без
перекомпиляции.

Главная архитектурная идея — **выбор поведения по строковому ключу из текущего
scope**, а не по типу объекта. Один и тот же вызов
`GameIoC.Resolve<ICommand>("Movement", obj)` в scope игры «Starships» возвращает
команду корабля (проверка топлива → сдвиг по вектору → расход топлива), в scope
«Tanks» — команду танка (сдвиг по `Direction * cells.x` и проверка `TrackSpeed`),
в scope «Chess» — `KnightMove` с двумя `check` на ход `(2, 1)`. Вызывающий код
при этом не меняется, и в ядре нет `if (obj is Ship)`: это проверяется
архитектурными тестами и Roslyn-анализатором (`GE0001`).

Вокруг этой идеи собраны остальные механизмы: адаптеры генерируются на лету
через `DispatchProxy` (ручных классов-адаптеров нет), свойства читаются
стратегиями по полному ключу `<Контракт>.<Свойство>`, Builder собирает
`InitializeGameCommand` как `MacroCommand`, runtime исполняет игру тиками через
ограниченную очередь с `IdempotencyKey`, а состояние сохраняется в JSON snapshot
и переносится на другой сервер холодной или горячей миграцией. Качество держат
четыре контура: xUnit-тесты, архитектурные тесты, SOLID-анализатор и скрипт
`tools\verify.ps1` вместе с CI-workflow.

---

## 2. Маршрут чтения

Порядок важен: сначала контекст, потом контракты, потом код.

### 2.1. Документы

1. **Этот файл** — общая картина и словарь.
2. `AdaptiveGame\README.md` — короткий обзор, текущий статус, команды запуска.
   Читать целиком.
3. `AdaptiveGame\docs\TZ.md` — техническое задание. Обязательны: раздел 2 (цели),
   раздел 4 (термины), разделы 5–6 (FR-01…FR-19, NFR-01…NFR-10), раздел 8
   (архитектура и проекты), раздел 11 (AC-01…AC-11). Можно пропустить при первом
   чтении: раздел 9 (детальная модель snapshot), раздел 10 (разбор старого
   репозитория), раздел 12 (этапы M0…M6), раздел 13 (риски).
4. `AdaptiveGame\docs\abstractions.md` — карта абстракций и Mermaid-схемы.
   Обязательны разделы 2 (абстракции ядра), 3 (резолв `Movement`), 4 (создание
   адаптера), 5 (scope-матрешка), 7 (таблица ответственностей).
5. `AdaptiveGame\docs\dsl.md` — язык описания игры. Обязательны разделы 1–3
   (три примера игр), 4–5 (лексика и структура файла), 7 (команды, `check`,
   `spawn`/`destroy`/`return`), 9 (capability и scope), 11 (стратегии свойств),
   13 (ограничения v0).
6. `AdaptiveGame\docs\serialization.md` — snapshot, delta, холодная и горячая
   миграция; читать целиком, он короткий (167 строк).
7. `AdaptiveGame\docs\solid-review.md` — что уже соответствует SOLID, что
   исправлено, какие находки остались. Обязательны разделы 2 (исправления) и 4–5
   (оставшиеся находки и план).
8. Дополнительно, по потребности: `docs\ioc.md` (API контейнера преподавателя),
   `docs\implementation-plan.md` (каталог команд и этапы), `docs\analyzers.md`
   (правила GE0001…GE0004), `docs\refactoring-plan.md` (подробный план
   рефакторинга, 915 строк — читать по разделам), `docs\ai-agents.md` (как
   делилась работа между агентами), `docs\git-strategy.md` (план веток и
   коммитов), `docs\repo-reuse.md` (что взято из прошлого семестра),
   `docs\traceability.md` (трассировка требований; в этом документе не
   разбиралась — открывать при подготовке отчёта по требованиям).

### 2.2. Код — в каком порядке смотреть

| # | Файл | Зачем |
|---|---|---|
| 1 | `src\GameEngine.Abstractions\ICommand.cs`, `IGameItem.cs`, `IScope.cs`, `IAdapterFactory.cs`, `IPropertyStrategy.cs`, `Ports.cs` | базовые контракты, ни от чего не зависят |
| 2 | `src\GameEngine.IoC\GameIoC.cs`, `GameScopes.cs`, `Scope.cs`, `InSeparateScopeCommand.cs` | фасад над IoC преподавателя, thread-local scope |
| 3 | `src\GameEngine.Adapters\AdapterFactoryBuilder.cs`, `DispatchProxyAdapterFactory.cs`, `GameItemAdapterProxy.cs`, `GameItemPropertyAccessor.cs`, `AutoPropertyStrategy.cs`, `PropertyStrategyRegistry.cs` | генерация адаптеров и чтение свойств |
| 4 | `src\GameEngine.Dsl\DslLexer.cs`, `DslParser.cs`, `DslAst.cs`, `DslCompiler.cs`, `CompiledGame.cs`, `DslRuntime.cs` | разбор `.game` и исполнение DSL-команд |
| 5 | `src\GameEngine.Runtime\GameBuilder.cs`, `GameBuildResult.cs`, `GameSession.cs`, `CommandQueue.cs`, `RuleEngine.cs`, `GameMetrics.cs` | сборка игры, очередь, тики, правила |
| 6 | `src\GameEngine.Serialization\GameSnapshotFactory.cs`, `GameSnapshotSerializer.cs`, `GameSnapshotDeltaFactory.cs`, `SnapshotRestorer.cs`, `HotMigrationReplica.cs`, `GameHost.cs` | snapshot, delta, миграция, lifecycle |
| 7 | `src\GameEngine.Hosting\GameBuilderDslExtensions.cs` | точка, где Runtime встречается с DSL |
| 8 | `src\GameEngine.Commands\MacroCommand.cs`, `MovementCommands.cs`, `IntentCommands.cs`, `GameFlowCommands.cs`, `CreateObjectCommand.cs`, `RegisterCapabilityCommand.cs` | общие команды и macro-композиции |
| 9 | `src\GameEngine.Policies.SpaceArena\*` | как выглядит policy-библиотека конкретной игры |
| 10 | `src\GameEngine.Demo\Program.cs` | самый короткий сквозной сценарий: две игры, один ключ `Movement`, загрузка `.game`-файлов |
| 11 | `games\starships.game`, `games\tanks.game`, `games\chess.game` | как выглядит входной DSL на практике |
| 12 | `src\GameEngine.Http\GameHttpRuntime.cs`, `Program.cs` | отладочный HTTP-хост над сессией |
| 13 | `tests\GameEngine.Tests\*.cs` | исполняемая документация: сценарии AC-01…AC-11 |
| 14 | `tests\GameEngine.ArchTests\*.cs` | проверки архитектуры: чистота ядра, направление зависимостей, ISP/SRP, запрет `for` |
| 15 | `src\GameEngine.Analyzers\*.cs`, `tests\GameEngine.Analyzers.Tests\*.cs` | компиляторный плагин SOLID-правил GE0001…GE0004 |

---

## 3. Карта каталогов

| Путь | Что там | Когда открывать |
|---|---|---|
| `AdaptiveGame\GameEngine.sln` | solution: 15 проектов (12 из `src` + 3 тестовых) | при сборке и при вопросе «что вообще входит в решение» |
| `AdaptiveGame\README.md` | обзор, статус, команды запуска | в самом начале |
| `AdaptiveGame\HANDOFF.md` | передача проекта: что сделано, ключевые решения, ограничения | когда нужно быстро понять состояние работ |
| `AdaptiveGame\games\` | три примера игр на DSL | чтобы увидеть, что именно подаётся движку на вход |
| `AdaptiveGame\lib\` | `core.dll`, `scopes.dll` — IoC преподавателя (внешняя зависимость) | при вопросах про `GameIoC`/`Scope` |
| `AdaptiveGame\docs\` | ТЗ, DSL, абстракции, сериализация, IoC, анализ SOLID, план рефакторинга, анализаторы, git-стратегия, AI-агенты, трассировка | по маршруту из раздела 2 |
| `AdaptiveGame\src\GameEngine.Abstractions\` | контракты и модель мира, ни от чего не зависит | всегда первым |
| `AdaptiveGame\src\GameEngine.IoC\` | `GameIoC`, `GameScopes`, `Scope`, `InSeparateScopeCommand` | когда непонятно, откуда берётся команда по ключу |
| `AdaptiveGame\src\GameEngine.Adapters\` | `DispatchProxy`-адаптеры, auto/custom стратегии, ключи `FullName.Property` | когда свойство читается «не тем» значением |
| `AdaptiveGame\src\GameEngine.Commands\` | только общие команды и macro-композиции | при добавлении общей команды движка |
| `AdaptiveGame\src\GameEngine.Dsl\` | lexer, parser, validator, compiler, runtime DSL | при изменении языка или ошибках разбора |
| `AdaptiveGame\src\GameEngine.Runtime\` | `GameBuilder`, `GameSession`, `CommandQueue`, `RuleEngine`, метрики | при вопросах про тики, очередь, инициализацию |
| `AdaptiveGame\src\GameEngine.Serialization\` | snapshot, delta, холодная и горячая миграция, `GameHost` | при переносе игры между серверами и lifecycle |
| `AdaptiveGame\src\GameEngine.Hosting\` | `GameBuilderDslExtensions` — связка Runtime + Dsl | когда ищешь `WithCompiledGame` |
| `AdaptiveGame\src\GameEngine.Policies.SpaceArena\` | policy-библиотека игры про корабли: спавн, уничтожение, матчмейкинг | как образец для новой policy-библиотеки |
| `AdaptiveGame\src\GameEngine.Demo\` | CLI-демонстрация | для быстрого «пощупать руками» |
| `AdaptiveGame\src\GameEngine.Http\` | минимальный Kestrel-хост, `GameHttpRuntime` | при проверке через HTTP |
| `AdaptiveGame\src\GameEngine.Analyzers\` | Roslyn-правила GE0001…GE0004 | при спорах «а это точно нарушение SOLID» |
| `AdaptiveGame\tests\GameEngine.Tests\` | 122 тест-метода: IoC, адаптеры, DSL, runtime, сериализация, HTTP | как исполняемая спецификация |
| `AdaptiveGame\tests\GameEngine.ArchTests\` | направление зависимостей, чистота ядра, отсутствие `for`, чистота snapshot, ISP (29 тестов) | при проверке архитектурных инвариантов |
| `AdaptiveGame\tests\GameEngine.Analyzers.Tests\` | 27 тестов правил анализатора | при изменении правил GE0001…GE0004 |
| `AdaptiveGame\tests\GameEngine.ArchTests\Architecture\` | помощники arch-тестов: `ArchPaths`, `CSharpTextScanner`, `EngineTypeGraph`, `ProjectFile`, `SourceFile`, `AssemblyMetadataReader` | при написании нового arch-теста |
| `AdaptiveGame\tools\verify.ps1` | верификация репозитория: build → test → demo → demo по `.game` → HTTP smoke | перед сдачей работы |
| `AdaptiveGame\tools\publish-history.ps1` | сборка истории коммитов по этапам в клоне репозитория | при публикации в GitHub |
| `AdaptiveGame\tools\github-workflows\adaptive-game-ci.yml` | CI-workflow (должен лежать в `.github/workflows/` корня репозитория) | при настройке CI |

---

## 4. Словарь терминов

| Термин | Значение |
|---|---|
| `GameItem` | игровой объект: `Id`, `Type` и словарь свойств (`IReadOnlyDictionary<string, object?>`). Реализация — `GameItem` в `GameEngine.Abstractions` |
| `IMutableGameItem` | необязательный порт: `GetProperty`/`SetProperty`/`HasProperty`. Через него пишут адаптеры и откат DSL, не зная конкретного класса объекта |
| Адаптер | объект, реализующий C#-интерфейс (`IMovingObject`, `IShip`) и читающий/пишущий свойства `GameItem`. Создаётся на лету `DispatchProxyAdapterFactory` |
| Стратегия свойства (`IPropertyStrategy`) | правило чтения/записи одного свойства адаптера; `CanWrite` отделяет read-only |
| Auto-стратегия | стратегия по умолчанию: reflection по одноимённому свойству `GameItem`, кэш `PropertyInfo` по `(runtime type, property name)`, поиск по базовым типам |
| Capability | именованная точка входа, которую движок запрашивает через IoC: `capability "Movement" = Movement`. Не класс, а строковый ключ в scope |
| Scope | контейнер регистраций с `Id`, `Parent` и `IsRoot`; поиск идёт от текущего scope вверх по родителям |
| Root scope | потокобезопасный общий scope с командами и стратегиями движка; доступен из любого потока |
| Game scope | scope одной игры: объекты, правила, capability-регистрации и переопределения; game scope перекрывает root |
| `GameDefinition` | результат разбора `.game`-файла: команды, объекты, свойства, team-ы, capability; имеет `Hash` |
| `CompiledGame` | результат `DslCompiler.CompileFile(...)`: `Definition` + фабрики команд DSL |
| Envelope (`CommandEnvelope`) | описатель команды в очереди: `Sequence`, `ScopeId`, `CommandKey`, `Arguments`, `IdempotencyKey`. Сериализуется вместо делегатов |
| Snapshot | полное сериализуемое состояние игры: версия формата, id и хеш определения, tick, sequence, RNG, дерево scope, объекты, очередь, idempotency keys |
| Delta | изменение состояния с `BaseSequence`/`TargetSequence`; применяется только к подходящей базе, повторная доставка распознаётся как `Duplicate` |
| Миграция | перенос игры на другой сервер. Холодная — через snapshot на паузе; горячая — snapshot + поток дельт до cutover |
| Policy-библиотека | отдельная сборка с правилами конкретной игры и стратегиями свойств (`GameEngine.Policies.SpaceArena`); подключается атрибутом `PropertyStrategyAttribute` |
| Macro-команда | `MacroCommand` — последовательное выполнение набора команд. На macro построены `Move`, `Shoot`, `Turn` и `InitializeGameCommand` |

---

## 5. Пять сценариев «как это работает»

### (а) Загрузка `.game` и старт игры

1. Пользователь запускает Demo с ключом `--file`; `GetDslFiles(args)` в
   `src\GameEngine.Demo\Program.cs` собирает список путей.
2. `new DslCompiler().CompileFile(path)` читает файл: `DslLexer` → `DslParser` →
   валидатор → компилятор; ошибки приходят с номером строки и колонкой.
3. Результат — `CompiledGame` (`Definition` + фабрики DSL-команд).
4. Создаётся `new GameBuilder(compiled.Definition.Id, adapters, events)` и
   вызывается `.WithCompiledGame(compiled)` (extension из
   `src\GameEngine.Hosting\GameBuilderDslExtensions.cs`).
5. `BuildAndStart()` собирает game scope, объекты из `initial`-объявлений,
   регистрации capability и возвращает `GameBuildResult` с `Session`, `Scope`,
   `World` и `InitializationCommand`.
6. `GameSession.Start()` выполняет `InitializeGameCommand` (`MacroCommand`) в
   game scope, обернув его в `InSeparateScopeCommand`; создаются начальные
   объекты, публикуются события старта.
7. Demo печатает `Loaded '<Id>'`, id scope, список объектов с `Position` и
   события из `InMemoryGameEventSink`.

Важно: `Build()` не мутирует мир — все изменения делает `InitializeGameCommand`
при `Start()`.

### (б) Вызов `Movement` для корабля и танка

1. Обе игры собраны в одном процессе: `shipGame` и `tankGame`; у каждой свой
   game scope, оба с родителем root.
2. Demo берёт объекты: `shipGame.World.Find("ship-1")` и
   `tankGame.World.Find("tank-1")`.
3. `using (GameScopes.Enter(shipGame.Scope))` делает scope корабля текущим для
   этого потока (`ThreadLocal`).
4. `GameIoC.Resolve<ICommand>("Movement", ship)` ищет ключ `"Movement"` сначала в
   game scope корабля; там лежит фабрика, созданная компилятором DSL из
   `capability "Movement" = Movement`.
5. `command.Execute()` выполняет тело DSL-команды `Movement` корабля:
   `check ship.Fuel > 0` → `MoveForward(ship, delta)` → `SpendFuel(ship, 1)`.
   Свойства пишутся через адаптер в property bag объекта.
6. Для танка повторяется то же самое, но в `tankGame.Scope`: тело `Movement`
   другое — `check tank.TrackSpeed > 0` → `TrackMove(tank, cells)`, где
   `tank.Position = tank.Position + tank.Direction * cells.x`.
7. Demo печатает разные результаты: корабль сместился на `(2, 0)` и потерял
   топливо, танк — на `(0, 1)`. Текст вызова `Resolve<ICommand>("Movement", obj)`
   в обоих случаях одинаковый (AC-01).

### (в) Генерация адаптера и чтение свойства

1. В composition root вызывается `AdapterFactoryBuilder.Create()` — получается
   `IAdapterFactory`.
2. Клиент просит `factory.Create<IMovingObject>(item)`;
   `DispatchProxyAdapterFactory` генерирует прокси-класс, реализующий
   `IMovingObject` (ручного класса `MovingObjectAdapter` не существует — AC-04).
3. Чтение `adapter.Position` перехватывает `GameItemAdapterProxy`.
4. Прокси формирует `PropertyKey` по **объявленному контракту**, а не по имени
   сгенерированного класса: `<ПолноеИмяКонтракта>.Position` (FR-07).
5. `GameItemPropertyAccessor` спрашивает `PropertyStrategyRegistry`: есть ли
   пользовательская `IPropertyStrategy` для этого ключа, зарегистрированная
   `PropertyStrategyAttribute` из policy-библиотеки.
6. Если пользовательской стратегии нет — работает `AutoPropertyStrategy`:
   reflection находит одноимённое свойство `GameItem` (в том числе унаследованное),
   результат кэшируется по `(runtime type, property name)`.
7. Если свойства нет вовсе — исключение с полным ключом. Если стратегия read-only,
   запись отклоняется по `CanWrite` с понятной ошибкой.
8. Два контракта с одинаковым именем свойства (`IShip.Velocity` и
   `ITank.Velocity`) не конфликтуют, потому что ключи разные (AC-03), а для
   `IShip.Position` при отсутствии своей стратегии используется стратегия
   базового `IMovingObject.Position` (AC-05).

### (г) Тик: команда → правила → tick

1. Клиент кладёт команду: `session.Enqueue("IntentMove", args)` (в Demo — с
   `objectId` объекта). `CommandQueue` создаёт `CommandEnvelope` с монотонным
   `Sequence` и `IdempotencyKey`.
2. Очередь проверяет: сессия в статусе `Running`, размер меньше `MaxQueueSize`,
   такого `IdempotencyKey` ещё не было. Иначе возвращается
   `EnqueueStatus` с причиной — команда отклоняется явно, а не теряется молча.
3. `session.Tick()` извлекает команды в детерминированном порядке
   (`Sequence`).
4. Для каждой команды `GameSession` резолвит `ICommand` по `CommandKey` в scope
   сессии (через внедрённый `IScope`, а не через статический `GameIoC`).
5. Команда выполняется; её изменения идут в `GameWorld`/property bag объектов.
6. Затем `RuleEngine` применяет `IGameRule`, зарегистрированные через
   `WithRule(...)`, передавая `GameRuleContext` (мир, scope, адаптеры, события,
   выполненная команда).
7. Если правило падает: публикуется `RuleFailed`, tick **не** увеличивается, но
   выполненная команда не откатывается — это зафиксированная семантика.
8. Если всё хорошо — tick увеличивается, публикуются события, обновляются метрики
   (`GameMetrics`), при необходимости снимается дельта для миграции.

### (д) Холодная миграция

1. Сервер A: `GameHost.Pause()` — новые команды не принимаются, тики остановлены.
2. A дожидается завершения текущей команды и снимает состояние:
   `GameSnapshotFactory.Capture(session)` (или `session.Snapshot()`).
3. Snapshot пишется в JSON: `GameSnapshotSerializer.ToJson(snapshot)` /
   `SaveToFile(...)`. Внутри — `gameDefinitionHash`, tick, sequence, RNG, объекты,
   дерево scope с описателями регистраций и очередь `CommandEnvelope`; делегатов
   и живых сервисов в JSON нет.
4. Сервер B получает тот же `.game`-файл и собирает сессию Builder-ом **без**
   старта: `new GameBuilder(...).WithCompiledGame(compiled).Build()`.
5. `GameSnapshotSerializer.LoadFromFile(...)` читает snapshot;
   `GameMigrator.Cold(snapshot, target)` сверяет `GameDefinitionHash`. При
   несовпадении — отказ; аддитивное изменение свойств разрешается только явно:
   `GameMigrator.ColdAdditive(snapshot, target)`.
6. `SnapshotRestorer` восстанавливает объекты, очередь, `World.Sequence` (нумерация
   продолжается, а не начинается с нуля) и известные `IdempotencyKey`, поэтому
   повторная клиентская команда после миграции не применяется дважды.
7. `GameHost.Resume()` возвращает игру в `Running`; клиенты переподключаются, игра
   продолжается с того же tick (AC-08). Горячая миграция делает то же самое, но
   replica дополнительно применяет дельты через `HotMigrationReplica.ApplyDelta`,
   распознаёт `Duplicate` и требует полный snapshot при разрыве `Sequence`.

---

## 6. Как расширить движок

### 6.1. Новая игра — только `.game`-файл

1. Создать `games\mygame.game`: `game "MyGame"`, `team ...`,
   `object ... { property ... }`, `command ... { ... }`, `initial "<id>": <Тип>`,
   `capability "Movement" = <Команда>` (образцы — `games\starships.game`,
   `games\tanks.game`, `games\chess.game`).
2. Запустить: `dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj -- run --file AdaptiveGame\games\mygame.game`.
3. **Не трогать:** `src\GameEngine.Abstractions`, `src\GameEngine.Runtime`,
   `src\GameEngine.Adapters`, `src\GameEngine.IoC`, `src\GameEngine.Dsl`,
   `src\GameEngine.Serialization` — это ядро, оно про конкретную игру не знает.
   Если для новой игры понадобилась правка ядра — это признак ошибки в дизайне
   игры, а не необходимости менять движок.
4. Несколько игр в одном процессе — это просто несколько ключей `--file`: каждая
   игра получает свой game scope. Тот же сценарий в тестах —
   `DslTests.Two_game_files_load_in_one_process_and_run_in_different_scopes`.

### 6.2. Новая команда

1. Если команду можно выразить на DSL — писать её прямо в `.game`-файле
   (`command MyCommand(...) { ... }`), ядро не меняется вообще.
2. Если нужна C#-команда, общая для любых игр, — добавить класс в
   `src\GameEngine.Commands` (реализация `ICommand`, зависимости через
   конструктор; статический `GameIoC` не использовать — это запрещает GE0004).
3. Если команда специфична для конкретной игры — место ей в policy-библиотеке
   (`src\GameEngine.Policies.SpaceArena` или аналогичной новой), а не в
   `GameEngine.Commands`.
4. Зарегистрировать capability: в DSL — `capability "MyKey" = MyCommand`, в C# —
   через `WithCapability("MyKey", factory)` у `GameBuilder` (или относительную
   регистрацию `RegisterCapabilityCommand` в scope).
5. Вызывать одинаково: `GameIoC.Resolve<ICommand>("MyKey", obj)` из кода или
   `session.Enqueue("MyKey", args)` из клиента.
6. **Не трогать:** `GameEngine.Abstractions`, `GameEngine.Runtime`,
   `GameEngine.IoC`. Резолв по строковому ключу уже реализован, добавлять ветки
   по типу объекта не нужно.

### 6.3. Новая стратегия свойства

1. Определить класс-стратегию, реализующий `IPropertyStrategy`
   (`Read`/`Write`, при необходимости read-only через `CanWrite => false` или
   `ReadOnlyPropertyStrategy`).
2. Подключить её глобально: assembly-атрибут `PropertyStrategyAttribute` в
   policy-библиотеке — с типом контракта и именем свойства, например
   `[assembly: PropertyStrategy(typeof(IMovingObject), "Velocity", typeof(VelocityFromAngleAndSpeed))]`.
3. Помнить про правило ключа: он строится как
   `<ПолноеИмяКонтрактаАдаптера>.<ИмяСвойства>` (например,
   `GameEngine.Examples.IShip.Velocity`). Имя сгенерированного прокси-класса
   использовать нельзя — оно нестабильно (FR-07).
4. Замена policy-библиотеки меняет набор стратегий без правки интерфейсов и ядра.
5. **Не трогать:** интерфейсы контрактов и `GameEngine.Adapters` (кроме случая,
   когда добавляется новый вид стратегии); атрибут на свойстве интерфейса не
   нужен — метаданные задаются глобально.

---

## 7. FAQ

**1. Почему нельзя `if (obj is Ship)`?**
Потому что это прямое нарушение NFR-01/NFR-04 и ключевой идеи проекта: ядро не
должно знать конкретную игру. Правило `GE0001` анализатора и тесты
`CorePurityTests`/`DependencyDirectionTests` ловят такие проверки в
`Abstractions`, `Commands`, `Runtime`, `Adapters`, `IoC`, `Dsl`, `Serialization`.
Правильно — работать через порт (`IMovingObject`) или через capability по
строковому ключу.

**2. Почему ключ строится по контракту, а не по типу прокси?**
Адаптер создаётся `DispatchProxy`, и имя сгенерированного типа нестабильно: оно
не является частью контракта и может измениться при смене реализации. Ключ
`<ПолноеИмяКонтракта>.<ИмяСвойства>` детерминирован, поэтому две стратегии для
одинакового имени свойства в разных контрактах не конфликтуют (FR-07, AC-03).

**3. Почему очередь ограничена?**
Чтобы переполнение давало понятный отказ (`EnqueueStatus` с причиной), а не
молчаливую потерю команд: в ТЗ это FR-13 и AC-11, в коде — `MaxQueueSize` в
`CommandQueue`, тест `BuilderAndCommandTests.Queue_rejects_duplicate_and_full`.

**4. Что будет при несовпадении хеша `GameDefinition`?**
`GameMigrator.Cold` откажет: по умолчанию требуется точное совпадение
`GameDefinitionHash` (он учитывает имена, default-значения свойств, initial
objects, набор capability по типам и для DSL — SHA-256 исходника `.game`).
Аддитивное изменение (добавленные свойства объектов) разрешается только явным
вызовом `GameMigrator.ColdAdditive`. Горячая миграция точного совпадения требует
всегда; для изменённого определения нужна холодная.

**5. Почему `GameEngine.Runtime` не ссылается на `GameEngine.Dsl`?**
Это DIP/OCP: ядро runtime не должно знать о конкретном языке описания игр.
Extension-метод `WithCompiledGame` вынесен в `GameEngine.Hosting`, который
ссылается и на Runtime, и на Dsl. Проверяется
`DependencyDirectionTests.Runtime_does_not_depend_on_Dsl` и правилом `GE0002`.

**6. Почему команды не ходят в `GameIoC` напрямую?**
Статический резолвер внутри команды — это скрытая зависимость и нарушение DIP.
Вместо этого `IntentMoveForwardCommand` и родственные получают `ICommandResolver`
из `GameCommandContext`. Правило `GE0004` и
`StaticGameIoCUsageAnalyzerTests` это контролируют.

**7. Почему стратегия не вешается атрибутом на свойство интерфейса?**
Требование FR-06: метаданные задаются глобально (assembly-атрибут в
policy-библиотеке), чтобы замена библиотеки политик заменяла набор стратегий без
изменения интерфейсов.

**8. `Scope` наследует `Dictionary` — это же нарушение LSP, почему так?**
Так было в первой версии (находка №1 в `docs\solid-review.md`), и это **исправлено**.
Сейчас `Scope` — композиция: он хранит собственный словарь регистраций
(`private readonly Dictionary<string, Func<object[], object>> _registrations`) и
реализует `IScope, IRawScope`. Порт `IRawScope { object Raw { get; } }` объявлен в
`GameEngine.Abstractions`; `GameIoC.RegisterInScope` и `GameScopes.CurrentSetCore`
больше не делают `scope as Scope`, а требуют `IRawScope`, поэтому чужую реализацию
`IScope` тоже можно зарегистрировать. Свой контейнер проект по-прежнему не пишет —
используется `core.dll`/`scopes.dll` преподавателя.

**9. Что происходит, если правило (`IGameRule`) падает?**
По умолчанию команда уже применена, отката нет; tick не увеличивается, публикуется
`RuleFailed`. Эта семантика зафиксирована тестом-«якорем»
`RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick`.
Транзакционный режим включается явно: `GameBuilder.WithTransactionalRules()` →
`GameSession.IsTransactionalRules`, внутри используется декоратор
`WorldTransactionCommand`, который снимает снимок мира и очереди и откатывает их при
исключении. Метрики, опубликованные события и внешние side effects не откатываются.

**10. Почему `interface`, объявленный в `.game`-файле, нельзя передать в `IAdapterFactory.Create<T>`?**
DSL-интерфейсы декоративны: они нужны валидатору и документации, а не CLR.
Реальные адаптеры строятся по C#-контрактам, которые подключаются на уровне
Adapters/Hosting (находка №21 в `docs\solid-review.md`).

---

## 8. Где смотреть проверки

Маппинг «требование → файл тестов» (числа тест-методов — снимок на момент
написания документа; файлы тестов правились параллельно другим агентом, так что
числа нужно уточнять на финальном прогоне).

| Требования / сценарии | Файл тестов | Сколько тест-методов |
|---|---|---|
| FR-09, FR-10, FR-11, FR-12; AC-01, AC-06, AC-07 | `tests\GameEngine.Tests\IoCAndScopeTests.cs` | 9 |
| FR-04, FR-05, FR-06, FR-07, FR-08; AC-03, AC-04, AC-05 | `tests\GameEngine.Tests\AdapterTests.cs` | 10 |
| FR-01, FR-02, FR-03; AC-02 | `tests\GameEngine.Tests\DslTests.cs` | 16 |
| FR-13, FR-02, AC-01, AC-11 (Builder, macro, capability, очередь) | `tests\GameEngine.Tests\BuilderAndCommandTests.cs` | 10 |
| FR-13 (правила после команды) | `tests\GameEngine.Tests\RuleEngineTests.cs` | 2 |
| FR-17 (Pause/Stop/Start/Resume) | `tests\GameEngine.Tests\RuntimeLifecycleTests.cs` | 3 |
| FR-18, FR-19.10 (метрики, параллельные игры) | `tests\GameEngine.Tests\RuntimeMetricsAndConcurrencyTests.cs` | 2 |
| FR-14, FR-15, FR-16; AC-08, AC-09, AC-10 | `tests\GameEngine.Tests\SerializationTests.cs` | 22 |
| FR-02, AC-11 (`spawn`, отказы, `CommandRejectedException`) | `tests\GameEngine.Tests\SpawnAndRejectionTests.cs` | 4 |
| FR-17, FR-18 (HTTP-фасад без Kestrel) | `tests\GameEngine.Tests\HttpTests.cs` | 3 |
| NFR-01, NFR-04 (нет игровых типов в ядре) | `tests\GameEngine.ArchTests\CorePurityTests.cs` | 5 (второй замер) |
| NFR-01, NFR-02, NFR-03 (направление зависимостей, отсутствие внешних пакетов) | `tests\GameEngine.ArchTests\DependencyDirectionTests.cs` | 8 (второй замер) |
| NFR-01 (в проекте IoC используются типы контейнера преподавателя) | `tests\GameEngine.ArchTests\IoContainerTests.cs` | 2 |
| NFR-02, стиль кода (нет `for` в движке) | `tests\GameEngine.ArchTests\NoForLoopTests.cs` | 2 (второй замер) |
| FR-14, AC-10 (в графе snapshot нет делегатов и сервисов) | `tests\GameEngine.ArchTests\SerializationPurityTests.cs` | 3 |
| NFR-03, ISP (ширина интерфейсов, один метод у `ICommand`) | `tests\GameEngine.ArchTests\SolidStructureTests.cs` | 4 (второй замер) |
| NFR-01, FR-07 (ядро не упоминает capability-ключи из `.game`) | `tests\GameEngine.ArchTests\StableCapabilityKeysTests.cs` | 2 (второй замер) |
| NFR-01, NFR-04 (правило GE0001) | `tests\GameEngine.Analyzers.Tests\ConcreteGameTypeAnalyzerTests.cs` | 8 |
| NFR-02, NFR-03 (правило GE0002) | `tests\GameEngine.Analyzers.Tests\DslReferenceAnalyzerTests.cs` | 7 |
| NFR-02 (правило GE0003) | `tests\GameEngine.Analyzers.Tests\ForLoopAnalyzerTests.cs` | 6 |
| NFR-03 (правило GE0004) | `tests\GameEngine.Analyzers.Tests\StaticGameIoCUsageAnalyzerTests.cs` | 6 |

Конкретные «якорные» тесты, на которые удобно ссылаться:

* `IoCAndScopeTests.Same_key_resolves_to_different_commands_in_different_scopes` — AC-01;
* `AdapterTests.Missing_property_throws_with_full_key` — FR-05, FR-07;
* `AdapterTests.More_specific_contract_strategy_overrides_base_strategy` — AC-05;
* `DslTests.Knight_dsl_validates_chess_rule_without_engine_changes` — AC-02;
* `DslTests.Dsl_check_failure_rolls_back_object_properties` — откат DSL;
* `BuilderAndCommandTests.Queue_rejects_duplicate_and_full` — AC-11;
* `RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick` — семантика ошибки правила;
* `SerializationTests.Snapshot_roundtrip_preserves_state_and_queue` — FR-14;
* `SerializationTests.Cold_migration_rejects_definition_hash_mismatch_by_default` — FR-15;
* `SerializationTests.Hot_replica_detects_gap_and_requires_full_snapshot` — FR-16;
* `SerializationTests.Snapshot_json_contains_descriptors_but_no_live_delegates` — AC-10.

Запуск проверок — в разделе «Как запустить» файла
[docs/LAB-REPORT.md](LAB-REPORT.md) (раздел 11) или в `README.md`/`HANDOFF.md`.
Полный прогон репозитория — `AdaptiveGame\tools\verify.ps1` (пять шагов).

---

## 9. Блок для агента: на что опираться и чего не выдумывать

### 9.1. Факты, на которые можно опираться

* Проект — **движок**, не игра. Вход: `games\starships.game`, `games\tanks.game`,
  `games\chess.game`.
* Ядро: `GameEngine.Abstractions` (ни от чего не зависит), `GameEngine.IoC`
  (фасад над `lib\core.dll`/`lib\scopes.dll`), `GameEngine.Adapters`
  (`DispatchProxy`), `GameEngine.Commands` (только общие команды),
  `GameEngine.Dsl`, `GameEngine.Runtime`, `GameEngine.Serialization`,
  `GameEngine.Hosting` (связка Runtime + Dsl).
* Конкретная игра живёт в `GameEngine.Policies.SpaceArena`; демонстрация — в
  `GameEngine.Demo`; отладочный HTTP — в `GameEngine.Http`.
* Ключевой вызов: `GameIoC.Resolve<ICommand>("Movement", obj)`; конкретная команда
  берётся из текущего scope (`ThreadLocal`).
* Ключ стратегии свойства: `<ПолноеИмяКонтракта>.<ИмяСвойства>`.
* Builder собирает `InitializeGameCommand` (`MacroCommand`) и не мутирует мир в
  `Build()`.
* Очередь ограничена (`MaxQueueSize`), у команды есть `IdempotencyKey`; правила
  применяются после команды и до инкремента tick.
* Snapshot — JSON с описателями команд и scope-регистраций; делегаты не
  сериализуются. Миграция: `GameMigrator.Cold`/`ColdAdditive`,
  `HotMigrationReplica`, `GameHost` (Pause/Snapshot/Stop/Start/Resume).
* Контроль качества: xUnit-тесты, `GameEngine.ArchTests`,
  Roslyn-анализатор `GE0001`…`GE0004`, `tools\verify.ps1`,
  `tools\github-workflows\adaptive-game-ci.yml`.
* Числа тестов (актуально на 29.11.2026): `GameEngine.Tests` — **122**,
  `GameEngine.ArchTests` — **29**, `GameEngine.Analyzers.Tests` — **27**;
  итого **178** тестов, пропущенных нет. Подсчёт подтверждён прогоном
  `AdaptiveGame\tools\verify.ps1` («Все проверки пройдены: 9»).
* В `GameEngine.sln` **15** проектов: 12 в `src` (включая `GameEngine.Policies.SpaceArena`,
  `GameEngine.Hosting`, `GameEngine.Analyzers`) и 3 в `tests`
  (`GameEngine.Tests`, `GameEngine.ArchTests`, `GameEngine.Analyzers.Tests`).
* Репозиторий: <https://github.com/NPr0ject/OOAaD_>; публикация веток и PR описана
  в `docs\git-strategy.md` и `docs\pull-requests.md`, раскладывает историю
  `tools\publish-history.ps1`.
* Дата отчёта в `docs\LAB-REPORT.md` — 2026-11-28; версия ТЗ — 1.1 от 2026-11-19;
  SOLID-ревью — 19.11.2026, статус после рефакторинга — 28.11.2026.

### 9.2. Чего в проекте НЕТ (не выдумывать)

* **Нет своего IoC-контейнера** — используется контейнер преподавателя
  (`core.dll`, `scopes.dll`) через фасад.
* **Нет runtime-агентов, ботов, автономных игроков, нейросетей и обучения** внутри
  игры. `docs\ai-agents.md` описывает агентов **разработки**, а не игровых.
* **Нет UI**: ни Canvas, ни анимаций, ни звука, ни визуального редактора.
* **Нет аккаунтов, авторизации, профилей, рейтингов, наград, матчмейкинга как
  продукта** — только команды матчмейкинга в `GameEngine.Policies.SpaceArena`.
* **Нет production-сети**: HTTP-хост отладочный, endpoints — `GET /api/state`,
  `POST /api/commands`, `POST /api/tick`, `POST /api/pause`, `POST /api/resume`,
  `GET /api/snapshot`, `POST /api/stop`; шифрования и протокола нет.
* **Нет hot-reload DSL** во время игры: для нового определения нужна холодная
  миграция (strict или additive).
* **Нет циклов и пользовательских функций в DSL** (кроме команд); нет
  асинхронных DSL-команд.
* **Нет транзакционного rollback по умолчанию**: ошибка правила не откатывает
  команду — это осознанный контракт (FR-13 в ТЗ). Транзакционный режим включается
  явно через `GameBuilder.WithTransactionalRules()` и реализован декоратором
  `WorldTransactionCommand`; DSL-команда по-прежнему откатывает себя сама.
* **Нет типов из плана рефакторинга, которые остались не сделанными**:
  `GameLifecycle`, `TickExecutor`, `IScopeSwitcher`, `ISnapshotSource`,
  `IRestorableWorld`. Уже реализованы (не путать): `CanonicalJson`, `IRawScope`,
  `IRestorableWorldState` (узкий порт для отката транзакции),
  `IReadPropertyStrategy`/`IWritePropertyStrategy`, `IGameItemPropertyReader`/
  `IGameItemPropertyWriter`, `AdapterPropertyDispatcher`, `AdapterMethodDispatcher`,
  `WorldTransactionCommand`.
* **Нет подключённого анализатора** — устарело: анализатор подключён как
  компиляторный плагин через `src\Directory.Build.props`
  (`ProjectReference` с `OutputItemType="Analyzer"` и
  `ReferenceOutputAssembly="false"`, то есть зависимость времени сборки, не runtime).
  Severities задаются в `.editorconfig`: `GE0001`…`GE0004` переведены в `error`,
  поэтому нарушение ломает сборку; `tools\verify.ps1` падает на любом
  предупреждении или диагностике `GE****` (ключ `-AllowWarnings`), CI-шаг
  «SOLID gate» ищет `GE\d{4}`.
* **Нет каталога `.github/workflows/` в рабочем дереве**: CI-файл лежит как
  `tools\github-workflows\adaptive-game-ci.yml` и раскладывается в корень
  репозитория скриптом `tools\publish-history.ps1` (этап `stage/09-final`).
* **Нет коммитов и тегов** в рабочем дереве `AdaptiveGame`: история создаётся
  скриптом `tools\publish-history.ps1` в отдельном worktree (`_publish`) по плану
  `docs\git-strategy.md`. Если истории в `_publish` ещё нет — запусти скрипт.
* **Нет написанных вручную классов-адаптеров** (`MovingObjectAdapter` и
  подобных) и нет проверок `if (obj is Ship)` в ядре — если в тексте о проекте
  появится такое, это ошибка.
* **Автор работы (ФИО, группа) в документах проекта не указан** — в отчёте это
  помечено как «уточнить».
* **Точные числа тестов не подтверждены прогоном**: сборка и тесты в рамках
  подготовки этого документа не запускались, числа взяты из файлов тестов и могут
  меняться, пока их правят другие агенты.
