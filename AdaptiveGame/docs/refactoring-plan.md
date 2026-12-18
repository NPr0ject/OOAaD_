# План рефакторинга AdaptiveGame

## Статус выполнения (2026-11-28)

Фактическое состояние шагов раздела 5 после рефакторинга. Шаг → выполнено/нет →
где подтверждение:

| Шаг | Находка | Статус | Где подтверждение |
| --- | --- | --- | --- |
| **Ш2В** | №2 | выполнено | Создан `src/GameEngine.Policies.SpaceArena` (`SpawnShipCommand`, `SpawnMeteorCommand`, `CallFuelTruckCommand`, `DestroyShipCommand`, матчмейкинг); в `GameEngine.Commands` остались только обобщённые команды |
| **Ш3В** | №3 | выполнено | Создан `src/GameEngine.Hosting` с extension `WithCompiledGame`; `GameEngine.Runtime.csproj` больше не ссылается на `GameEngine.Dsl`; ArchTest `DependencyDirectionTests.Runtime_does_not_depend_on_Dsl` |
| **Ш1** | №4 | выполнено | `src/GameEngine.Runtime/CanonicalJson.cs` (рекурсивная сортировка ключей `StringComparer.Ordinal`, инвариантные числа, различие `int`/`double`/`float`/`decimal`), подключён в `CommandQueue.ComputeIdempotencyKey`; `RuntimeMetricsAndConcurrencyTests.Idempotency_key_ignores_dictionary_key_order_including_nested`, `...Idempotency_key_keeps_list_order_and_value_types_apart` |
| **Ш2** | №19 | выполнено | `CommandQueue`: окно дедупликации `MaxSize * 4` с FIFO-вытеснением (XML-doc фиксирует контракт); `RuntimeMetricsAndConcurrencyTests.Dedup_window_evicts_oldest_key_and_accepts_that_command_again` |
| **Ш3** | №5 | выполнено | `GameIoC`: подстрочный поиск по тексту исключения удалён, перед разрешением — структурная проверка наличия ключа по цепочке scope; `IoCAndScopeTests.Factory_failure_is_not_masked_as_missing_dependency`, `...Factory_key_not_found_exception_is_not_masked` |
| **Ш4** | №1 | выполнено | Порт `IRawScope { object Raw { get; } }` в `GameEngine.Abstractions`; `Scope` — композиция собственного словаря, реализует `IScope, IRawScope`; downcast убран, `GameIoC.RegisterInScope`/`GameScopes.CurrentSetCore` принимают `IScope`, `GameScopes.Root/Current/New/Enter` возвращают `IScope`; `IoCAndScopeTests.Foreign_scope_is_registered_and_resolved_without_downcast` + `GameEngine.ArchTests` |
| **Ш5** | №6 | выполнено | Под локом только поиск регистрации, вызов фабрики — вне лока; `Register`/`RegisterInScope` из тела фабрики дают `InvalidOperationException` с понятным текстом; `IoCAndScopeTests.Register_from_factory_inside_resolve_raises_clear_error`, `...Register_after_resolve_still_works` |
| **Ш6** | №11 | выполнено | `IPropertyStrategy` разделён на `IReadPropertyStrategy` (`CanWrite`, `Read`) и `IWritePropertyStrategy` (`Write`), агрегат `IPropertyStrategy`; порты `IGameItemPropertyReader`/`IGameItemPropertyWriter`; `AdapterTests.Read_only_strategy_implementing_only_read_interface_is_supported` |
| **Ш7** | №9 | **нет** | Порты `ISnapshotSource`/`IRestorableWorld` не введены: сериализация по-прежнему принимает `GameSession`/`GameWorld` |
| **Ш8** | №15 | **нет** | Порт `IScopeSwitcher` не введён; `GameSession` и `InSeparateScopeCommand` используют статический `GameScopes` |
| **Ш9** | №8 | **нет** | `GameSession` не разрезан: `GameLifecycle`/`TickExecutor` отсутствуют |
| **Ш10** | №7 | выполнено | `src/GameEngine.Runtime/WorldTransactionCommand.cs` (снимок мира и очередей + откат при исключении), `GameBuilder.WithTransactionalRules()`, `GameSession.IsTransactionalRules`; контракт — `docs/TZ.md` FR-13 и `README.md`; `WorldTransactionTests` (7 тестов) |
| **Ш11** | №12 | **нет** (частично) | `DslCommand` сохраняет собственный снимок/откат; DSL на декоратор `WorldTransactionCommand` не переведён |
| **Ш12** | №13, №14 | **нет** | `Build()` по-прежнему меняет thread-local scope через `GameScopes.New`; два поведения `Resolve` не унифицированы |
| **Ш13** | №16 | выполнено | `GameItemAdapterProxy` только маршрутизирует, появились `AdapterPropertyDispatcher` и `AdapterMethodDispatcher` с кэшем `MethodInfo` (`ConcurrentDictionary<(Type, MethodInfo), MethodInfo>`); `AdapterTests.Repeated_method_call_through_base_interface_keeps_working_with_cache`, `...Repeated_clr_method_call_uses_cached_method_info`, `...Unsupported_adapter_method_is_not_cached_and_throws_every_time` |
| **Ш14** | №17, №18, №20 | частично | №17: `GameSession.Stop` снимает сессию с учёта (`RuntimeMetricsAndConcurrencyTests.Metrics_track_queue_ticks_scope_and_active_games`). №20: `ScopeRegistrationSnapshot.Kind` = `"root"`/`"capability"` (`GameSnapshot.ScopeRegistrationKind`). №18: `InMemoryGameEventSink` без явной синхронизации — **нет** |
| **Ш15** | №21, №22 | **нет** | Декоративные DSL-интерфейсы явно не описаны; имена scope-ключей в документации не сведены |
| **Ш16** | — | частично | Статусы отмечены в `docs/solid-review.md` (раздел «Статус после рефакторинга»); финальный прогон зафиксирован: 0 warnings, 0 errors, 178 тестов (122 + 29 + 27), `tools\verify.ps1` — «Все проверки пройдены: 9» |

Итог: выполнены Ш2В, Ш3В, Ш1, Ш2, Ш3, Ш4, Ш5, Ш6, Ш10, Ш13; Ш14 — частично;
не выполнены Ш7, Ш8, Ш9, Ш11, Ш12, Ш15. Ниже — исходный план без изменений, он
остаётся входом для оставшихся шагов.

