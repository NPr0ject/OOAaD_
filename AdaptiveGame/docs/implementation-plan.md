# План реализации: Builder → MacroCommand

**Статус:** рабочий план реализации  
**Основа:** `TZ.md`, `dsl.md`, `Event Storming.canvas`, IoC преподавателя  
**Цель:** инициализировать игру через Builder, который собирает
`MacroCommand`, а игровые действия описывать композицией команд.

---

## 1. Ключевая идея

Builder не заменяет команды. Builder — это **сборщик макрокоманды инициализации**.

```text
GameBuilder
  ├─ WithTeam(...)
  ├─ WithObjectType(...)
  ├─ WithCapability("Movement", ...)
  ├─ WithInitialObject(...)
  └─ Build()
        ├─ GameDefinition
        ├─ GameWorld / GameSession
        └─ InitializationCommand  = MacroCommand([
               RegisterCapabilityCommand,
               RegisterCommandCommand,
               CreateObjectCommand,
               StartGameCommand,
               ShowStartCommand
           ])
```

`GameSession.Start()` выполняет `InitializationCommand` в game scope.

Игровые действия тоже собираются как макрокоманды:

```text
Move  = CheckFuel + MoveForward + SpendFuel
Shoot = CheckAmmo + SpawnProjectile + SpendAmmo
Turn  = CheckAngularVelocity + Rotate
```

Это даёт OCP: новая игра добавляет новые команды/капабилити, а не правит
`if (obj is Ship)` в ядре.

---

## 2. Проекты

Обновлено 2026-11-28: всего 15 проектов (12 в `src`, 3 в `tests`).

```text
GameEngine.Abstractions        контракты, GameItem, GameWorld, определения, IRawScope
GameEngine.IoC                 адаптер над core.dll/scopes.dll преподавателя
GameEngine.Adapters            DispatchProxy + property strategies + dispatch-кэш
GameEngine.Commands            обобщённые команды ядра и MacroCommand
GameEngine.Policies.SpaceArena игровая лексика SpaceArena (спавн, матчмейкинг)
GameEngine.Runtime             GameSession, CommandQueue, TickLoop, Builder, метрики
GameEngine.Dsl                 lexer/parser/validator/compiler/runtime
GameEngine.Hosting             extension WithCompiledGame (Runtime + Dsl)
GameEngine.Serialization       snapshot/delta/migration
GameEngine.Demo                CLI-пример: корабли, танки, конь
GameEngine.Http                минимальный Kestrel-хост над GameHost
GameEngine.Analyzers           Roslyn-правила GE0001…GE0004 (analyzer, build-time)
GameEngine.Tests               xUnit: AC-01…AC-11 + команды + HTTP facade (106)
GameEngine.ArchTests           архитектурные тесты (29)
GameEngine.Analyzers.Tests     тесты правил анализатора (27)
```

Зависимости:

```text
Abstractions ◄── IoC
Abstractions ◄── Adapters
Abstractions ◄── Commands
Abstractions ◄── Runtime ◄── Commands, IoC, Adapters
Policies.SpaceArena ◄── Abstractions, Commands
Hosting ◄── Runtime, Dsl
Serialization ◄── Runtime
Demo ◄── всё
Http ◄── Adapters, Dsl, Runtime, Hosting, Serialization
Tests ◄── всё
```

Runtime больше не ссылается на `Dsl`; связка живёт в `GameEngine.Hosting`.

---

## 3. Builder API

```csharp
var result = new GameBuilder("starships")
    .WithTeam("red")
    .WithTeam("blue")
    .WithObjectType("ship", type => type
        .Property("Position", new Vector2(0, 0))
        .Property("Velocity", new Vector2(1, 0))
        .Property("Fuel", 100)
        .Property("MaxFuel", 100)
        .Property("Health", 3))
    .WithCapability("Movement", ctx => new MacroCommand(new ICommand[]
    {
        new CheckFuelCommand(ctx.World, ctx.Item),
        new MoveForwardCommand(ctx.Adapters, ctx.Item),
        new SpendFuelCommand(ctx.Adapters, ctx.Item, 1)
    }))
    .WithCapability("Shoot", ctx => new MacroCommand(...))
    .WithInitialObject("ship-1", "ship", new Dictionary<string, object?>
    {
        ["Team"] = "red"
    })
    .WithInitializationStep(ctx => new StartGameCommand(ctx.World))
    .Build();

await result.Session.StartAsync();
```

`Build()` не выполняет побочные эффекты. Он возвращает `GameBuildResult`, внутри
которого лежит `MacroCommand` инициализации. `StartAsync()` выполняет её в
`InSeparateScopeCommand`.

---

## 4. Каталог команд

### 4.1. Инфраструктурные

