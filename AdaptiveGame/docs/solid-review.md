# SOLID-ревью AdaptiveGame

Дата проверки: 19.11.2026.

## Статус после рефакторинга (2026-11-29)

Ревью ниже сохранено как история. Нумерация находок — как в разделе
«4. Оставшиеся SOLID-находки». Статус на 2026-11-29:

| № | Находка | Статус | Чем закрыто | Где подтверждение |
|---|---|---|---|---|
| 1 | `Scope` наследует `Dictionary` и требует конкретный тип | закрыто | `Scope` хранит собственный словарь регистраций и реализует `IScope, IRawScope`; в `GameEngine.Abstractions` добавлен порт `IRawScope { object Raw { get; } }`; downcast `scope as Scope` убран, `GameIoC.RegisterInScope` и `GameScopes.CurrentSetCore` принимают `IScope` с требованием `IRawScope`, `GameScopes.Root/Current/New/Enter` возвращают `IScope` | `src/GameEngine.IoC/Scope.cs`, `GameIoC.cs`, `GameScopes.cs`; порт `IRawScope` в `src/GameEngine.Abstractions`; архитектурные тесты `GameEngine.ArchTests` (29) |
| 2 | `GameEngine.Commands` смешивает общие и конкретные игровые команды | закрыто | В ядре остались только обобщённые команды (`SpawnObjectCommand`, `DestroyObjectCommand`, `CreateObjectCommand`, `ShootCommand`, `MoveCommand`, `TurnCommand`, fuel/position/macro-команды жизненного цикла); `SpawnShipCommand`, `SpawnMeteorCommand`, `CallFuelTruckCommand`, `DestroyShipCommand` и матчмейкинг перенесены в новый проект `GameEngine.Policies.SpaceArena` | `src/GameEngine.Commands`, `src/GameEngine.Policies.SpaceArena`; правила анализатора GE0001 (`docs/analyzers.md`) |
| 3 | Runtime зависит от DSL через `GameBuilderDslExtensions` | закрыто | extension `WithCompiledGame` переехал в новый проект `GameEngine.Hosting` (ссылается на Runtime и Dsl); `GameEngine.Runtime` больше не ссылается на `GameEngine.Dsl` | `src/GameEngine.Hosting`, `GameEngine.Runtime.csproj`; правило GE0002; `GameEngine.ArchTests` |
| 4 | Некaнонический idempotency key | закрыто | Внутренний `CanonicalJson` в `GameEngine.Runtime` действительно каноничен: словари (`IDictionary`, включая необобщённый, и `Dictionary<string,T>`) разбираются до ветки `IEnumerable`, ключи сортируются `StringComparer.Ordinal`, все числа, даты и `Guid` форматируются через `CultureInfo.InvariantCulture`; различие `int`/`double`/`float`/`decimal` сохранено; ключ по-прежнему `SHA256(scopeId｜commandKey｜canonicalJson)` и не зависит ни от порядка ключей, ни от текущей культуры | `src/GameEngine.Runtime/CanonicalJson.cs`, `CommandQueue.cs`; тесты `GameEngine.Tests` (122) |
| 5 | Определение missing dependency по тексту исключения | закрыто | Подстрочный поиск удалён; перед разрешением выполняется структурная проверка наличия ключа по цепочке scope, поэтому прикладное исключение из тела фабрики больше не маскируется (у контейнера преподавателя нет собственного типа исключения «ключ не найден») | `src/GameEngine.IoC/GameIoC.cs`; тесты `GameEngine.Tests` |
| 6 | Фабрики выполняются под глобальным read-lock | закрыто | Под локом — только поиск регистрации, вызов фабрики вынесен за лок; путь совместимости больше не удерживает глобальный лок при вызове чужого контейнера (`InvokeForeignContainer` со счётчиком глубины разрешения); `Register`/`RegisterInScope` из тела фабрики дают понятный `InvalidOperationException` (раньше — `LockRecursionException`) | `src/GameEngine.IoC/GameIoC.cs`; тест `IoCAndScopeTests.Compatibility_path_resolves_without_lock_recursion_when_factory_registers` |
| 7 | Ошибка `IGameRule` не откатывает команду | закрыто | Семантика зафиксирована как явный контракт: FR-13 в `docs/TZ.md`, README, HANDOFF; дополнительно доступен opt-in транзакционный режим `GameBuilder.WithTransactionalRules()` (декоратор `WorldTransactionCommand`) | `docs/TZ.md` FR-13; тест-якорь `RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick` |
| 8 | `GameSession` — слишком широкая ответственность (SRP) | осталось | Не разрезан на `GameLifecycle`/`TickExecutor`: `GameSession` по-прежнему совмещает lifecycle, tick, правила и метрики | `src/GameEngine.Runtime/GameSession.cs` |
| 9 | Сериализация знает конкретные `GameSession`/`GameWorld` (DIP) | частично | На пути транзакции downcast `world is GameWorld` убран: в `GameEngine.Abstractions` добавлен узкий порт `IRestorableWorldState` (1 член, без типов сериализации), `GameWorld` его реализует, `WorldTransactionCommand` зависит от порта. Порты сериализации `ISnapshotSource`/`IRestorableWorld` по-прежнему не введены: сериализация принимает `GameSession`/`GameWorld` | `src/GameEngine.Abstractions`, `src/GameEngine.Runtime/WorldTransactionCommand.cs`; `src/GameEngine.Serialization` |
| 10 | `IGameWorld` слишком широкий (ISP) | закрыто | `IGameWorld` разделён на `IGameState`, `IGameObjectStore`, `IDestroyedObjectSet`, `IMatchmakingState`, `IRandomState` и остался агрегатом-наследником; `GameRuleContext` отдаёт узкие виды `State`/`Objects`/`Destroyed`/`Matchmaking`/`RandomState`, `GameCommandContext` держит `ObjectStore`/`DestroyedObjects`/`RandomState`. Архитектурный ISP-тест стал содержательным: счёт членов учитывает унаследованные, узкие порты ≤8 членов, `IGameWorld` обязан не иметь собственных объявленных членов и наследовать ровно документированные 5 портов, добавлен self-check на синтетическом интерфейсе из 9 членов (пустой белый список и два вырожденных теста удалены) | `src/GameEngine.Abstractions`; `GameEngine.ArchTests` |
| 11 | `IPropertyStrategy` объединяет read и write (ISP) | закрыто | Разделён на `IReadPropertyStrategy` (`CanWrite`, `Read`) и `IWritePropertyStrategy` (`Write`); `IPropertyStrategy` — агрегат; добавлены порты `IGameItemPropertyReader`/`IGameItemPropertyWriter` | `src/GameEngine.Abstractions`, `src/GameEngine.Adapters`; `GameEngine.ArchTests` |
| 12 | `DslCommand` совмещает исполнение и rollback (SRP) | частично | Декоратор `WorldTransactionCommand` в `GameEngine.Runtime` реализован (снимок мира и очередей + откат при исключении) и включается через `GameBuilder.WithTransactionalRules()`, но DSL на него не переведён: `DslCommand` сохраняет собственный снимок/откат | `src/GameEngine.Runtime/WorldTransactionCommand.cs`, `DslCommand`; `docs/dsl.md` |
| 13 | `GameBuilder.Build()` меняет thread-local scope | осталось | `Build()` по-прежнему создаёт game scope через `GameScopes.New`, который берёт `Current`; явная фабрика scope не введена | `src/GameEngine.Runtime`, `src/GameEngine.IoC/GameScopes.cs` |
| 14 | Два разных поведения `Resolve` | осталось | `GameIoC.Resolve` и `Scope.Resolve` по-прежнему по-разному оборачивают отсутствующий ключ; общий путь не сделан | `src/GameEngine.IoC/GameIoC.cs`, `Scope.cs` |
| 15 | Статический `GameScopes` в runtime | осталось | Узкий порт `IScopeSwitcher` не введён; `GameSession` и `InSeparateScopeCommand` используют статический `GameScopes` | `src/GameEngine.Runtime` |
| 16 | `GameItemAdapterProxy` ищет `MethodInfo` и совмещает dispatch | закрыто | `GameItemAdapterProxy` только маршрутизирует; появились `AdapterPropertyDispatcher` и `AdapterMethodDispatcher` с кэшем `MethodInfo` в `ConcurrentDictionary<(Type, MethodInfo), MethodInfo>` | `src/GameEngine.Adapters` |
| 17 | `GameSession.Stop` не удаляет сессию из `GameMetricsRegistry` | закрыто | `GameSession.Stop` снимает сессию с учёта, поэтому остановленные игры исчезают из `Snapshot()`/`Find()` | `src/GameEngine.Runtime/GameMetricsRegistry.cs`; тесты `GameEngine.Tests` |
| 18 | `InMemoryGameEventSink` не потокобезопасен | осталось | Явная синхронизация не добавлена | `src/GameEngine.Runtime`/`GameEngine.Serialization` |
| 19 | `CommandQueue._knownKeys` растёт без ограничения | закрыто | Окно дедупликации ограничено `MaxSize * 4` ключей с FIFO-вытеснением; очень старая команда может быть принята повторно — это осознанный контракт, описанный в XML-doc `CommandQueue` | `src/GameEngine.Runtime/CommandQueue.cs`; тесты `GameEngine.Tests` |
| 20 | `ScopeRegistrationSnapshot.Kind` всегда `"capability"` | закрыто | `Kind` равен `"root"` для root scope и `"capability"` для игровых | `GameEngine.Serialization`/`GameEngine.IoC`; тесты `GameEngine.Tests` |
| 21 | DSL-интерфейсы декоративны | осталось | Ограничение по-прежнему не описано явно как контракт | `docs/dsl.md` |
| 22 | Расхождение имён scope-ключей в документации | осталось | Единое имя не закреплено | `docs/ioc.md`, `docs/abstractions.md` |
| — | Находки независимого ревьюера ([docs/reviewer-report.md](reviewer-report.md), №1–№4) | закрыто | 1) Аргументы команды связываются по объявленному порядку параметров, а не по порядку ключей словаря: `CapabilityDefinition.ParameterNames` + `ICapabilityParameterDeclaration` (`GameEngine.Abstractions/CapabilityCommandFactory.cs`), `DslCapabilityFactory` (`GameEngine.Dsl`), `CommandEnvelope.ToArguments(IReadOnlyList<string>?)`, `DslRuntime.BindParameters` (`null` = «не передан» → `DefaultValue`); порядок ключей JSON больше не влияет на результат. 2) `CanonicalJson` каноничен (см. №4). 3) SOLID-правила `GE0001`…`GE0004` переведены в `severity = error`: нарушение ломает сборку, `tools\verify.ps1` падает на предупреждениях и диагностиках `GE****` (ключ `-AllowWarnings`), CI-шаг «SOLID gate» ищет `GE\d{4}`. 4) Вырожденные arch-тесты заменены содержательным ISP-тестом (см. №10) | `src/GameEngine.Abstractions`, `src/GameEngine.Dsl`, `src/GameEngine.Runtime`; `.editorconfig`; `tools\verify.ps1`; `GameEngine.ArchTests` |