1. [Назначение и статус](#1-назначение-и-статус)
2. [Целевой граф зависимостей проектов](#2-целевой-граф-зависимостей-проектов)
3. [Сводная таблица: находка → решение → файлы → риск](#3-сводная-таблица-находка--решение--файлы--риск)
4. [Разбор по находкам](#4-разбор-по-находкам)
5. [Упорядоченная последовательность шагов Ш1..ШN](#5-упорядоченная-последовательность-шагов-ш1n)
6. [Публичный API и затрагиваемые тесты](#6-публичный-api-и-затрагиваемые-тесты)
7. [Чек-лист проверки](#7-чек-лист-проверки)
8. [Оценка объёма шагов](#8-оценка-объёма-шагов)

---

## 1. Назначение и статус

**Назначение.** Документ фиксирует план устранения оставшихся SOLID-находок из
[`solid-review.md`](./solid-review.md) (разделы «4. Оставшиеся SOLID-находки» и
«5. Приоритетный план») в движке AdaptiveGame. План описывает целевой граф
зависимостей, решения по каждой находке, порядок работ, затрагиваемый публичный
API и способ проверки. Документ — вход для агентов-исполнителей: один шаг = одна
зона ответственности.

**Статус: план; часть пунктов уже выполнена.**

| Что | Статус |
| --- | --- |
| Находки №2 (`GameEngine.Commands`) и №3 (`Runtime → Dsl`) | **выполняется в отдельной задаче** (другой агент); в этом плане не детализируется, только учитывается в порядке шагов и в графе зависимостей |
| Находки №1, №4, №5, №6, №7, №8, №9, №11, №12, №16, №19 | **делаем** в рамках этого плана |
| Находки №13, №14, №15, №17, №18, №20, №21, №22 | **делаем мелко** либо **документируем** (см. таблицу раздела 3) |
| Находка №10 (широкий `IGameWorld`) | **отклоняем на этом этапе**, документируем обоснование |

**Границы работ.** Не пересматриваются уже принятые архитектурные решения
(композиция `Scope`, `IRawScope`, `CanonicalJson`, `WorldTransactionCommand`,
порты `ISnapshotSource`/`IRestorableWorld`, разделение `IPropertyStrategy`).
Не пишется собственный IoC-контейнер: контейнер преподавателя (`core.dll`,
`scopes.dll`) остаётся внешним и оборачивается адаптером.

**Нумерация.** Номера находок — сквозные по `solid-review.md` (раздел 4).
В постановке задачи №10 названа «`IPropertyStrategy` совмещает read/write», что
в ревью имеет номер **11**; ниже используется сквозная нумерация ревью, а в
скобках даётся номер из постановки. Находка ревью №10 (широкий `IGameWorld`)
сохраняется в таблице как отдельная строка.

## 2. Целевой граф зависимостей проектов

Правило-инвариант: **`GameEngine.Abstractions` не зависит ни от чего** (кроме
BCL). Все стрелки читаются как «зависит от» (ссылается на проект).

```
                       ┌───────────────────────────────┐
                       │  GameEngine.Abstractions      │   ← ни от чего не зависит
                       │  (IScope, IRawScope, порты,   │
                       │   IPropertyStrategy, события) │
                       └───────────────▲───────────────┘
                                       │
        ┌──────────────┬───────────────┼───────────────┬────────────────┐
        │              │               │               │                │
┌───────┴─────┐ ┌──────┴──────┐ ┌──────┴──────┐ ┌──────┴──────┐ ┌───────┴────────┐
│ GameEngine  │ │ GameEngine  │ │ GameEngine  │ │ GameEngine  │ │ GameEngine     │
│   .IoC      │ │  .Adapters  │ │    .Dsl     │ │  .Commands  │ │ .Serialization │
│ (адаптер    │ │             │ │             │ │ (только     │ │                │
│  core.dll/  │ │             │ │             │ │  общие      │ │                │
│  scopes.dll)│ │             │ │             │ │  команды)   │ │                │
└───────▲─────┘ └──────▲──────┘ └──────▲──────┘ └──────▲──────┘ └───────▲────────┘
        │              │               │               │                │
        │              │               │        ┌──────┴────────┐       │
        │              │               │        │ GameEngine    │       │
        │              │               │        │ .Policies     │       │
        │              │               │        │  .SpaceArena  │ (НОВЫЙ)
        │              │               │        │ ship/meteor/  │       │
        │              │               │        │ fuel-truck    │       │
        │              │               │        └──────┬────────┘       │
        └──────────────┴───────────────┼───────────────┘                │
                                       │      ↑ Policies.SpaceArena      │
                                       │        зависит от Commands и    │
                                       │        Abstractions, в графе    │
                                       │        Runtime НЕ входит         │
                              ┌────────┴────────┐                       │
                              │ GameEngine      │◄──────────────────────┘
                              │   .Runtime      │   (Serialization → Runtime:
                              │ (сессия, очередь│    адаптеры ISnapshotSource /
                              │  правила, метри-│    IRestorableWorld)
                              │  ки)            │
                              └────────▲────────┘
                                       │
                              ┌────────┴────────┐
                              │ GameEngine      │ (НОВЫЙ) — integration-проект:
                              │   .Hosting      │ Runtime + Dsl + Serialization
                              └────────▲────────┘
                                       │
              ┌────────────────────────┼────────────────────────┐
              │                        │                        │
     ┌────────┴────────┐      ┌────────┴────────┐      ┌────────┴─────────┐
     │ GameEngine.Http │      │ GameEngine.Demo │      │ (future hosts)   │
     └─────────────────┘      └─────────────────┘      └──────────────────┘

Отдельно, без ссылок на движок (только Roslyn):
     ┌───────────────────────┐        ┌──────────────────────────┐
     │ GameEngine.Analyzers  │◄───────│ GameEngine.Demo / любой  │
     │ (уже существует)      │        │ проект-потребитель       │
     └───────────────────────┘        └──────────────────────────┘
```

Комментарии к графу:

* `Runtime → Dsl` **удаляется**: `GameBuilderDslExtensions` переезжает в
  `GameEngine.Hosting` (или `GameEngine.Dsl.Hosting`) — это находка №3, её
  ведёт отдельная задача. На графе это отражено отсутствием стрелки
  `Runtime → Dsl`.
* `Runtime` больше не ссылается на конкретную игру: `SpawnShipCommand`,
  `SpawnMeteorCommand`, `CallFuelTruckCommand`, `DestroyShipCommand` уезжают в
  `GameEngine.Policies.SpaceArena` (находка №2, отдельная задача).
* `GameEngine.Analyzers` уже существует в репозитории; он не должен попадать в
  граф зависимостей движка — только как `Analyzer` в потребляющих проектах.
* `GameEngine.Http` и `GameEngine.Demo` — хосты: им достаточно ссылаться на
  `Hosting` (+ `Abstractions`/`Runtime` для типов портов), а не на весь набор
  внутренних проектов.
* Направление `Serialization → Runtime` сохраняется, но связь
  конкретизируется через порты `ISnapshotSource`/`IRestorableWorld`, которые
  объявлены в `Abstractions` (находка №9).

## 3. Сводная таблица: находка → решение → файлы → риск

Легенда: **делаем** — меняем код; **документируем** — фиксируем контракт в docs;
**отклоняем** — осознанно не делаем на этом этапе.

| № | Находка (кратко) | Решение | Тип | Файлы / типы | Риск |
| --- | --- | --- | --- | --- | --- |
| 1 | `Scope` наследует `Dictionary`, downcast `scope as Scope` | Композиция: `private readonly Dictionary<string, Func<object[], object>> _registrations`; новый порт `IRawScope { object Raw { get; } }` в `Abstractions`; `Scope : IScope, IRawScope`; `GameIoC.RegisterInScope`/`GameScopes.CurrentSetCore` принимают `IScope` и требуют `IRawScope`; `Parent` сохраняется, parent lookup — копированием регистраций как сейчас | делаем | `Abstractions/IScope.cs` (или новый `Abstractions/IRawScope.cs`), `IoC/Scope.cs`, `IoC/GameIoC.cs`, `IoC/GameScopes.cs`; затрагивает `Serialization/GameSnapshotFactory.cs` (читает `RegistrationKeys`) | **Средний**: `DependencyResolver` преподавателя ожидает именно словарь — нужен мост; поведение parent lookup не должно измениться |
| 2 | `GameEngine.Commands` смешивает общие и игровые команды | Разделение на общие команды и `GameEngine.Policies.SpaceArena` | **выполняется в отдельной задаче** | `Commands/*`, новый `Policies.SpaceArena/*`, `Runtime.csproj`, `GameEngine.sln` | — |
| 3 | `Runtime → Dsl` через `GameBuilderDslExtensions` | Вынос extension в integration-проект `GameEngine.Hosting` | **выполняется в отдельной задаче** | `Runtime/GameBuilderDslExtensions.cs`, новый `Hosting/*`, `Runtime.csproj` | — |
| 4 | Некaнонический idempotency key | Внутренний класс `CanonicalJson` в `Runtime`: рекурсивная сортировка ключей словарей по `StringComparer.Ordinal`, инвариантные числа, стабильные вложенные словари/списки; `CommandQueue.ComputeIdempotencyKey` использует его | делаем | `Runtime/CanonicalJson.cs` (новый), `Runtime/CommandQueue.cs` | **Средний**: меняются ключи дедупликации → возможны расхождения со снимками/тестами; формат ключа стабилен, но не совместим со старым |
| 5 | Missing dependency определяется по тексту исключения | Проверка конкретных типов исключений (`KeyNotFoundException`, типы из `core.dll`/`scopes.dll` вида `*NotFound*`) + предварительная проверка наличия ключа по цепочке scope через `RegistrationKeys`; убрать `Message.Contains` | делаем | `IoC/GameIoC.cs` (`IsMissingDependency`), `IoC/Scope.cs` | **Низкий**: поведение `when`-фильтра; нужен фолбэк-тест, если тип исключения неизвестен |
| 6 | Фабрики вызываются под глобальным read-lock | Под локом только чтение регистрации; вызов фабрики — вне лока; флаг «идёт `Resolve`» + понятная ошибка при `Register` во время `Resolve` | делаем | `IoC/GameIoC.cs`, `IoC/GameScopes.cs` (`Enter`/`New`), `IoC/Scope.cs` | **Высокий**: конкурентность; возможны дедлоки/гонки при `Register` из фабрики — нужен тест на реентерабельность |
| 7 | Ошибка `IGameRule` не откатывает команду | Контракт в `docs/TZ.md`/`README.md` **+** необязательный декоратор `WorldTransactionCommand` (снимок мира/очереди → выполнение команды и правил → откат при ошибке) | документируем + делаем | `Runtime/WorldTransactionCommand.cs` (новый), `Runtime/GameSession.cs`, `docs/TZ.md`, `README.md` | **Высокий**: снимок мира неполный по определению (внешние эффекты, события) — нужна явная оговорка о границах транзакции |
| 8 | `GameSession` — слишком широкая ответственность | Вынести `GameLifecycle` (Start/Pause/Resume/Stop) и `TickExecutor` (Tick/Run); метрики остаются в `GameMetrics`; `GameSession` — фасад с прежним публичным API | делаем | `Runtime/GameSession.cs`, `Runtime/GameLifecycle.cs` (новый), `Runtime/TickExecutor.cs` (новый) | **Средний**: рефакторинг без смены поведения; риск — расхождение порядка событий/metrics |
| 9 | Сериализация знает конкретные `GameSession`/`GameWorld` | Порты `ISnapshotSource` и `IRestorableWorld` в `Abstractions`; адаптеры-реализации в `Serialization` | делаем | `Abstractions/Ports.cs` (или новый `Abstractions/SnapshotPorts.cs`), `Serialization/GameSnapshotFactory.cs`, `Serialization/SnapshotRestorer.cs`, `Runtime/GameSession.cs` | **Средний**: `world.RestoreState(...)` и чтение RNG (`world is GameWorld`) разносятся по адаптеру; риск ошибок в маппинге |
| 10 | `IGameWorld` слишком широкий (ISP) | **Отклоняем на этом этапе**: дробление на `IGameState`/`IGameObjectStore`/`IMatchmakingState` даёт шум в API без текущей потребности; фиксируем решение в `docs/abstractions.md` | отклоняем (документируем) | `docs/abstractions.md`, `Abstractions/IGameWorld.cs` (без правок) | **Низкий**: технический долг остаётся, но контролируем |
| 11 | `IPropertyStrategy` совмещает read/write | Разделить на `IReadPropertyStrategy` (`Read`, `CanWrite`) и `IWritePropertyStrategy` (`Write`); `IPropertyStrategy` — агрегат-наследник обоих для совместимости | делаем | `Abstractions/IPropertyStrategy.cs`, потребители в `Adapters/*` | **Низкий**: аддитивные интерфейсы, существующие реализации не ломаются |
| 12 | `DslCommand` совмещает исполнение и rollback | Rollback выносится в декоратор `WorldTransactionCommand` (см. №7); DSL-команда только исполняет | делаем | `Dsl/DslRuntime.cs` (`DslCommand`), `Runtime/WorldTransactionCommand.cs` | **Средний**: снимок свойств/created/destroyed должен переехать без потери семантики; DSL не должен знать о декораторе |
| 13 | `GameBuilder.Build()` меняет thread-local scope | Явная фабрика scope / требование parent scope: перегрузка, принимающая `Func<IScope?, IScope>`; старое поведение — по умолчанию, но задокументировано | делаем (мелко) | `Runtime/GameBuilder.cs`, `Runtime/GameScopes.cs` (вызов `New`), `docs/abstractions.md` | **Низкий**: аддитивная перегрузка |
| 14 | Два разных поведения `Resolve` | Явная документация различия (`GameIoC.Resolve` → `InvalidOperationException` с контекстом; `Scope.Resolve` → своё сообщение) + тест на оба пути | документируем | `IoC/GameIoC.cs`, `IoC/Scope.cs`, `docs/abstractions.md` | **Низкий** |
| 15 | Статический `GameScopes` в runtime | Узкий порт `IScopeSwitcher` (`Enter`/`Current`/`CurrentSet`) с реализацией-адаптером над `GameScopes`; `GameSession` и `InSeparateScopeCommand` зависят от порта | делаем (мелко) | `Abstractions/Ports.cs`, `Runtime/GameSession.cs`, `IoC/InSeparateScopeCommand.cs`, `IoC/GameScopes.cs` | **Средний**: thread-local семантика должна сохраниться; риск — потеря `Enter`/`Dispose` |
| 16 | `GameItemAdapterProxy` ищет `MethodInfo` на каждый вызов | Кэш `MethodInfo` по `(runtime type, method)` в `ConcurrentDictionary`; разделить property- и method-dispatch | делаем | `Adapters/GameItemAdapterProxy.cs` | **Низкий**: только perf/SRP; кэш нельзя строить по открытым дженерикам |
| 17 | `GameSession.Stop` не удаляет сессию из `GameMetricsRegistry` | При `Stop` (и терминальных статусах) вызывать `GameMetricsRegistry.Unregister(Metrics.SessionId)` | делаем (мелко) | `Runtime/GameSession.cs`, `Runtime/GameMetrics.cs` | **Низкий**: метрики остановленной игры исчезают из snapshot — согласовать с HTTP-тестами |
| 18 | `InMemoryGameEventSink` не потокобезопасен | Синхронизация списка подписчиков/буфера (`lock` или `Concurrent*`), стабильный порядок доставки | делаем (мелко) | `Abstractions/GameEvent.cs` (`InMemoryGameEventSink`) | **Низкий**: не менять наблюдаемый порядок событий |
| 19 | `CommandQueue._knownKeys` растёт без ограничения | FIFO-вытеснение старших ключей, размер = `maxSize * 4`; семантика дедупликации для недавних команд сохраняется | делаем | `Runtime/CommandQueue.cs` | **Средний**: очень старая команда может быть принята повторно — это осознанный компромисс, задокументировать в XML-doc |
| 20 | `ScopeRegistrationSnapshot.Kind` всегда `"capability"` | Различать root/служебные ключи и capability (например, `Kind = IsRoot ? "root" : "capability"`) либо документировать текущее значение | делаем (мелко) | `Serialization/GameSnapshotFactory.cs`, модель снимка `Serialization/GameSnapshot.cs` | **Средний**: смена формата снимка — согласовать с `SerializationTests` и версией формата |
| 21 | DSL-интерфейсы декоративны (нельзя `IAdapterFactory.Create<T>`) | Документируем ограничение в `docs/dsl.md` | документируем | `docs/dsl.md` | **Низкий** |
| 22 | Расходятся имена scope-ключей (`Scopes.Current` vs `IoC.Scope.Current`) | Привести документацию к фактическим именам; добавить ArchTest/проверку строк | делаем (мелко) | `docs/abstractions.md`, `docs/TZ.md`, `docs/dsl.md`, `tests/GameEngine.ArchTests/*` | **Низкий** |

**Конфликты по файлам (нельзя параллельно):**

* `IoC/GameIoC.cs` — №1, №5, №6.
* `IoC/GameScopes.cs` / `IoC/Scope.cs` — №1, №6, №13, №15.
* `IoC/InSeparateScopeCommand.cs` — №15.
* `Runtime/GameSession.cs` — №7, №8, №9, №15, №17.
* `Runtime/CommandQueue.cs` — №4, №19.
* `Serialization/GameSnapshotFactory.cs` — №1 (косвенно, `RegistrationKeys`), №9, №20.
* `Abstractions/Ports.cs` — №9, №15.
* `Abstractions/GameEvent.cs` — №18.
* `Abstractions/IPropertyStrategy.cs` — №11 (только эта находка).

## 4. Разбор по находкам

### №1. `Scope` наследует `Dictionary`, есть downcast `scope as Scope`

**Проблема.** `Scope : Dictionary<string, Func<object[], object>>` публично
отдаёт `Add`/индексатор, а `GameIoC.RegisterInScope` и
`GameScopes.CurrentSetCore` требуют конкретный тип (`scope as Scope` /
`scope is not Scope`). Любая другая реализация `IScope` невозможна → LSP/ISP.
Причина — `App.Scopes.DependencyResolver` преподавателя ожидает словарь.

**Решение (принято).** Композиция вместо наследования + узкий порт `IRawScope`.

`GameEngine.Abstractions` (файл `IScope.cs` или новый `IRawScope.cs`):

```csharp
/// <summary>Порт доступа к «сырому» scope контейнера (словарю регистраций).</summary>
public interface IRawScope { object Raw { get; } }
```

* `Scope : IScope, IRawScope`, внутри
  `private readonly Dictionary<string, Func<object[], object>> _registrations =
  new(StringComparer.Ordinal);`, `public object Raw => _registrations;`.
* `IScope.Parent` **сохраняется** и продолжает заполняться (`root` → `null`,
  дочерние → родитель). Parent lookup по-прежнему **эмулируется копированием
  регистраций** — как сейчас в `GameScopes.New`: результат `IoC.Scope.Create`
  (словарь родителя) копируется в `_registrations` нового scope. Вложенность
  `Parent` нужна для диагностики, снапшотов и `RegistrationKeys`.
* `GameIoC.RegisterInScope(IScope scope, …)` больше не приводит к `Scope`:
  `if (scope is not IRawScope rawScope) throw new ArgumentException(...)`.
* `GameScopes.CurrentSetCore(IScope scope)` — та же проверка на `IRawScope`,
  в `IoC.Scope.Current.Set` уходит `rawScope.Raw`.
* `Scope.Resolve` передаёт в `DependencyResolver` **`_registrations`**, а не
  `this`.
* `GameScopes.Root` / `Current` / `New` возвращают `IScope` (конкретный `Scope`
  остаётся деталью `GameEngine.IoC`); `GameScopes.New` наполняет
  `_registrations` нового scope через внутренний путь регистрации.

**Затрагиваемые файлы/типы:** `Abstractions/IScope.cs` (+`IRawScope`),
`IoC/Scope.cs`, `IoC/GameIoC.cs` (`Initialize`, `RegisterInScope`),
`IoC/GameScopes.cs` (`Current`, `CurrentSetCore`, `New`, `Enter`),
`Serialization/GameSnapshotFactory.cs` (читает `RegistrationKeys` — API не
меняется, но перестаёт быть свойством словаря).

**Шаги.**
1. Добавить `IRawScope` в `Abstractions`.
2. Переписать `Scope` на композицию; `IsRoot`/`Parent`/`Id`/`RegistrationKeys`
   считаются от `_registrations`.
3. Убрать `as Scope`/`is not Scope` из `GameIoC` и `GameScopes`.
4. Передавать `_registrations` в `DependencyResolver`.
5. Проверить, что снапшот scope-ов по-прежнему строится по цепочке `Parent`.

**Проверка.** В `tests/GameEngine.Tests/IoCAndScopeTests.cs` добавить тест
«чужой» реализации: тестовый двойник `class ForeignScope : IScope, IRawScope`
без наследования `Dictionary`; `GameIoC.RegisterInScope(foreignScope, …)` и
`GameScopes.CurrentSetCore(foreignScope)` не должны бросать. ArchTest: в
`GameEngine.IoC` нет `as Scope` вне `GameScopes.New`.

---

### №4. Некaнонический idempotency key

**Проблема.** `CommandQueue.ComputeIdempotencyKey` делает
`JsonSerializer.Serialize(arguments)`; результат зависит от порядка ключей,
типа/формы значения и отражения → два логически одинаковых запроса получают
разные ключи, дедупликация не срабатывает.

**Решение (принято).** Отдельный внутренний класс `CanonicalJson` в
`GameEngine.Runtime`: детерминированная сериализация аргументов.

**Алгоритм.**
1. Вход — `IReadOnlyDictionary<string, object?> arguments`.
2. Запись в `StringBuilder` (или `Utf8JsonWriter`) без отражения:
   * `null` → `null`;
   * `bool` → `true`/`false`;
   * строки → JSON-escape, посимвольно, без культуры;
   * целые (`byte…ulong`) → `ToString(CultureInfo.InvariantCulture)`;
   * `float`/`double`/`decimal` → `"R"`-формат с `InvariantCulture`;
     `NaN`/`±Infinity` — отдельные стабильные токены (не `ToString()` по
     культуре);
   * `enum` → имя (`Enum.GetName`), иначе числовое значение;
   * `Guid`/`DateTimeOffset`/`DateTime` → `"D"`/`"O"` (invariant);
   * вложенный `IDictionary<string, object?>` → **ключи сортируются
     `StringComparer.Ordinal`** рекурсивно, формат `{"k":v,"k2":v2}`;
   * `IEnumerable` (кроме `string`) → `[v,v,…]` **в исходном порядке** (порядок
     списка семантически значим);
   * ссылочные объекты без известной формы → каноническая «ссылочная» форма:
     имя типа + значение `objectId`/`id`, если свойство есть; иначе — запрет
     (бросаем `NotSupportedException` с именем типа), чтобы ключи не зависели
     от `Object.ToString()`/хеш-кода.
3. Ключ = `SHA256(scopeId | commandKey | canonicalJson)` в hex — как сейчас,
   меняется только источник строки.

**Затрагиваемые файлы/типы:** `Runtime/CanonicalJson.cs` (новый, `internal
static`), `Runtime/CommandQueue.cs` (`ComputeIdempotencyKey`).

**Шаги.** 1) `CanonicalJson.Write(object?) → string`. 2) Подключить в
`ComputeIdempotencyKey`. 3) Явно задокументировать в XML-doc: `1` (int) и
`1.0` (double) дают **разные** ключи, потому что тип аргумента входит в
command-описание.

**Проверка.** Тест в `tests/GameEngine.Tests/SpawnAndRejectionTests.cs` или
`RuntimeMetricsAndConcurrencyTests.cs`: два словаря с разным порядком ключей
(в т.ч. с вложенным словарём) → первый `Enqueue` принят, второй возвращает
`RejectedDuplicate`; отдельные тесты на invariants: порядок списка значим,
`NaN` не бросает, даты/`Guid` стабильны.

---

### №5. Missing dependency определяется по тексту исключения

**Проблема.** `GameIoC.IsMissingDependency` ищет подстроки `"no a parent
scope"`, `"not found"`, `"not registered"` в `exception.Message`. Текст зависит
от версии/локали `core.dll`/`scopes.dll`, а прикладное исключение с таким
текстом будет ошибочно превращено в «dependency not registered».

**Решение (принято).** Типы исключений вместо подстрок + предварительная
проверка наличия ключа по цепочке scope через `RegistrationKeys`.

**Шаги.**
1. Предварительная проверка: `RegistrationExists(IScope scope, string key)` —
   идём по `scope` → `Parent`, сравниваем через `RegistrationKeys.Contains(key,
   StringComparer.Ordinal)`. Если ключа нет ни в одном scope — сразу бросаем
   `InvalidOperationException` с понятным сообщением (без вызова `App.Ioc`).
   Проверка выполняется под read-lock.
2. Заменить `Message.Contains(...)` на проверку типов: `exception is
   KeyNotFoundException`, плюс заранее собранное множество типов-«not found» из
   контейнера преподавателя. Реальный фильтр: `catch (Exception e) when
   (exceptionTypes.Contains(e.GetType()))`; типы собираются один раз
   (`Lazy<HashSet<Type>>`) рефлексией по уже загруженным сборкам `App`/`App.Scopes`
   —
   `exception.GetType().Assembly.GetTypes().Where(t => t.Name.Contains("NotFound")
   || t.Name.Contains("Scope"))` с фильтром по `typeof(Exception).IsAssignableFrom`.
3. Если тип исключения не опознан — **не маскировать**: исходное исключение
   уходит наружу (риск скрыть прикладную ошибку исчезает).

**Как проверить имена типов вручную (PowerShell):**

```powershell
[Reflection.Assembly]::LoadFrom('<путь до core.dll>').GetTypes() |
    Where-Object { $_.Name -like '*NotFound*' -or $_.Name -like '*Scope*' } |
    Select-Object -ExpandProperty FullName
```

(то же для `scopes.dll`).

**Затрагиваемые файлы/типы:** `IoC/GameIoC.cs` (`IsMissingDependency`,
`Resolve<T>`/`Resolve`, `EnsureThreadScope`), `IoC/Scope.cs` (`Resolve`).

**Проверка.** `tests/GameEngine.Tests/IoCAndScopeTests.cs`: (а) резолв
незарегистрированного ключа → `InvalidOperationException` с именем ключа и
`InnerException`; (б) фабрика, бросающая `KeyNotFoundException` **из тела**, не
подменяется на «not registered» (сработала предварительная проверка ключа,
фабрика не маскируется); (в) сообщение не зависит от локали (тест на
`CurrentUICulture = "tr-TR"` для регистронезависимых сравнений).

---

### №6. Фабрики выполняются под глобальным read-lock

**Проблема.** `GameIoC.Resolve` держит `ReaderWriterLockSlim` (`ReadScopeLock`)
во время `App.Ioc.Resolve<T>`, то есть во время вызова пользовательской
фабрики. Фабрика, вызывающая `Register`, приводит к
`LockRecursionException`/взаимной блокировке (или к частично
зарегистрированному состоянию).

**Решение (принято).** Под локом — только чтение регистрации; вызов фабрики —
вне лока; явный флаг «идёт `Resolve`» и понятная ошибка при `Register` во время
`Resolve`.

**Шаги.**
1. В `Resolve` под `ReadScopeLock` найти фабрику по ключу в цепочке scope
   (`_registrations`, затем parent-цепочка) и **выйти из лока**.
2. Вызвать фабрику вне лока: `factory(args)`; исключения фабрики
   оборачиваются в `InvalidOperationException($"IoC dependency '{key}' failed
   to construct…", e)` (текст — по месту).
3. Thread-static счётчик `_resolveDepth` (или `AsyncLocal<int>`): вход в
   `Resolve` увеличивает, выход — уменьшает. `GameIoC.Register` и
   `RegisterInScope`, если глубина > 0 **на том же потоке**, бросают
   `InvalidOperationException("Register cannot be called from inside a factory;
   return the instance from the factory instead.")` — до взятия write-lock,
   чтобы не получить `LockRecursionException`.
4. Ключи, отсутствующие в наших `_registrations` (служебные регистрации
   преподавателя в `_internalRoot`/реальном thread-local scope), продолжают
   идти «устаревшим» путём через `App.Ioc.Resolve` под read-lock; это
   документируется в XML-doc как совместимость, а не как норма.
5. Запись в `_registrations` (ре-регистрация) выполняется только под
   `WriteScopeLock`; чтение во время `Resolve` — под `ReadScopeLock`.

**Затрагиваемые файлы/типы:** `IoC/GameIoC.cs` (`Resolve`, `Resolve<T>`,
`Register`, `RegisterInScope`), `IoC/Scope.cs` (`Resolve`/`Register`),
`IoC/GameScopes.cs` (`Enter`, `New`, `CurrentSet`).

**Проверка.** Тесты в `tests/GameEngine.Tests/IoCAndScopeTests.cs` и
`RuntimeMetricsAndConcurrencyTests.cs`: (а) фабрика вызывает `GameIoC.Register`
→ ожидается `InvalidOperationException` с текстом про фабрику и **не**
`LockRecursionException`; (б) параллельно N потоков делают `Resolve` и
`Register` — тест завершается по таймауту без дедлока; (в) фабрика,
возвращающая объект, по-прежнему вызывается ровно один раз на резолв.

---

### №7. Ошибка `IGameRule` не откатывает команду

**Проблема.** `GameSession.Tick` применяет команду, ставит `World.Sequence`,
инкрементирует `CommandsExecuted`, затем применяет правила. При
`GameRuleException` публикуется `RuleFailed`, команда **остаётся применённой**,
tick не увеличивается. Поведение осознанное, но нигде не описано как контракт.

**Решение (принято).** Задокументировать как контракт **и** добавить
необязательный декоратор `WorldTransactionCommand`.

**Состав снимка (`WorldSnapshot`).**
* мир: `Status`, `MatchmakingStatus`, `Mode`, `WinnerTeam`, `Tick`, `Sequence`,
  `PlayerTeams` (копия), состояние RNG (`Seed`, `State` — детерминированное
  восстановление), объекты — `Id`, `Type`, **копия** `Properties`, список
  `Destroyed` id, счётчик/следующий id создаваемых объектов;
* очередь: pending `CommandEnvelope[]` (`Sequence`, `ScopeId`, `CommandKey`,
  `Arguments`, `IdempotencyKey`), `KnownIdempotencyKeys`, `LastEnqueuedSequence`;
* **вне транзакции:** счётчики `GameMetrics` (фиксируют факт попытки),
  опубликованные события, внешние side effects (I/O, живые сервисы) и время.

**Шаги.**
1. Описать контракт в `docs/TZ.md` и `README.md`: «ошибка правила не откатывает
   команду; tick не инкрементируется; публикуется `RuleFailed`» — текущая
   семантика по умолчанию.
2. Реализовать `WorldTransactionCommand : ICommand` — декоратор:
   `Execute()` снимает снимок → выполняет внутреннюю команду → применяет
   правила → при `GameRuleException`/`Exception` восстанавливает мир и очередь
   из снимка и публикует `CommandRolledBack` (имя события согласовать),
   затем перебрасывает исключение.
3. Подключение — opt-in (флаг/фабрика в `GameSession`/`TickExecutor`), чтобы
   поведение по умолчанию не менялось.

**Затрагиваемые файлы/типы:** `Runtime/WorldTransactionCommand.cs` (новый),
`Runtime/GameSession.cs` (или `Runtime/TickExecutor.cs` после №8),
`docs/TZ.md`, `README.md`.

**Проверка.** Новый `tests/GameEngine.Tests/WorldTransactionTests.cs`: команда
меняет мир, правило падает → состояние мира и очередь (включая `Sequence` и
`KnownIdempotencyKeys`) совпадают со снимком до тика, `RuleFailed` опубликован;
и зеркальный тест для режима без транзакции (мир изменён, tick не вырос) —
фиксирует задокументированный контракт.

---

### №8. `GameSession` — слишком широкая ответственность

**Проблема.** В одном классе: lifecycle (`Start/Pause/Resume/Stop`), очередь,
резолв и исполнение команд, применение правил, метрики, публикация событий,
преобразование ошибок, restore-хуки (`MarkInitialized`,
`SynchronizeMetrics`) — семь причин для изменения.

**Решение (принято).** Выделить `GameLifecycle` (Start/Pause/Resume/Stop) и
`TickExecutor` (Tick/Run); метрики остаются в `GameMetrics`;
`GameSession` становится фасадом с прежним публичным API.

**Состав.**
* `GameLifecycle` — зависимости: `IGameWorld`, `IGameEventSink`,
  `GameMetrics`, `GameDefinition`, `ICommand initializationCommand`,
  `IScope`, `IScopeSwitcher` (№15), ссылка на `GameMetricsRegistry`
  (для №17). Методы: `Start/Pause/Resume/Stop`, `EnsureStatus`,
  `MarkInitialized`, `IsInitialized`.
* `TickExecutor` — зависимости: `CommandQueue`, `IGameWorld`, `IScope`,
  `IAdapterFactory`, `IGameEventSink`, `GameMetrics`, `RuleEngine`,
  (опционально) транзакционный декоратор (№7). Методы: `Tick`, `Run`.
* `GameSession` — свойства `Definition/World/Scope/Adapters/Events/Metrics/
  Rules/Queue/IsInitialized` + делегирование в `Lifecycle`/`Ticks`.

**Шаги.** 1) Сначала порты №9/№15 (иначе конструкторы будут принимать
конкретный `GameSession`). 2) Вынести `TickExecutor` (самый ценный разрез).
3) Вынести `GameLifecycle`. 4) Фасад `GameSession` сохраняет сигнатуры и
порядок публикации событий (`GameStopped`, `RuleFailed`, `CommandFailed`)
буквально.

**Затрагиваемые файлы/типы:** `Runtime/GameSession.cs`,
`Runtime/GameLifecycle.cs` (новый), `Runtime/TickExecutor.cs` (новый),
`Runtime/TickResult` (остаётся в `Runtime`).

**Проверка.** Критерий — **существующие тесты не меняются**:
`RuntimeLifecycleTests.cs`, `RuntimeMetricsAndConcurrencyTests.cs`,
`RuleEngineTests.cs`, `SpawnAndRejectionTests.cs`, `SerializationTests.cs`
проходят без правок (кроме перечисленных в разделе 6). Дополнительно ArchTest:
`GameSession.cs` не содержит `World.Sequence =` и `_ruleEngine.Apply`
(логика — в `TickExecutor`).

---

### №9. Сериализация знает конкретные `GameSession`/`GameWorld`

**Проблема.** `GameSnapshotFactory.Capture(GameSession session, …)` и
`SnapshotRestorer.Restore(GameSnapshot, GameSession, …)` жёстко завязаны на
конкретные типы; RNG читается через `world is GameWorld concreteWorld`, restore
— через `world.RestoreState(...)`/`session.Start()`/`session.MarkInitialized()`,
`session.Queue.Restore(...)`. Кастомный `IGameWorld` восстановить нельзя.

**Решение (принято).** Порты `ISnapshotSource` и `IRestorableWorld` в
`GameEngine.Abstractions`, реализации-адаптеры в `GameEngine.Serialization`.

```csharp
// Abstractions (эскиз, имена уточнить при реализации)
public interface ISnapshotSource
{
    GameDefinitionInfo Definition { get; }      // или GameDefinition
    IScope Scope { get; }
    IReadOnlyCollection<string> KnownIdempotencyKeys { get; }
    IReadOnlyList<CommandEnvelope> PendingCommands { get; }
    // мир — через IRestorableWorld/мир-порт
    IRestorableWorld World { get; }
}

public interface IRestorableWorld
{
    int Tick { get; }
    long Sequence { get; set; }
    GameStatus Status { get; }
    MatchmakingStatus MatchmakingStatus { get; }
    string Mode { get; }
    string? WinnerTeam { get; }
    IReadOnlyCollection<IGameItem> Objects { get; }
    IReadOnlyCollection<string> Destroyed { get; }
    IReadOnlyDictionary<string, string> PlayerTeams { get; }
    RngState? CaptureRng();
    void RestoreState(WorldStateSnapshot state);
}
```

**Шаги.**
1. Объявить порты в `Abstractions` (файл `Ports.cs` или новый
   `SnapshotPorts.cs`).
2. `GameSession` реализует `ISnapshotSource` (или предоставляет адаптер);
   `GameWorld` — `IRestorableWorld`.
3. В `Serialization` завести адаптеры `GameSessionSnapshotSource` /
   `GameWorldRestorableWorld`; `GameSnapshotFactory.Capture` принимает
   `ISnapshotSource`, `SnapshotRestorer.Restore` — `ISnapshotSource`/`IRestorableWorld`.
4. Совместимые перегрузки `Capture(GameSession)`/`Restore(…, GameSession)`
   оставить как тонкие обёртки над портами (сохранить публичный API).
5. `GameMigrator.Cold/ColdAdditive/Hot` переводится на порты.

**Затрагиваемые файлы/типы:** `Abstractions/Ports.cs`,
`Abstractions/GameWorld.cs` (реализация `IRestorableWorld`),
`Serialization/GameSnapshotFactory.cs`, `Serialization/SnapshotRestorer.cs`,
`Serialization/GameMigrator` (внутри `SnapshotRestorer.cs`),
`Runtime/GameSession.cs`.

**Проверка.** `tests/GameEngine.Tests/SerializationTests.cs`: тест с
**тестовым** `IGameWorld`-двойником, реализующим `IRestorableWorld` (не
`GameWorld`): `Capture` + `Restore` проходят, RNG-снимок `null` не ломает
восстановление. ArchTest: `GameEngine.Serialization` не содержит
`is GameWorld`/`GameSession` в сигнатурах публичных методов после перехода.

---

### №11 (в постановке — №10). `IPropertyStrategy` совмещает read/write

**Проблема.** Read-only стратегия обязана реализовать `Write` (пусть и с
`NotSupportedException`); `CanWrite` это только смягчает. Нарушение ISP.

**Решение (принято).** Разделить на `IReadPropertyStrategy` (`Read`,
`CanWrite`) и `IWritePropertyStrategy` (`Write`); `IPropertyStrategy`
остаётся агрегатом-наследником обоих для совместимости.

**Шаги.**
1. В `Abstractions/IPropertyStrategy.cs` ввести:
   ```csharp
   public interface IReadPropertyStrategy
   {
       bool CanWrite => false;
       object? Read(IGameItem item, PropertyKey key);
   }

   public interface IWritePropertyStrategy
   {
       void Write(IGameItem item, PropertyKey key, object? value);
   }

   public interface IPropertyStrategy : IReadPropertyStrategy, IWritePropertyStrategy;
   ```
2. `ReadOnlyPropertyStrategy` реализует `IReadPropertyStrategy` (и остаётся
   наследником `IPropertyStrategy` только если это нужно существующему коду).
3. Потребители, которым нужен только read (`GameItemAdapterProxy.Read`,
   property-dispatch), принимают `IReadPropertyStrategy`; запись — только
   `IWritePropertyStrategy`.

**Затрагиваемые файлы/типы:** `Abstractions/IPropertyStrategy.cs`,
`Adapters/GameItemAdapterProxy.cs`, регистрации стратегий в Demo/тестах.

**Проверка.** `tests/GameEngine.Tests/AdapterTests.cs`: read-only стратегия
реализует только `IReadPropertyStrategy` и работает на чтение; попытка записи
через адаптер даёт `NotSupportedException`/отказ, а не вызов `Write`.

---

### №12. `DslCommand` совмещает исполнение и rollback

**Проблема.** `DslCommand.Execute` (в `Dsl/DslRuntime.cs`) вручную снимает
снимок свойств/created/destroyed и восстанавливает мир при ошибке — SRP-нарушение
и дублирование логики отката.

**Решение (принято).** Снимок/откат уезжает в декоратор
`WorldTransactionCommand` (см. №7); DSL-команда только исполняет.

**Шаги.**
1. Перенести код снимка из `DslCommand` в `WorldTransactionCommand` **как
   есть** (сохранить состав: свойства объектов, created/destroyed, метрики
   мира, очередь — плюс то, что реально снималось).
2. `DslCommand` оставляет только исполнение эффекта в мире.
3. Обёртка создаётся там, где DSL-команда резолвится/регистрируется (в
   `DslRuntime`/`Hosting`), а не внутри `GameEngine.Dsl` — DSL не должен знать
   о `Runtime`.

**Затрагиваемые файлы/типы:** `Dsl/DslRuntime.cs` (`DslCommand`),
`Runtime/WorldTransactionCommand.cs`, точка сборки DSL-команд
(`Runtime/GameBuilderDslExtensions.cs` → уезжает в `Hosting`, находка №3).

**Проверка.** `tests/GameEngine.Tests/DslTests.cs`: (а) ошибка внутри
DSL-команды/правила откатывает мир к состоянию до тика (поведение, бывшее в
`DslCommand`, сохранено); (б) успешная DSL-команда применяется ровно один раз;
(в) ArchTest: в `GameEngine.Dsl` нет упоминания `WorldTransactionCommand`
и типов `GameEngine.Runtime`.

---

### №16. `GameItemAdapterProxy` ищет `MethodInfo` на каждый вызов

**Проблема.** Каждый вызов метода/свойства делает поиск `MethodInfo` через
отражение и совмещает property- и method-dispatch → perf и SRP.

**Решение (принято).** Кэш `MethodInfo` по `(runtime type, method)` в
`ConcurrentDictionary`, разделение property- и method-dispatch.

**Шаги.**
1. `private static readonly ConcurrentDictionary<(Type, string), MethodInfo>
   MethodCache` (ключ — `RuntimeTypeHandle`+имя, значение — `MethodInfo`).
2. Отдельные пути: `DispatchProperty(...)` (через `IReadPropertyStrategy`/
   `IWritePropertyStrategy`, №11) и `DispatchMethod(...)` (через кэш).
3. Отрицательный результат кэшировать нельзя без учёта динамической регистрации
   — при отсутствии метода бросать понятную ошибку, ничего не кэшируя.

**Затрагиваемые файлы/типы:** `Adapters/GameItemAdapterProxy.cs`.

**Проверка.** `tests/GameEngine.Tests/AdapterTests.cs`: счётчик
`MethodInfo`-поисков (через интерсептор/`CountingAdapterFactory`) равен 0 при
повторных вызовах одного и того же метода; поведение ошибок при отсутствующем
методе не изменилось.

---

### №19. `CommandQueue._knownKeys` растёт без ограничения

**Проблема.** `HashSet<string> _knownKeys` пополняется при каждом принятом
`Enqueue` и при `Restore`, но никогда не очищается → утечка памяти на длинной
игре.

**Решение (принято).** Ограничить набор ключей: FIFO-вытеснение старших,
размер = `maxSize * 4`; семантика дедупликации для недавних команд сохраняется.

**Шаги.**
1. Добавить `Queue<string> _knownKeyOrder` (или `LinkedList`) параллельно
   `_knownKeys`; при вставке — push, при превышении лимита — снять самый старый
   и удалить из `HashSet`.
2. `_knownKeyLimit = maxSize * 4` (обосновать в XML-doc: очередь хранит не более
   `maxSize` команд, четырёхкратный запас покрывает окно дедупликации).
3. `Restore` наполняет набор с тем же вытеснением (снимок больше лимита —
   обрезать по последним `maxSize * 4`, задокументировать).
4. В XML-doc явно написать: ключ, вытесненный из окна, может быть принят
   повторно — это осознанный компромисс памяти и дедупликации.

**Затрагиваемые файлы/типы:** `Runtime/CommandQueue.cs` (`Enqueue`,
`Restore`, `KnownIdempotencyKeys`).

**Проверка.** `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs`
(или новый `CommandQueueTests.cs`): после `maxSize * 4 + 100` уникальных
`Enqueue` `KnownIdempotencyKeys.Count == maxSize * 4`; ключ из последних
`maxSize` команд по-прежнему отклоняется как дубликат; самый старый — принимается
повторно (фиксирует контракт).

---

### Остальные находки — коротко

**№2 и №3 — выполняются в отдельной задаче.** Ниже в плане они не
детализируются; учитываются только как внешние изменения `GameEngine.sln`,
`Runtime.csproj` и `Runtime/GameBuilderDslExtensions.cs`, которые **нельзя
редактировать параллельно** с нашими шагами, трогающими эти файлы (см. раздел 5).

**№10 (широкий `IGameWorld`) — отклоняем на этом этапе, документируем.**
Дробление на `IGameState`/`IGameObjectStore`/`IMatchmakingState` требует
переписать всех потребителей `IGameWorld` и пока не окупается; записываем
решение и условие пересмотра (например, появление второго мира-реализации) в
`docs/abstractions.md`.

**№13 (`GameBuilder.Build()` меняет thread-local scope) — делаем мелко.**
Добавить перегрузку, принимающую явную фабрику scope
(`Build(Func<IScope?, IScope> scopeFactory)` или явный parent `IScope`);
текущее поведение сохранить как значение по умолчанию, но задокументировать
скрытую thread-local зависимость. Файлы: `Runtime/GameBuilder.cs`,
`IoC/GameScopes.cs`, `docs/abstractions.md`. Проверка:
`tests/GameEngine.Tests/BuilderAndCommandTests.cs` — сборка с явным parent
scope не обращается к `GameScopes.Current`.

**№14 (два разных поведения `Resolve`) — документируем.** Явно описать в
`docs/abstractions.md` и XML-doc: `GameIoC.Resolve` даёт
`InvalidOperationException` с контекстом ключа и оборачивает отсутствие
регистрации; `Scope.Resolve` бросает своё сообщение для конкретного scope.
Один общий путь не вводим (разные слои абстракции). Проверка:
`tests/GameEngine.Tests/IoCAndScopeTests.cs` — тест на оба сообщения.

**№15 (статический `GameScopes` в runtime) — делаем мелко.** Порт
`IScopeSwitcher` в `Abstractions` (`IScope Current { get; }`,
`void CurrentSet(IScope)`, `IDisposable Enter(IScope)`), реализация-адаптер
поверх `GameScopes` — в `Hosting`/`IoC`; `GameSession` и
`IoC/InSeparateScopeCommand.cs` зависят от порта. Thread-local семантика
сохраняется полностью. Проверка: `RuntimeLifecycleTests.cs` — сессия с
подменённым `IScopeSwitcher` (двойник) не обращается к статическому
`GameScopes`.

**№17 (`GameSession.Stop` не удаляет сессию из `GameMetricsRegistry`) — делаем
мелко.** В `Stop` (включая ветку терминальных статусов) вызывать
`_metricsRegistry?.Unregister(Metrics.SessionId)`; `Metrics.SetStatus` при этом
по-прежнему обновляется. Файлы: `Runtime/GameSession.cs` (или
`GameLifecycle` после №8), `Runtime/GameMetrics.cs`. Проверка:
`RuntimeLifecycleTests.cs` + `HttpTests.cs` — после `Stop` сессия исчезает из
`GameMetricsRegistry.Snapshot()`; HTTP-endpoint перестаёт возвращать метрику.

**№18 (`InMemoryGameEventSink` не потокобезопасен) — делаем мелко.** Список
подписчиков и буфер синхронизировать (`lock` вокруг изменения подписок,
`ConcurrentQueue`/`ImmutableArray` для доставки); порядок событий не меняется.
Файл: `Abstractions/GameEvent.cs`. Проверка:
`RuntimeMetricsAndConcurrencyTests.cs` — параллельная публикация из N потоков
без потерь событий и без исключений.

**№20 (`ScopeRegistrationSnapshot.Kind` всегда `"capability"`) — делаем мелко.**
`CaptureScopes` заполняет `Kind` по признаку `scope.IsRoot` (`"root"` /
`"capability"`), `Target` остаётся ключом. Файлы:
`Serialization/GameSnapshotFactory.cs`, модель — `Serialization/GameSnapshot.cs`.
Проверка: `SerializationTests.cs` — root-scope содержит `Kind = "root"`, game
scope — `"capability"`; round-trip JSON не ломается. Риск: меняется содержимое
формата — при необходимости поднять `CurrentFormatVersion` (согласовать).

**№21 (DSL-интерфейсы декоративны) — документируем.** В `docs/dsl.md` явно
написать: `IAdapterFactory.Create<T>` для DSL-интерфейсов невозможен,
их назначение — compile-time маркировка/валидация; для адаптеров нужно
использовать обычные интерфейсы движка.

**№22 (расходятся имена scope-ключей) — делаем мелко.** Привести
`docs/abstractions.md`, `docs/TZ.md`, `docs/dsl.md` к фактическим
`IoC.Scope.Current` / `IoC.Scope.Create` / `IoC.Register`; добавить ArchTest,
который грепает документацию на легаси-имена (`Scopes.Current`) — в
`tests/GameEngine.ArchTests` (есть готовый `CSharpTextScanner`/`ArchPaths`,
использовать markdown-сканер документации). Проверка: ArchTest падает на
текущих доках и проходит после правки.

## 5. Упорядоченная последовательность шагов Ш1..ШN

Общие правила: один шаг = один агент; перед шагом — `dotnet build`, после —
целевой тест; шаги, делящие файл (см. «Конфликты по файлам» в разделе 3),
строго последовательны. Внешние шаги **Ш2В/Ш3В** (находки №2 и №3) ведёт
другой агент; их нельзя запускать параллельно с шагами, трогающими
`GameEngine.sln`, `Runtime.csproj`, `Runtime/GameBuilderDslExtensions.cs`.

| Шаг | Находка | Что делаем | Файлы | Проверка | Объём |
| --- | --- | --- | --- | --- | --- |
| **Ш2В** | №2 | разделение `GameEngine.Commands` (**внешняя задача**) | `Commands/*`, `Policies.SpaceArena/*`, `Runtime.csproj`, `GameEngine.sln` | `dotnet build AdaptiveGame\GameEngine.sln` | — |
| **Ш3В** | №3 | вынос extension в `Hosting` (**внешняя задача**) | `Runtime/GameBuilderDslExtensions.cs`, `Hosting/*` | `dotnet build`, `DslTests` | — |
| **Ш1** | №4 | `CanonicalJson` + подключение в `ComputeIdempotencyKey` | `Runtime/CanonicalJson.cs` (новый), `Runtime/CommandQueue.cs` | `dotnet test … --filter FullyQualifiedName~Idempotency` | M |
| **Ш2** | №19 | FIFO-ограничение `_knownKeys` | `Runtime/CommandQueue.cs` | `dotnet test … --filter FullyQualifiedName~CommandQueue` | S |
| **Ш3** | №5 | типы исключений + предварительная проверка ключа | `IoC/GameIoC.cs`, `IoC/Scope.cs` | `dotnet test … --filter FullyQualifiedName~IoCAndScope` | S |
| **Ш4** | №1 | `IRawScope`, композиция `Scope`, снятие downcast | `Abstractions/IScope.cs`, `IoC/Scope.cs`, `IoC/GameIoC.cs`, `IoC/GameScopes.cs` | `dotnet test … --filter FullyQualifiedName~IoCAndScope`, ArchTests | M |
| **Ш5** | №6 | фабрика вне read-lock + флаг `Resolve` и ошибка `Register` | `IoC/GameIoC.cs`, `IoC/Scope.cs` | `dotnet test … --filter FullyQualifiedName~Concurrency` | M |
| **Ш6** | №11 | `IReadPropertyStrategy`/`IWritePropertyStrategy` | `Abstractions/IPropertyStrategy.cs`, `Adapters/GameItemAdapterProxy.cs` | `dotnet test … --filter FullyQualifiedName~Adapter` | S |
| **Ш7** | №9 | порты `ISnapshotSource`/`IRestorableWorld` + адаптеры | `Abstractions/Ports.cs`, `Abstractions/GameWorld.cs`, `Serialization/GameSnapshotFactory.cs`, `Serialization/SnapshotRestorer.cs`, `Runtime/GameSession.cs` | `dotnet test … --filter FullyQualifiedName~Serialization` | M |
| **Ш8** | №15 | порт `IScopeSwitcher` | `Abstractions/Ports.cs`, `Runtime/GameSession.cs`, `IoC/InSeparateScopeCommand.cs`, `IoC/GameScopes.cs` | `dotnet test … --filter FullyQualifiedName~RuntimeLifecycle` | S |
| **Ш9** | №8 | вынос `TickExecutor` и `GameLifecycle`, `GameSession` — фасад | `Runtime/GameSession.cs`, `Runtime/TickExecutor.cs` (новый), `Runtime/GameLifecycle.cs` (новый) | весь `GameEngine.Tests` (регресс без правок тестов) | L |
| **Ш10** | №7 | `WorldTransactionCommand` + контракт в доках | `Runtime/WorldTransactionCommand.cs` (новый), `Runtime/TickExecutor.cs`, `docs/TZ.md`, `README.md` | `dotnet test … --filter FullyQualifiedName~WorldTransaction` | M |
| **Ш11** | №12 | снимок/откат из `DslCommand` в декоратор | `Dsl/DslRuntime.cs`, точка сборки DSL-команд (`Hosting`) | `dotnet test … --filter FullyQualifiedName~Dsl` | M |
| **Ш12** | №13, №14 | явная фабрика scope в `Build`; документирование различий `Resolve` | `Runtime/GameBuilder.cs`, `IoC/GameScopes.cs`, `docs/abstractions.md` | `dotnet test … --filter FullyQualifiedName~Builder` | S |
| **Ш13** | №16 | кэш `MethodInfo`, разделение dispatch | `Adapters/GameItemAdapterProxy.cs` | `dotnet test … --filter FullyQualifiedName~Adapter` | S |
| **Ш14** | №17, №18, №20 | unregister при `Stop`; потокобезопасный sink; `Kind` в снимке | `Runtime/GameLifecycle.cs`/`Runtime/GameSession.cs`, `Abstractions/GameEvent.cs`, `Serialization/GameSnapshotFactory.cs`, `Serialization/GameSnapshot.cs` | `dotnet test … --filter FullyQualifiedName~Metrics`, `…~Serialization`, `…~Http` | M |
| **Ш15** | №21, №22 | документация DSL-интерфейсов и scope-ключей + ArchTest на доки | `docs/dsl.md`, `docs/abstractions.md`, `docs/TZ.md`, `tests/GameEngine.ArchTests/*` | `dotnet test AdaptiveGame\tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj` | S |
| **Ш16** | — | финальная проверка (раздел 7) + отметки статуса в `docs/solid-review.md` | `docs/solid-review.md` | весь чек-лист | S |

**Что можно параллельно:**

* Ш1 ∥ Ш3 (разные проекты), Ш6 ∥ Ш1/Ш3/Ш4 (свой файл),
  Ш13 ∥ Ш7/Ш8 (свой проект, после Ш6), Ш15 ∥ Ш14.
* Внешние Ш2В/Ш3В ∥ наши Ш1/Ш3/Ш6 (до момента правки `GameEngine.sln`).

**Что нельзя параллельно (делят файл):**

* Ш1 → Ш2 (`Runtime/CommandQueue.cs`).
* Ш3 → Ш4 → Ш5 (`IoC/GameIoC.cs`, `IoC/Scope.cs`).
* Ш4 → Ш5 → Ш8 → Ш12 (`IoC/GameScopes.cs`).
* Ш7 → Ш8 → Ш9 → Ш10 → Ш14 (`Runtime/GameSession.cs`).
* Ш6 → Ш13 (`Adapters/GameItemAdapterProxy.cs` — один файл).
* Ш10 → Ш11 (`WorldTransactionCommand` как зависимость декоратора);
  Ш11 также ждёт Ш3В (`Hosting` как точка сборки).
* Ш14 и Ш9 (`Runtime/GameSession.cs`/`GameLifecycle.cs`) — строго
  последовательно.
* Любые шаги рядом с Ш2В/Ш3В на `GameEngine.sln`, `Runtime.csproj`,
  `Runtime/GameBuilderDslExtensions.cs`.

## 6. Публичный API и затрагиваемые тесты

### 6.1. Что появляется (аддитивно)

| Новый тип/член | Проект | Назначение |
| --- | --- | --- |
| `IRawScope { object Raw { get; } }` | `Abstractions` | доступ к словарю регистраций без downcast (№1) |
| `ISnapshotSource`, `IRestorableWorld` | `Abstractions` | порты сериализации (№9) |
| `IReadPropertyStrategy`, `IWritePropertyStrategy` | `Abstractions` | разделение read/write (№11) |
| `IScopeSwitcher` | `Abstractions` | порт над thread-local `GameScopes` (№15) |
| `WorldTransactionCommand` | `Runtime` | декоратор транзакции/откат (№7, №12) |
| `GameLifecycle`, `TickExecutor` | `Runtime` | разрезание `GameSession` (№8) |
| `CanonicalJson` | `Runtime`, `internal` | канонический ключ (№4) |

### 6.2. Что меняется (потенциально ломающее)

1. **`Scope` больше не `Dictionary`.** Исчезают `Add`, индексатор, `foreach` по
   scope; `Keys` → `RegistrationKeys`. `Scope.Raw` начинает возвращать
   **словарь регистраций**, а не сам scope (сейчас `Raw => this`).
2. **`GameScopes.Root`/`Current`/`New` возвращают `IScope`** вместо `Scope`;
   код, объявлявший `Scope scope = GameScopes.Current`, ломается. `GameScopes.New`
   больше не отдаёт конкретный тип наружу.
3. **`GameIoC.RegisterInScope(IScope, …)` и `GameScopes.CurrentSetCore(IScope)`**
   принимают `IScope`, но требуют `IRawScope`: реализация без порта получает
   `ArgumentException` (раньше — `ArgumentException` про `Scope`). «Чужие»
   `IScope` теперь работают.
4. **`GameIoC.Register`/`RegisterInScope` внутри фабрики** начинают бросать
   `InvalidOperationException` с понятным текстом вместо
   `LockRecursionException` (№6).
5. **`IsMissingDependency`**: неприкладные исключения больше не маскируются под
   «dependency not registered» (№5) — сообщения `Resolve` могут отличаться.
6. **Ключи идемпотентности меняются** (№4): снимки/`KnownIdempotencyKeys`,
   полученные до рефакторинга, не совпадут с новыми ключами; при hot-migration
   старого снимка возможны повторно принятые команды. Задокументировать в
   `docs/TZ.md`; при необходимости — версия формата снимка.
7. **Окно дедупликации ограничено** `maxSize * 4` (№19): очень старая команда
   может быть принята повторно — осознанный контракт.
8. **`GameMetricsRegistry`**: сессии, остановленные через `Stop`, исчезают из
   `Snapshot()`/`Find()` (№17) → меняется ответ metrics-endpoint.
9. **`ScopeRegistrationSnapshot.Kind`** перестаёт быть константой `"capability"`
   (№20) → меняется JSON снимка.
10. **`GameItemAdapterProxy`**: dispatch property/method разделён, кэш
    `MethodInfo` (№16) — поведение наблюдаемо только по perf/текстам ошибок.
11. **`DslCommand`** перестаёт откатывать мир самостоятельно (№12): контракт
    отката переезжает в `WorldTransactionCommand` (opt-in). Для потребителей
    DSL поведение по умолчанию должно быть сохранено — если нет, это
    осознанное изменение, и его нужно отразить в `docs/dsl.md`.
12. **Контракт «ошибка правила не откатывает команду»** становится явным
    (№7): симметричный тест-«якорь» должен это фиксировать.

### 6.3. Тесты, которые придётся поправить (файлы не читались)

| Файл тестов | Почему |
| --- | --- |
| `tests/GameEngine.Tests/IoCAndScopeTests.cs` | `Scope` как словарь/конкретный тип; downcast; сообщения `Resolve`; `IRawScope`-двойник; `Register` из фабрики |
| `tests/GameEngine.Tests/RuntimeLifecycleTests.cs` | `Stop`/unregister (№17), `IScopeSwitcher` (№15), разрез `GameLifecycle`/`TickExecutor` |
| `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs` | реестр метрик после `Stop`, конкурентный `Resolve`/`Register`, потокобезопасный sink |
| `tests/GameEngine.Tests/RuleEngineTests.cs` | `Rule_failure_is_reported_and_does_not_increment_tick` остаётся «якорем» контракта; добавляется зеркальный транзакционный кейс |
| `tests/GameEngine.Tests/SpawnAndRejectionTests.cs` | ключи идемпотентности (№4), лимит `_knownKeys` (№19) |
| `tests/GameEngine.Tests/SerializationTests.cs` | порты (№9), `Kind` (№20), восстановление с новыми ключами |
| `tests/GameEngine.Tests/AdapterTests.cs` | `IReadPropertyStrategy`/`IWritePropertyStrategy` (№11), кэш `MethodInfo` (№16) |
| `tests/GameEngine.Tests/DslTests.cs` | rollback DSL через декоратор (№12) |
| `tests/GameEngine.Tests/BuilderAndCommandTests.cs` | явная фабрика scope в `Build` (№13) |
| `tests/GameEngine.Tests/HttpTests.cs` | метрики после `Stop` (№17), формат снимка (№20) |
| `tests/GameEngine.Tests/TestPolicies.cs`, `TestContracts.cs` | двойники `IScope`/`IRawScope`/`IScopeSwitcher`/`IRestorableWorld`, тестовые стратегии свойств |
| `tests/GameEngine.ArchTests/*` | запрет `as Scope`, направление зависимостей `Abstractions`, проверка имён scope-ключей в доках (№22) |
| `tests/GameEngine.Analyzers.Tests/*` | только если меняются правила анализатора (в этом плане — нет) |

## 7. Чек-лист проверки

Порядок обязателен: сначала сборка всего решения, затем тесты без сборки, затем
хосты, затем скрипт верификации.

```powershell
# 1. Сборка решения целиком (ловит ошибки графа зависимостей и Analyzers)
dotnet build AdaptiveGame\GameEngine.sln

# 2. Тесты движка (основной набор)
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --no-build

# 3. Архитектурные тесты (направление зависимостей, отсутствие downcast, доки)
dotnet test AdaptiveGame\tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj --no-build

# 4. Тесты анализаторов
dotnet test AdaptiveGame\tests\GameEngine.Analyzers.Tests\GameEngine.Analyzers.Tests.csproj --no-build

# 5. Demo-хост
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj --no-build

# 6. HTTP-хост (проверить metrics endpoint после Stop — см. №17)
dotnet run --project AdaptiveGame\src\GameEngine.Http\GameEngine.Http.csproj --no-build

# 7. Скрипт верификации репозитория
AdaptiveGame\tools\verify.ps1
```

Дополнительно (точечные фильтры по шагам):

```powershell
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --filter "FullyQualifiedName~IoCAndScope"
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --filter "FullyQualifiedName~Serialization"
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --filter "FullyQualifiedName~Concurrency"
```

Критерии готовности:

* [ ] `dotnet build AdaptiveGame\GameEngine.sln` — 0 ошибок, 0 предупреждений
      анализаторов.
* [ ] Все три тестовых проекта зелёные.
* [ ] Demo и HTTP запускаются; HTTP-ответ metrics не содержит остановленных
      сессий (ожидаемое поведение после №17).
* [ ] `AdaptiveGame\tools\verify.ps1` завершается успешно.
* [ ] ArchTest «`Abstractions` не зависит ни от чего» и ArchTest «нет
      `as Scope`/`is Scope` вне `GameScopes`» проходят.
* [ ] В `docs/solid-review.md` у выполненных находок проставлен статус.

Если какой-то из пунктов не запускался — это явно указывается в отчёте агента
(по правилам `AGENTS.md`).

## 8. Оценка объёма шагов

Шкала: **S** — до ~0.5 дня одного агента (локальная правка + тесты);
**M** — ~1–2 дня (несколько файлов/проектов, новый тип, тесты);
**L** — ~3+ дня (рефакторинг с сохранением поведения, много точек касания).

| Шаг | Находки | Объём | Почему |
| --- | --- | --- | --- |
| Ш1 | №4 | **M** | новый канонизатор + разбор типов значений + тесты на стабильность |
| Ш2 | №19 | **S** | один файл, структура данных + тест |
| Ш3 | №5 | **S** | замена фильтра + предварительная проверка |
| Ш4 | №1 | **M** | композиция `Scope`, новый порт, правки `GameIoC`/`GameScopes`, ArchTest |
| Ш5 | №6 | **M** | конкурентность: разделение чтения и вызова фабрики, флаг, тесты без дедлоков |
| Ш6 | №11 | **S** | аддитивные интерфейсы + потребители в `Adapters` |
| Ш7 | №9 | **M** | два новых порта, адаптеры, миграция `Capture`/`Restore`/`GameMigrator` |
| Ш8 | №15 | **S** | узкий порт + адаптер, правки двух потребителей |
| Ш9 | №8 | **L** | самый широкий класс, сохранение порядка событий и метрик, регресс всем набором |
| Ш10 | №7 | **M** | снимок/откат + документирование контракта + тесты |
| Ш11 | №12 | **M** | перенос кода отката, точка сборки в `Hosting` (ждёт Ш3В) |
| Ш12 | №13, №14 | **S** | аддитивная перегрузка + документация |
| Ш13 | №16 | **S** | кэш + разделение dispatch, один файл |
| Ш14 | №17, №18, №20 | **M** | три независимые мелкие правки, одна из них меняет формат снимка |
| Ш15 | №21, №22 | **S** | документация + ArchTest на доки |
| Ш16 | — | **S** | прогон чек-листа и отметки статусов |

**Итого:** 1 × L, 7 × M, 8 × S (по шагам плана, без внешних Ш2В/Ш3В). Критический
путь: **Ш7 → Ш8 → Ш9 → Ш10 → Ш11**; с ним не пересекаются Ш1/Ш2/Ш6/Ш13/Ш15 —
их можно вести параллельно другим агентом.

**Внешние шаги** (№2, №3; отдельная задача) в эту оценку не входят, но
блокируют Ш11 (нужен `Hosting` как точка сборки DSL-команд) и требуют
синхронизации по `GameEngine.sln`/`Runtime.csproj`.