| Команда | Ответственность |
|---|---|
| `MacroCommand` | последовательное выполнение набора команд |
| `InSeparateScopeCommand` | выполнить команду в scope и восстановить старый scope |
| `RegisterCapabilityCommand` | зарегистрировать `"Movement"`/`"Shoot"`/`"Turn"` в scope |
| `CreateObjectCommand` | создать `GameItem` по описанию и добавить в мир |
| `NotifyCommand` | опубликовать событие в `IGameEventSink` |
| `RejectActionCommand` | зафиксировать отказ в действии |
| `TickCommand` | выполнить один тик мира |

### 4.2. Инициализация и матч

Обновлено 2026-11-28: инициализация и завершение игры — в
`GameEngine.Commands`; матчмейкинг SpaceArena — в
`GameEngine.Policies.SpaceArena`.

| Команда | Где | Ответственность |
|---|---|---|
| `InitializeGameCommand` | `GameEngine.Commands` | макрокоманда инициализации из Builder |
| `StartGameCommand` | `GameEngine.Commands` | проверить состав, перевести игру в `Running` |
| `ShowStartCommand` | `GameEngine.Commands` | уведомить клиента о старте |
| `EndGameCommand` | `GameEngine.Commands` | завершить игру и зафиксировать победителя |
| `SelectModeCommand` | `GameEngine.Policies.SpaceArena` | выбрать режим игры |
| `StartMatchmakingCommand` | `GameEngine.Policies.SpaceArena` | запустить подбор |
| `DistributeTeamsCommand` | `GameEngine.Policies.SpaceArena` | распределить игроков по командам |
| `StartLobbyCommand` | `GameEngine.Policies.SpaceArena` | открыть лобби / начать матч |

### 4.3. Движение и поворот

| Команда | Ответственность |
|---|---|
| `CheckFuelCommand` | проверить топливо |
| `MoveForwardCommand` | `Position += Velocity` через `IMovingObject` |
| `SpendFuelCommand` | уменьшить топливо |
| `RefillFuelCommand` | восстановить топливо до максимума |
| `CheckPositionCommand` | проверить границы/проходимость |
| `RotateCommand` | `Angle += AngularVelocity` |
| `MoveCommand` | macro: `CheckFuel + MoveForward + SpendFuel` |
| `TurnCommand` | macro: `CheckAngularVelocity + Rotate` |
| `IntentMoveForwardCommand` | resolve `"Movement"` и выполнить |
| `IntentTurnCommand` | resolve `"Turn"` и выполнить |

### 4.4. Стрельба и объекты

Каталог обновлён 2026-11-28: в `GameEngine.Commands` остались только
обобщённые команды ядра, а конкретная игра переехала в
`GameEngine.Policies.SpaceArena`.

| Команда | Где | Ответственность |
|---|---|---|
| `CheckAmmoCommand` | `GameEngine.Commands` | проверить боезапас |
| `SpendAmmoCommand` | `GameEngine.Commands` | уменьшить боезапас |
| `ShootCommand` | `GameEngine.Commands` | macro: `CheckAmmo + SpawnObject + SpendAmmo` |
| `IntentShootCommand` | `GameEngine.Commands` | resolve `"Shoot"` и выполнить |
| `SpawnObjectCommand` | `GameEngine.Commands` | обобщённый спавн: мир, фабрика объекта, sink, имя события, фабрика текста сообщения |
| `DestroyObjectCommand` | `GameEngine.Commands` | обобщённое уничтожение: macro `MarkDestroyed` + `CheckWinCondition` |
| `MarkDestroyedCommand` | `GameEngine.Commands` | пометить объект destroyed |
| `CheckWinConditionCommand` | `GameEngine.Commands` | проверить, осталась ли одна команда |
| `EndGameCommand` | `GameEngine.Commands` | завершить игру и зафиксировать победителя |
| `SpawnShipCommand` | `GameEngine.Policies.SpaceArena` | создать корабль |
| `SpawnMeteorCommand` | `GameEngine.Policies.SpaceArena` | создать метеорит со скоростью/направлением |
| `CallFuelTruckCommand` | `GameEngine.Policies.SpaceArena` | вызвать топливозаправщик |
| `DestroyShipCommand` | `GameEngine.Policies.SpaceArena` | вывести корабль из строя |
| матчмейкинг (`SelectModeCommand`, `StartMatchmakingCommand`, `DistributeTeamsCommand`, `StartLobbyCommand`) | `GameEngine.Policies.SpaceArena` | игровой матчмейкинг SpaceArena |

---

## 5. Runtime

```text
GameSession
  ├─ GameDefinition
  ├─ GameWorld
  ├─ IScope
  ├─ CommandQueue
  ├─ IGameEventSink
  ├─ StartAsync()  → InSeparateScopeCommand(scope, InitializationCommand)
  ├─ TickAsync()   → dequeue → resolve → execute → rules → tick++
  └─ Enqueue(...)
```