Итоговые проверки на 2026-11-29: `dotnet build AdaptiveGame\GameEngine.sln` —
**0 warnings, 0 errors**; тесты — **122** (`GameEngine.Tests`) + **29**
(`GameEngine.ArchTests`) + **27** (`GameEngine.Analyzers.Tests`) = **178**, все
зелёные, 0 пропущено; `pwsh -File AdaptiveGame\tools\verify.ps1` — «Все проверки
пройдены: 9» несколько прогонов подряд. SOLID-анализатор GE0001–GE0004 подключён
к `src/` из `src/Directory.Build.props` как анализатор времени сборки, а его
правила настроены в `.editorconfig` как `error`.

## Исходное ревью (19.11.2026)

Проверены:

* лекция `Лекция 06.11.26.md` (полиморфизм: параметрический, ad-hoc,
  подтиповый, `IoC.Resolve<ICommand>`);
* практика `ПЗ 06.11.2026.md` (Builder, `MatrixReader`, macro-команды,
  адаптер/IoC);
* все проекты `AdaptiveGame/src` и тесты `AdaptiveGame/tests`;
* зависимости между `.csproj`, а не только отдельные классы;
* сборка, тесты и demo-сценарий.

## Краткая суммация

Каркас в целом соответствует SOLID и практике 06.11.2026: Builder собирает
`InitializeGameCommand : MacroCommand`, capability выбирается по строковому ключу
из scope, адаптеры генерируются по интерфейсам, а в ядре нет `if (obj is Ship)`.

