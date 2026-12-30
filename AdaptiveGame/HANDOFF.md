# AdaptiveGame — передача проекта

## Что это

AdaptiveGame — учебный адаптивный игровой движок: поведение игры описывается
DSL-файлом и policy-библиотеками, а не переписыванием ядра под конкретную игру.
Один и тот же вызов `IoC.Resolve<ICommand>("Movement", obj)` должен работать для
корабля, танка и шахматного коня в разных scope.

## Что реализовано

* solution `GameEngine.sln` и 17 проектов: 14 в `src/` (`Abstractions`, `IoC`,
  `Adapters`, `Commands`, `Policies.SpaceArena`, `Policies.Collisions`, `Dsl`, `Runtime`, `Hosting`,
  `Serialization`, `Server`, `Demo`, `Http`, `Analyzers`) и 3 в `tests/` (`GameEngine.Tests`,
  `GameEngine.ArchTests`, `GameEngine.Analyzers.Tests`);
* `GameEngine.Abstractions`: `ICommand`, `IGameItem`/`IMutableGameItem`,
  `GameItem`, `GameWorld`, `IScope` и порт `IRawScope`, `IAdapterFactory`,
  `IPropertyStrategy`, `GameDefinition`, `CommandEnvelope`, `ICommandResolver`;
  ISP-разделение `IGameWorld` на `IGameState`, `IGameObjectStore`,
  `IDestroyedObjectSet`, `IMatchmakingState`, `IRandomState`;
* `GameEngine.IoC`: тонкий фасад над `core.dll`/`scopes.dll` преподавателя,
  `Scope` (композиция собственного словаря, реализует `IScope` и `IRawScope`),
  `GameScopes`, `InSeparateScopeCommand`;
* `GameEngine.Adapters`: `DispatchProxy`-адаптеры, `AdapterPropertyDispatcher` и
  `AdapterMethodDispatcher`, auto/custom property strategies, ключи
  `FullName.Property`, наследование контрактов;
* `GameEngine.Commands`: только обобщённые команды ядра — `SpawnObjectCommand`,
  `DestroyObjectCommand`, `CreateObjectCommand`, macro-композиции
  `MoveCommand`, `ShootCommand`, `TurnCommand`, `InitializeGameCommand`;
* `GameEngine.Policies.SpaceArena`: игровая лексика SpaceArena —
  `SpawnShipCommand`, `SpawnMeteorCommand`, `CallFuelTruckCommand`,
  `DestroyShipCommand` и матчмейкинг;
* `GameEngine.Runtime`: `GameBuilder`, `GameSession`, ограниченная
  `CommandQueue` с idempotency key и окном дедупликации `MaxSize * 4`,
  канонический `CanonicalJson`, `RuleEngine`, метрики, тики, opt-in
  `WorldTransactionCommand`;
* `GameEngine.Dsl`: lexer/parser/validator/compiler/runtime, `check`, `if`,
  выражения, `spawn`, `destroy`, `return`, dotted-имена типов; ссылки на
  `GameEngine.Dsl` из `GameEngine.Runtime` нет;
* `GameEngine.Hosting`: extension `WithCompiledGame` (Runtime + Dsl);
* `GameEngine.Serialization`: JSON snapshot, delta, cold/hot migration,
  `HotMigrationReplica`, `GameHost`;
* `GameEngine.Http`: минимальный Kestrel-хост и `GameHttpRuntime`;
* `GameEngine.Demo`: загрузка `.game`-файлов и два разных scope с одинаковым
  ключом `Movement`;
* `GameEngine.Analyzers`: SOLID-анализатор GE0001–GE0004, подключён к `src/`
  через `src/Directory.Build.props` как analyzer-зависимость времени сборки;