`CommandQueue`:

* монотонный `Sequence`;
* `IdempotencyKey`;
* `MaxQueueSize`;
* отказ при переполнении;
* дедупликация уже выполненных ключей.

`CommandEnvelope`:

```csharp
public sealed record CommandEnvelope(
    long Sequence,
    string ScopeId,
    string CommandKey,
    IReadOnlyDictionary<string, object?> Arguments,
    string IdempotencyKey);
```

---

## 6. IoC преподавателя

Используем `core.dll` и `scopes.dll` как есть.

```csharp
new App.Scopes.InitCommand().Execute();

App.Ioc.Resolve<App.ICommand>(
    "IoC.Register",
    "Movement",
    (Func<object[], object>)(args => new MoveCommand(...))
).Execute();
```

Поверх — фасад `GameIoC` и `GameScopes`:

* `GameIoC.Register/Resolve`;
* `GameScopes.Current/CurrentSet/New/Enter`;
* `Scope : Dictionary<string, Func<object[], object>>, IScope`;
* `InSeparateScopeCommand` восстанавливает scope в `finally`;
* текущий scope — `ThreadLocal` из IoC преподавателя.

Не писать свой контейнер.

---

## 7. Этапы

| Этап | Результат | Статус |
|---|---|---|
| P0 | Solution, проекты, IoC DLL, план | готово |
| P1 | Abstractions: `ICommand`, `IGameItem`, `Vector2`, `GameWorld`, definitions | готово |
| P2 | IoC-фасад, scopes, `InSeparateScopeCommand`, тесты | готово |
| P3 | Adapters: DispatchProxy, auto/custom strategies, full-name keys | готово |
| P4 | Commands: обобщённые команды ядра из каталога + MacroCommand (игровая лексика — в `Policies.SpaceArena`) | готово |
| P5 | Builder + `InitializationCommand` | готово |
| P6 | Runtime: session, queue, tick, rules | готово: `RuleEngine` применяет `IGameRule` после команды и до tick |
| P7 | Demo + тесты команд/AC | готово |
| P8 | DSL parser/compiler | готово: lexer, parser, validator, compiler, DSL runtime, `initial`, загрузка `*.game` |
| P9 | Snapshot/delta/migration | готово: JSON snapshot, RNG, delta, cold/hot migration, sequence/idempotency |
| P10 | Lifecycle, hot replica, metrics, нагрузка | готово: `GameHost`, `HotMigrationReplica`, `GameMetricsRegistry`, параллельные игры |
| P11 | Optional: DSL spawn/destroy/return, dotted names, HTTP | готово: runtime-spawn/destroy/return с rollback, qualified names, `GameHttpRuntime` + Kestrel |

---

## 8. Definition of Done для этого этапа

- [x] `GameBuilder` собирает `MacroCommand` инициализации.
- [x] `Move`, `Shoot`, `Turn` — макрокоманды, а не монолитные методы.
- [x] Все команды из Event Storming имеют класс или явную композицию.
- [x] `IoC.Resolve<ICommand>("Movement", obj)` работает в двух scope.
- [x] `InSeparateScopeCommand` восстанавливает scope.
- [x] `RuleEngine` применяет правила после команды, до инкремента tick.
- [x] Адаптер генерируется через `DispatchProxy`; методы поддерживают зарегистрированные handlers.
- [x] DSL-файл компилируется в `GameDefinition` + capability-фабрики.
- [x] Один бинарник загружает разные `*.game`; `initial` создаёт объекты без C#-кода.
- [x] Snapshot проходит JSON round-trip и восстанавливает объекты, очередь, sequence и RNG.
- [x] Cold/hot migration проверяют `GameDefinitionHash`; additive cold migration включается явно.
- [x] Hot replica идемпотентно применяет delta, обнаруживает gap и запрашивает snapshot.
- [x] Pause/Resume/Stop/Start/Snapshot реализованы через `GameHost`; `Stop` не теряет state.
- [x] Метрики сессий и реестр активных игр; есть тест параллельных игр.
- [x] `dotnet build` и `dotnet test` зелёные (обновлено 2026-11-28: 0 warnings,
  0 errors; 162 теста — 106 + 29 + 27, ранее в этом пункте было устаревшее
  «76 тестов»).
- [x] Demo запускает корабль и танк без правок ядра, а также читает `.game`-файлы.

Обновлено 2026-11-28: перечисленные ниже расширения реализованы, а не отложены —
`spawn`/`destroy`/`return` в DSL (раздел 7.3 в [dsl.md](dsl.md)), dotted-имена
типов, HTTP-хост поверх `GameSession`/`GameHost`. Полная статическая типизация
выражений не сделана.