В этом проходе исправлены 8 конкретных нарушений/рисков и добавлены 5 тестов.
Главные оставшиеся проблемы — инфраструктурные: `Scope` наследует `Dictionary`,
`GameEngine.Commands` смешивает общие и конкретные игровые команды, Runtime
зависит от DSL, а ошибки IoC/очереди/правил имеют несколько хрупких мест.

Проверки после изменений:

* `dotnet build AdaptiveGame\GameEngine.sln` — 0 warnings, 0 errors;
* `dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --no-build` —
  81 тест, все зелёные;
* demo запускается и показывает один и тот же `Movement` для ship и tank в
  разных scope.

## 1. Соответствие лекции и практике 06.11.2026

| Тема из заметок | Где это в AdaptiveGame | Вердикт |
|---|---|---|
| Параметрический полиморфизм | `IAdapterFactory.Create<T>`, `GameItem.GetProperty<T>`, generic-порты | Используется по назначению |
| Ad-hoc полиморфизм / перегрузки | `GameIoC.Resolve<T>(key, args)`, фабрики capability, стратегии свойств | Есть, но не является заменой подтиповому полиморфизму |
| Подтиповый полиморфизм | `ICommand`, `IGameRule`, `IPropertyStrategy`, `IGameItem`/`IMutableGameItem` | Есть |
| Builder | `GameBuilder`, `ObjectTypeBuilder` | Есть, но это fluent-конфигуратор, а не точная копия `MatrixReader` |
| Builder → macro | `GameBuilder.Build()` возвращает `InitializeGameCommand : MacroCommand` | Совпадает с идеей практики |
| Macro-композиции | `MoveCommand`, `ShootCommand`, `TurnCommand` | Есть |
| IoC + scope + thread-local | `GameIoC`, `GameScopes`, `Scope`, `InSeparateScopeCommand` | Есть, но `Scope` слишком сильно привязан к конкретному контейнеру |
| Адаптеры по интерфейсу | `DispatchProxyAdapterFactory`, `GameItemAdapterProxy`, `PropertyKey` | Есть |
| Один вызов `Resolve<ICommand>("Movement", obj)` для разных игр | `GameBuilder` регистрирует capability в game scope; тесты ship/tank/knight | Подтверждено тестами |