* `GameEngine.Tests`: unit/integration/concurrency/migration/HTTP-тесты;
* примеры игр: `games/starships.game`, `games/tanks.game`, `games/chess.game`;
* документация: `README.md`, `docs/TZ.md`, `docs/dsl.md`,
  `docs/serialization.md`, `docs/ioc.md`, `docs/abstractions.md`,
  `docs/solid-review.md`, `docs/refactoring-plan.md`, `docs/traceability.md`,
  `docs/analyzers.md`, `docs/onboarding.md`, `docs/LAB-REPORT.md`,
  `docs/reviewer-report.md`, `docs/pull-requests.md`, `docs/git-strategy.md` и др.

## Ключевые решения

* Builder не мутирует мир в `Build()`: он собирает `InitializeGameCommand`
  (`MacroCommand`), который выполняется при `Start()`.
* `Movement`, `Shoot`, `Turn` — macro-композиции, а не жёстко зашитые методы.
* Capability регистрируется по строковому ключу в game scope; в ядре нет
  `if (obj is Ship)`.
* DSL-команды откатывают свойства и created/destroyed-состояние при ошибке
  внутри `DslCommand`; общий транзакционный декоратор `WorldTransactionCommand`
  доступен как opt-in (`GameBuilder.WithTransactionalRules()`) для команд и
  правил.
* Snapshot не сериализует делегаты: scope сохраняется как descriptors,
  объекты — как `GameItemRef`/snapshot-записи.
* `InSeparateScopeCommand` восстанавливает предыдущий scope в `finally`.
* Очередь ограничена, отклоняет дубликаты по idempotency key; окно дедупликации
  ограничено `MaxSize * 4` ключей с FIFO-вытеснением, поэтому очень старая
  команда может быть принята повторно.
* Ошибка `IGameRule` не откатывает уже выполненную команду, tick не растёт;
  это осознанная семантика и она зафиксирована тестом-якорем
  `RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick`.

## Проверки

Выполнено 2026-12-31:

```powershell
dotnet build AdaptiveGame\GameEngine.sln
# 0 warnings, 0 errors

dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --no-build
# 340 пройдено, 0 пропущено

dotnet test AdaptiveGame\tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj --no-build
# 29 пройдено, 0 пропущено

dotnet test AdaptiveGame\tests\GameEngine.Analyzers.Tests\GameEngine.Analyzers.Tests.csproj --no-build
# 27 пройдено, 0 пропущено

dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj --no-build
# demo показывает разные Movement для ship и tank в разных scope
```

Итого 396 тестов. Полный прогон, включая demo по всем `games/*.game` и HTTP
smoke, выполняет `AdaptiveGame\tools\verify.ps1`.

## Известные ограничения и риски

Подробности — в `docs/solid-review.md` (раздел «Статус после рефакторинга») и
`docs/refactoring-plan.md`. Что осталось:

* `GameSession` по-прежнему совмещает lifecycle, tick, правила и метрики — не
  разрезан на `GameLifecycle`/`TickExecutor` (находка №8);
* порты `ISnapshotSource`/`IRestorableWorld` не введены: сериализация
  по-прежнему принимает `GameSession`/`GameWorld` (находка №9);
* `DslCommand` сохраняет собственный снимок/откат; декоратор
  `WorldTransactionCommand` существует, но DSL на него не переведён
  (находка №12, частично);
* `Build()` меняет thread-local scope (№13); два поведения `Resolve` (№14);
  нет `IScopeSwitcher` (№15); `InMemoryGameEventSink` без явной синхронизации
  (№18); декоративные DSL-интерфейсы (№21); расхождение имён scope-ключей в
  документации (№22);
* окно дедупликации `CommandQueue` ограничено `MaxSize * 4` ключей, поэтому
  очень старая команда может быть принята повторно — осознанный контракт;
* транзакционный режим не откатывает метрики, опубликованные события и внешние
  side effects;
* Git-коммиты не создавались: `docs/git-strategy.md` — только план.

## Как запускать

```powershell
dotnet build AdaptiveGame\GameEngine.sln
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj
```

HTTP:

```powershell
dotnet run --project AdaptiveGame\src\GameEngine.Http\GameEngine.Http.csproj -- --file C:\stud\5 sem\OOAIP\AdaptiveGame\games\starships.game --urls http://127.0.0.1:5099
```