Важное уточнение по практике: `MatrixReader` — это builder-получатель событий
(`BeginRow`/`Cell`), который отделяет разбор потока от построения результата.
`GameBuilder` — fluent-конфигуратор, а роль macro-получателя выполняет
`InitializeGameCommand`. Это разные формы одного паттерна; для текущего DSL,
который сначала строит AST, fluent-форма удобнее. Если преподаватель ждёт именно
`MatrixReader`-подобный интерфейс, его можно добавить отдельно для потокового
разбора матриц/DSL, не ломая текущий Builder.

## 2. Что исправлено в этом проходе

| # | Принцип | Было | Стало |
|---|---|---|---|
| 1 | LSP | `MacroCommand` заворачивал `CommandRejectedException` в `InvalidOperationException`, из-за чего `GameSession` публиковал `CommandFailed` вместо `ActionRejected` | Rejection пробрасывается без обёртки; macro сохраняет наблюдаемый контракт `ICommand` |
| 2 | DIP | `IntentMoveForwardCommand`/`IntentShootCommand`/`IntentTurnCommand` зависели от статического `GameIoC` | Введён `ICommandResolver`; intent-команды получают его из `GameCommandContext` |
| 3 | DIP | `GameEngine.Commands` ссылался на `GameEngine.IoC` и `GameEngine.Adapters` | `GameEngine.Commands` зависит только от `GameEngine.Abstractions`; неиспользуемые ссылки удалены |
| 4 | DIP/ISP | `GameSnapshotFactory` делал downcast scope к `IEnumerable<KeyValuePair<string, Func<...>>>` | В `IScope` добавлен `RegistrationKeys`; snapshot не зависит от того, что scope — словарь |
| 5 | LSP/DIP | `AutoPropertyStrategy` и rollback в DSL требовали конкретный `GameItem` | Введён `IMutableGameItem`; адаптеры и DSL работают с портом, а не с классом |
| 6 | LSP/ISP | `ReadOnlyPropertyStrategy` реализовывал `Write` броском исключения, хотя интерфейс не сообщал о read-only | В `IPropertyStrategy` добавлен `CanWrite`; accessor корректно отказывает в записи |
| 7 | DIP | `GameSession.Tick` резолвил команду через статический `GameIoC` | Резолв идёт через уже внедрённый `IScope` (`Scope.Resolve`) |
| 8 | Robustness | `GameCommandContext` принимал `null` зависимости | Добавлены проверки в конструкторе |

Добавленные тесты:

* `Macro_preserves_command_rejected_exception`;
* `Session_publishes_action_rejected_for_macro_rejection`;
* `Auto_strategy_writes_to_custom_mutable_item_without_concrete_GameItem`;
* `Read_only_strategy_rejects_write_with_clear_error`;
* `Snapshot_scope_registrations_are_descriptors_without_delegates`.

## 3. Подтверждённые сильные места

* Нет `if (obj is Ship)` / `obj is Tank` в `Abstractions`, `Runtime`, `Dsl`,
  `Adapters`, `IoC`, `Serialization`. В `Commands` есть конкретные `Ship`/
  `Meteor`-команды, см. риск ниже.
* Builder не мутирует мир в `Build()`; изменения состояния выполняет
  `InitializeGameCommand` при `Start()`.
* Capability ищется по ключу и типу объекта, а не по CLR-типу.
* `InSeparateScopeCommand` восстанавливает предыдущий scope в `finally`.
* Snapshot не сериализует делегаты: registrations сохраняются как descriptors.
* Очередь ограничена, отклоняет дубликаты, sequence монотонен для принятых команд.
* Детерминированный RNG входит в snapshot.
* `GameEngine.Commands` теперь не тянет инфраструктуру IoC/Adapters.

## 4. Оставшиеся SOLID-находки

### High

1. **`Scope` наследует `Dictionary` и требует конкретный тип**

   Файлы: `src/GameEngine.IoC/Scope.cs`, `GameIoC.cs`, `GameScopes.cs`.

   `IScope` нельзя заменить другой реализацией: `GameIoC.RegisterInScope` и
   `GameScopes.CurrentSetCore` делают `scope as Scope`. Это нарушение LSP/ISP.
   Причина — `DependencyResolver` преподавателя ожидает словарь.

   Рекомендация: композиция (`Scope` хранит словарь) и отдельный адаптер для
   `DependencyResolver`; либо оставить наследование, но убрать публичные
   `Add`/индексатор и все downcast за фабрику.

2. **`GameEngine.Commands` смешивает общие и конкретные игровые команды**

   Файлы: `src/GameEngine.Commands/CombatCommands.cs` и др.

   `StartGameCommand`, `TickCommand`, `RejectActionCommand` — общие. Но
   `SpawnShipCommand`, `SpawnMeteorCommand`, `CallFuelTruckCommand`,
   `DestroyShipCommand` — конкретная игра. `Runtime` ссылается на весь проект,
   поэтому конкретная игра попадает в зависимость ядра. Это риск для NFR-01.

   Рекомендация: разделить на `GameEngine.Commands` (общие команды) и
   `GameEngine.Policies.SpaceArena`/`GameEngine.Examples` (ship/meteor/fuel
   truck), либо перенести конкретные команды в Demo/Tests.

3. **Runtime зависит от DSL через `GameBuilderDslExtensions`**

   Файл: `src/GameEngine.Runtime/GameBuilderDslExtensions.cs`.

   `GameEngine.Runtime.csproj` ссылается на `GameEngine.Dsl` только ради
   extension-метода. Это DIP/OCP-риск: ядро runtime знает о конкретном языке.

   Рекомендация: вынести extension в отдельный проект интеграции
   (`GameEngine.Dsl.Hosting`/`GameEngine.Hosting`), который ссылается и на
   Runtime, и на Dsl. Runtime оставить зависимым только от Abstractions,
   Commands, IoC, Adapters.

4. **Некaнонический idempotency key**

   Файл: `src/GameEngine.Runtime/CommandQueue.cs`, `ComputeIdempotencyKey`.

   `JsonSerializer.Serialize(arguments)` зависит от порядка ключей и формы
   объектов. Два логически одинаковых запроса могут получить разные ключи.

   Рекомендация: каноническая сортировка ключей рекурсивно + стабильное
   представление ссылок на объекты (`objectId`).

5. **Определение missing dependency по тексту исключения**

   Файл: `src/GameEngine.IoC/GameIoC.cs`, `IsMissingDependency`.

   Поиск `"not found"`, `"not registered"`, `"no a parent scope"` зависит от
   версии/локали `core.dll` и может скрыть прикладную ошибку.

   Рекомендация: проверять конкретные типы исключений адаптера или заранее
   проверять наличие ключа по цепочке scope.

6. **Фабрики выполняются под глобальным read-lock**

   Файл: `src/GameEngine.IoC/GameIoC.cs`, `Resolve`.

   Пользовательская фабрика вызывается, пока удерживается `ReaderWriterLockSlim`.
   Если фабрика вызовет `Register`, возможен `LockRecursionException`/блокировка.

   Рекомендация: не вызывать фабрики под глобальным локом либо явно запретить
   `Register` во время `Resolve` с понятной ошибкой.

7. **Ошибка `IGameRule` не откатывает команду**

   Файл: `src/GameEngine.Runtime/GameSession.cs`; тест
   `RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick`.

   Сейчас это осознанная семантика: команда применена, tick не увеличен,
   опубликован `RuleFailed`. Но она не описана как контракт в TZ/README и может
   удивить потребителя.

   Рекомендация: либо явно задокументировать, либо обернуть команду и правила в
   общую транзакцию.

### Medium

8. **`GameSession` — слишком широкая ответственность (SRP)**

   Lifecycle, очередь, tick, правила, metrics, события, преобразование ошибок —
   семь причин для изменения. Рекомендация: выделить `GameLifecycle`,
   `TickExecutor`, `SessionMetrics`.

9. **Сериализация знает конкретные `GameSession`/`GameWorld` (DIP)**

   `GameSnapshotFactory` принимает `GameSession`, `SnapshotRestorer` требует
   `GameWorld`, RNG читается через `world is GameWorld`. Кастомный `IGameWorld`
   нельзя восстановить без правки сериализации.

   Рекомендация: порты `ISnapshotSource`/`IRestorableWorld`.

10. **`IGameWorld` слишком широкий (ISP)**

    Мир содержит статус, matchmaking, объекты, destroyed, player teams, RNG.
    Командам часто нужна только часть. Рекомендация: разбить на
    `IGameState`, `IGameObjectStore`, `IMatchmakingState`, оставив `IGameWorld`
    агрегатом для совместимости.

11. **`IPropertyStrategy` всё ещё объединяет read и write (ISP)**

    `CanWrite` смягчает проблему, но read-only стратегия всё равно обязана
    реализовать `Write` (пусть и с проверкой). Рекомендация: разделить
    `IReadPropertyStrategy`/`IWritePropertyStrategy`.

12. **`DslCommand` совмещает исполнение и rollback (SRP)**

    `DslCommand.Execute` вручную снимает snapshot свойств/created/destroyed и
    восстанавливает мир. Рекомендация: вынести в `WorldTransactionCommand`
    (декоратор), оставив DSL-команде только исполнение.

13. **`GameBuilder.Build()` меняет thread-local scope**

    `Build()` создаёт game scope через `GameScopes.New`, который по умолчанию
    берёт `Current`. Это скрытая зависимость от потока. Рекомендация: передавать
    явную фабрику scope или требовать parent scope.

14. **Два разных поведения `Resolve`**

    `GameIoC.Resolve` и `Scope.Resolve` по-разному оборачивают отсутствующий
    ключ. Рекомендация: один общий путь или явная документация различия.

15. **Статический `GameScopes` в runtime**

    `GameSession` и `InSeparateScopeCommand` используют статический
    `GameScopes`. Для требования thread-local это допустимо, но затрудняет
    подмену в тестах. Рекомендация: узкий порт `IScopeSwitcher`.

### Low

16. `GameItemAdapterProxy` каждый вызов метода ищет `MethodInfo` и совмещает
    property/method dispatch. Кэш и разделение обязанностей улучшат SRP/ perf.
17. `GameSession.Stop` не удаляет сессию из `GameMetricsRegistry`.
18. `InMemoryGameEventSink` не потокобезопасен, хотя может использоваться
    несколькими играми.
19. `CommandQueue._knownKeys` растёт без ограничения.
20. `ScopeRegistrationSnapshot.Kind` всегда `"capability"`, включая root-ключи.
21. DSL-интерфейсы декоративны: `IAdapterFactory.Create<T>` для них невозможен,
    это надо явно писать в `docs/dsl.md`.
22. В документации расходятся имена scope-ключей (`Scopes.Current` vs
    `IoC.Scope.Current`). Это нарушение NFR-06.

## 5. Приоритетный план

**Сначала**

1. Разделить `GameEngine.Commands` на общие команды и игровую policy-библиотеку.
2. Убрать зависимость `Runtime → Dsl` через отдельный integration-проект.
3. Канонизировать idempotency key.
4. Убрать строковое определение missing dependency.
5. Запретить/безопасно обработать `Register` внутри фабрики.
6. Задокументировать или реализовать rollback при ошибке правила.

**Потом**

7. Композиция `Scope` вместо наследования `Dictionary`.
8. Разделить `GameSession` на lifecycle/tick/metrics.
9. Ввести порты для snapshot/restore.
10. Разделить `IPropertyStrategy` на read/write.
11. Вынести rollback DSL в декоратор.
12. Привести документацию scope-ключей к фактическим.

## 6. Проверки

```powershell
dotnet build AdaptiveGame\GameEngine.sln
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --no-build
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj --no-build
```

Результат: сборка без предупреждений/ошибок, 81 тест зелёный, demo показывает
разные реализации `Movement` для ship и tank в разных scope.

Код в этом проходе менялся; git-коммиты не создавались (по ранее выбранному
решению «только план»).
