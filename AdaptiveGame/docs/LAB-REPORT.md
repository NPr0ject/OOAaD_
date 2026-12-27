# Отчёт по лабораторной работе: адаптивный игровой движок AdaptiveGame

## 1. Титул

| Поле | Значение |
|---|---|
| Дисциплина | ООАиП (объектно-ориентированный анализ и программирование) |
| Тема | «Адаптивный игровой движок» |
| Версия работы | 1.0 (состояние репозитория на дату отчёта) |
| Дата | 2026-11-29 |
| Автор | студент: ФИО и группа — *уточнить* (в документах проекта автор не указан) |
| Целевая платформа | .NET 8, C# |
| Репозиторий | <https://github.com/NPr0ject/OOAaD_> |
| Каталог проекта в репозитории | `AdaptiveGame/` |
| Внешняя зависимость | IoC преподавателя: `AdaptiveGame/lib/core.dll`, `AdaptiveGame/lib/scopes.dll` |

Проект — учебный; движок написан как демонстрация адаптируемого кода, а не как
игровой продукт. Точка входа документации — [README.md](../README.md), передача
проекта — [HANDOFF.md](../HANDOFF.md).

## 2. Цель работы и постановка задачи

Цель работы — спроектировать и реализовать игровой движок, который не содержит
знаний о конкретной игре: состав объектов, свойства, команды и правила приходят
из внешнего `.game`-файла (DSL) и policy-библиотек, а один и тот же код движка
запускает бой кораблей, бой танков и шахматную партию без перекомпиляции.
Ключевая проверка идеи — одинаковый вызов `IoC.Resolve<ICommand>("Movement", obj)`
даёт разные команды для разных игр, потому что реализация выбирается из текущего
scope, а не через `if (obj is Ship)`.

Цели в формулировке ТЗ ([docs/TZ.md](TZ.md), раздел 2) своими словами:

| ID | Цель | Как понимается в работе |
|---|---|---|
| G-01 | Описать игру внешним DSL-файлом | Файл `*.game` читается lexer/parser/validator/compiler-ом и превращается в `GameDefinition`; перекомпиляция C# не нужна |
| G-02 | Генерировать адаптеры по интерфейсам | `DispatchProxyAdapterFactory` создаёт реализацию контракта на лету, ручной класс-адаптер не пишется |
| G-03 | Поддерживать auto- и custom-стратегии свойств | По умолчанию свойство читается reflection-ом; для особых случаев подключается `IPropertyStrategy` из policy-библиотеки |
| G-04 | IoC со scope, parent-scope и thread-local | `GameIoC`/`GameScopes`/`Scope` — фасад над контейнером преподавателя; текущий scope хранится в `ThreadLocal` |
| G-05 | Одинаковый вызов `Resolve<ICommand>("Movement", obj)` | Capability регистрируется строковым ключом в game scope; game scope перекрывает root scope |
| G-06 | Сериализация состояния и перенос игры | JSON snapshot, delta, холодная и горячая миграция; сериализуются данные и описатели команд, не делегаты |
| G-07 | Покрыть ключевые сценарии тестами | xUnit-тесты, архитектурные тесты и тесты Roslyn-анализаторов; см. разделы 7–8 |

## 3. Что именно требовалось

Полное ТЗ — [docs/TZ.md](TZ.md) (990 строк). Ниже — сжатая сводка; требования
сгруппированы по смыслу, формулировки не дублируются дословно.

### 3.1. Функциональные требования (FR-01…FR-19)

**Загрузка и описание игры.**

- FR-01 — `*.game` загружается без перекомпиляции; ошибка парсера содержит
  строку и позицию; повторная загрузка другого файла в том же процессе разрешена.
- FR-02 — DSL описывает команды верхнего уровня, macro-композиции, `check`,
  вложенные команды, аргументы, локальные переменные и команды, зависящие от типа
  объекта.
- FR-03 — перемещение не обязано быть «евклидовым сдвигом»: вектор, шаг по
  клеткам, ход конём, телепорт, расход топлива, границы зоны. Ограничение зоны
  задаётся правилом/`check`, а не `if` внутри `MoveCommand`.

**Адаптеры и свойства.**

- FR-04 — `IAdapterFactory.Create<TInterface>(IGameItem)` возвращает реализацию
  интерфейса; get/set идут через accessor, методы — через команду или
  зарегистрированный обработчик; допускается `DispatchProxy` или
  `Reflection.Emit`, source generator — только как оптимизация.
- FR-05 — auto-стратегия: публичное свойство `GameItem` с тем же именем, что у
  интерфейса, читается/пишется через `PropertyInfo` с кэшем по
  `(runtime type, property name)` и поиском по базовым типам.
- FR-06 — custom-стратегия (`IPropertyStrategy`) подключается без атрибута на
  свойстве интерфейса, метаданные задаются глобально (assembly-атрибут в
  policy-библиотеке); стратегия может быть read-only и видит полный ключ.
- FR-07 — ключ строится как `<ПолноеИмяКонтракта>.<ИмяСвойства>`, а не по имени
  сгенерированного класса (оно нестабильно).
- FR-08 — наследование интерфейсов и классов `GameItem`, переопределение
  стратегии более конкретным контрактом, полиморфный вызов через базовый
  интерфейс.

**IoC и scope.**

- FR-09 — `Register`/`Resolve` по строковому ключу, значение или
  `Func<object[], object>`, поиск по текущему scope и вверх по родителям, понятная
  ошибка при отсутствии ключа и при несовпадении типа.
- FR-10 — у scope есть `Id`, `Parent`, словарь регистраций и признак `IsRoot`;
  root потокобезопасен, game scope — на игру, одинаковый ключ в дочернем scope
  перекрывает родительский.
- FR-11 — текущий scope в `ThreadLocal<IScope>`; root доступен из любого потока;
  game scope не используется двумя потоками без внешней синхронизации.
- FR-12 — `InSeparateScopeCommand` выполняет команду в чужом scope и
  восстанавливает предыдущий scope в `finally`, включая случай исключения и
  вложенные матрёшки.

**Исполнение и состояние.**

- FR-13 — игра исполняется тиками: выбрать scope, извлечь команды в
  детерминированном порядке, выполнить, применить правила, увеличить tick,
  сохранить событие/дельту, опубликовать наблюдателям. Очередь ограничена
  (`MaxQueueSize`), у команды есть `IdempotencyKey`, повторный ключ не применяется
  дважды, ошибка не ломает состояние молча.
- FR-14 — сериализуется состояние: версия формата, id и хеш `GameDefinition`,
  tick и последний `Sequence`, состояние RNG, дерево scope, объекты, очередь как
  `CommandEnvelope`, команды и стратегии как описатели. Не сериализуются
  делегаты, `Type`, `PropertyInfo`, `IServiceProvider`, UI-состояние.
- FR-15 — холодная миграция: пауза → snapshot → перенос на сервер B → загрузка
  `GameDefinition` и восстановление → продолжение с того же tick; при
  несовпадении `GameDefinitionHash` — отказ; `Sequence` продолжается.
- FR-16 — горячая миграция: snapshot + поток дельт, догон по `Sequence`, freeze,
  ack, cutover; дельты монотонны и идемпотентны, разрыв `Sequence` обнаруживается
  и требует полного snapshot.
- FR-17 — операции `Pause`, `Snapshot`, `Stop`, `Start`, `Resume`; после `Stop`
  состояние не теряется, режим перезапуска (новая игра или восстановление)
  задаётся явно.
- FR-18 — наблюдаемость: активные игры, размеры очередей, тики, число команд,
  карта thread id → scope, ошибки команд; нагрузочный сценарий — N игр
  параллельно.
- FR-19 — обязательные группы тестов: IoC, scopes, `InSeparateScopeCommand`,
  адаптеры, наследование, DSL, runtime, сериализация, миграция, конкурентность.

### 3.2. Нефункциональные требования (NFR-01…NFR-10)

| ID | Требование (кратко) |
|---|---|
| NFR-01 | SOLID: ядро не зависит от конкретной игры |
| NFR-02 | OCP: новая игра, команда, стратегия — без правки ядра |
| NFR-03 | DIP: зависимости через интерфейсы, DI в composition root |
| NFR-04 | В движке нет `if (obj is Ship)` |
| NFR-05 | Детерминированный порядок команд |
| NFR-06 | Понятные ошибки с ключом, scope и типом |
| NFR-07 | Потокобезопасность root scope; game scope — один поток/актор |
| NFR-08 | Сериализация не тащит UI и инфраструктуру в ядро |
| NFR-09 | Покрытие ключевых сценариев тестами |
| NFR-10 | Документация DSL и миграции |

### 3.3. Приёмочные сценарии (AC-01…AC-11)

| ID | Сценарий | Ожидаемый результат |
|---|---|---|
| AC-01 | Два мира, один ключ | `Resolve<ICommand>("Movement", obj)` в двух scope даёт разные команды |
| AC-02 | Шахматный конь | `KnightMove` двигает объект на `(2, 1)`, в коде движка нет `if (isKnight)` |
| AC-03 | Одинаковые имена свойств | `IShip.Velocity` и `ITank.Velocity` получают разные стратегии из-за полного ключа |
| AC-04 | Адаптер без ручного класса | `Create<IMovingObject>(item)` работает, класса `MovingObjectAdapter` в тестах нет |
| AC-05 | Наследование | стратегия `IShip.Position` перекрывает `IMovingObject.Position` |
| AC-06 | Scope-матрёшка | `InSeparateScopeCommand` возвращает исходный scope даже при исключении |
| AC-07 | Thread-local | два потока одновременно имеют разные текущие scope |
| AC-08 | Холодная миграция | snapshot с сервера A восстановлен на B, tick и sequence совпадают |
| AC-09 | Горячая миграция | snapshot + дельты, догон, cutover; повторная дельта не меняет state дважды |
| AC-10 | Сериализация не тащит сервисы | в JSON нет `Func`, `Type`, `PropertyInfo`, `IServiceProvider`, UI-полей |
| AC-11 | Очередь и дубликаты | при переполнении команда отклоняется; повторный `IdempotencyKey` не меняет состояние второй раз |

Вне объёма (ТЗ, раздел 3): аккаунты, матчмейкинг как продукт, UI/анимации, звук,
runtime-агенты и боты внутри движка, нейросети, production-сеть.

## 4. Архитектура решения

### 4.1. Проекты и ответственность

Инвариант: `GameEngine.Abstractions` не зависит ни от чего, кроме BCL. Список
получен по файлам `*.csproj` (каталоги `bin`/`obj` исключены).

| Проект | Ответственность | Ключевые типы | Зависит от |
|---|---|---|---|
| `src\GameEngine.Abstractions` | Контракты и модель мира; ни от чего не зависит | `ICommand`, `IGameItem`/`IMutableGameItem`, `GameItem`, `IGameWorld`/`GameWorld`, `IScope`, `IAdapterFactory`, `IPropertyStrategy`, `PropertyKey`, `GameDefinition`, `CommandEnvelope`, `Vector2`, `GameRandom`, `IGameRule`, порты `IMovingObject`/`IRotatingObject`/`IFueledObject`/`IArmedObject`/`IDestructibleObject`/`ITeamObject`, `ICommandResolver` | — |
| `src\GameEngine.IoC` | Тонкий фасад над `lib/core.dll` и `lib/scopes.dll` преподавателя | `GameIoC`, `GameScopes`, `Scope`, `InSeparateScopeCommand` | Abstractions + `core.dll`, `scopes.dll` |
| `src\GameEngine.Adapters` | Генерация адаптеров и стратегии свойств | `AdapterFactoryBuilder`, `DispatchProxyAdapterFactory`, `GameItemAdapterProxy`, `GameItemPropertyAccessor`, `AutoPropertyStrategy`, `PropertyStrategyRegistry` | Abstractions |
| `src\GameEngine.Commands` | Только общие команды и macro-композиции; конкретных игр нет | `MacroCommand`, `MovementCommands`, `CombatCommands`, `GameFlowCommands`, `IntentCommands`, `CreateObjectCommand`, `SpawnObjectCommand`, `DestroyObjectCommand`, `RegisterCapabilityCommand`, `NotifyCommand`, `RejectActionCommand` | Abstractions |
| `src\GameEngine.Dsl` | Язык описания игры | `DslLexer`, `DslParser`, `DslAst`, `DslCompiler`, `CompiledGame`, `DslRuntime`, `DslExceptions` | Abstractions |
| `src\GameEngine.Runtime` | Сборка игры, очередь, тики, правила, метрики | `GameBuilder`, `ObjectTypeBuilder`, `GameBuildResult`, `GameSession`, `CommandQueue`, `RuleEngine`, `GameMetrics` | Abstractions, IoC, Adapters, Commands |
| `src\GameEngine.Serialization` | Snapshot, delta, холодная и горячая миграция, host-операции | `GameSnapshot`, `GameSnapshotFactory`, `GameSnapshotSerializer`, `GameSnapshotDeltaFactory`, `SnapshotRestorer`, `GameMigrator`, `MigrationOptions`, `HotMigrationReplica`, `GameHost`, `SnapshotJson` | Abstractions, Runtime |
| `src\GameEngine.Hosting` | Интеграционный проект: связывает Runtime и DSL, чтобы Runtime не знал о языке | `GameBuilderDslExtensions` | Runtime, Dsl |
| `src\GameEngine.Policies.SpaceArena` | Policy-библиотека конкретной игры (корабли, метеориты, заправщик, матчмейкинг) | `SpawnCommands`, `DestroyShipCommand`, `MatchmakingCommands` | Abstractions, Commands |
| `src\GameEngine.Demo` | CLI-демонстрация: две игры в двух scope с одним ключом `Movement`, запуск `.game`-файлов | `Program.cs` | Abstractions, IoC, Adapters, Commands, Runtime, Hosting, Dsl, Serialization |
| `src\GameEngine.Http` | Минимальный Kestrel-хост над `GameHost`/`GameSession` | `GameHttpRuntime`, `Program.cs` | Abstractions, Adapters, Dsl, Runtime, Hosting, Serialization |
| `src\GameEngine.Analyzers` | Roslyn-анализатор правил GE0001…GE0004 (`netstandard2.0`) | `AnalyzerGate`, `ConcreteGameTypeAnalyzer`, `DslReferenceAnalyzer`, `ForLoopAnalyzer`, `StaticGameIoCUsageAnalyzer` | Roslyn (не часть графа движка) |
| `tests\GameEngine.Tests` | Модульные, интеграционные, конкурентные и migration-тесты | 122 тест-метода (`[Fact]`) | все проекты движка |
| `tests\GameEngine.ArchTests` | Архитектурные тесты: направление зависимостей, чистота ядра, ISP-разделения | 29 тест-методов | Abstractions…Serialization |
| `tests\GameEngine.Analyzers.Tests` | Тесты правил анализатора на компиляции в памяти | 27 тест-методов | Analyzers |

Итого 15 файлов `.csproj`, и все они входят в
`AdaptiveGame/GameEngine.sln`.

Замечания по фактическому состоянию (обновлено 2026-11-29):

* В `AdaptiveGame/GameEngine.sln` входят все 15 проектов: 12 из `src` и 3 из
  `tests`.
* Анализатор подключён к проектам `src` как компиляторный плагин: в
  `AdaptiveGame\src\Directory.Build.props` лежит
  `<ProjectReference ... OutputItemType="Analyzer" ReferenceOutputAssembly="false">`
  на `GameEngine.Analyzers` — это зависимость времени сборки, а не runtime.
  Severities правил GE0001/GE0002/GE0004 настраиваются в
  `AdaptiveGame\.editorconfig`, где для `tests/**`, `src/GameEngine.Demo/**` и
  `src/GameEngine.Http/**` они отключены.

### 4.2. Граф зависимостей

Стрелка читается как «зависит от»; граф построен по `*.csproj`.

```mermaid
graph LR
    ABS["GameEngine.Abstractions"]
    IOC["GameEngine.IoC"]
    ADP["GameEngine.Adapters"]
    CMD["GameEngine.Commands"]
    DSL["GameEngine.Dsl"]
    RUN["GameEngine.Runtime"]
    SER["GameEngine.Serialization"]
    HOST["GameEngine.Hosting"]
    POL["GameEngine.Policies.SpaceArena"]
    DEMO["GameEngine.Demo"]
    HTTP["GameEngine.Http"]

    IOC --> ABS
    ADP --> ABS
    CMD --> ABS
    DSL --> ABS
    RUN --> ABS
    RUN --> IOC
    RUN --> ADP
    RUN --> CMD
    SER --> ABS
    SER --> RUN
    HOST --> RUN
    HOST --> DSL
    POL --> ABS
    POL --> CMD
    DEMO --> ABS
    DEMO --> IOC
    DEMO --> ADP
    DEMO --> CMD
    DEMO --> RUN
    DEMO --> HOST
    DEMO --> DSL
    DEMO --> SER
    HTTP --> ABS
    HTTP --> ADP
    HTTP --> DSL
    HTTP --> RUN
    HTTP --> HOST
    HTTP --> SER
```

Что важно в графе:

* `Abstractions` — лист без исходящих зависимостей (проверяется
  `DependencyDirectionTests.Abstractions_depends_on_no_other_engine_project`).
* `Runtime` **не** ссылается на `Dsl`: связь вынесена в `GameEngine.Hosting`
  (проверяется `DependencyDirectionTests.Runtime_does_not_depend_on_Dsl`).
* `Commands` ссылается только на `Abstractions`, поэтому конкретная игра
  (`Ship`, `Meteor`) живёт в `Policies.SpaceArena`, а не в ядре
  (`DependencyDirectionTests.Commands_depends_only_on_abstractions`).
* `GameEngine.Analyzers` на схеме не показан: это не runtime-зависимость, а
  компиляторный плагин (`OutputItemType="Analyzer"` из `src/Directory.Build.props`).
  Тестовые проекты тоже вне графа движка.

### 4.3. Ключевая идея: один вызов — разные команды

```csharp
var command = GameIoC.Resolve<ICommand>("Movement", obj);
command.Execute();
```

Текст вызова не зависит от игры. Разные команды получаются потому, что `Resolve`
идёт от текущего (thread-local) scope вверх по цепочке родителей:

```text
Root scope (потокобезопасный)
  ├─ "Scopes.Current" / "Scopes.CurrentSet" / "Adapters.Factory"
  └─ прочие общие регистрации движка
Game scope A (игра «Starships», своя копия игры)
  ├─ parent → Root
  ├─ "Movement" → фабрика команды из DSL-файла starships.game
  └─ "Game.Objects" / "Game.Rules"
Game scope B (игра «Tanks»)
  ├─ parent → Root
  └─ "Movement" → фабрика команды из DSL-файла tanks.game
```

В scope A тот же вызов даёт команду корабля (`MoveForward` + `SpendFuel` с
проверкой `Fuel > 0`), в scope B — команду танка (`TrackMove` по
`Direction * cells.x`), в scope C — `KnightMove` с двумя `check` на шахматный ход.
Компилятор DSL создаёт регистрацию capability в game scope; game scope перекрывает
root. Поэтому добавление новой игры не требует правки ядра: в `GameEngine.Dsl`,
`GameEngine.Runtime`, `GameEngine.Adapters` нет проверок конкретных типов.

## 5. Как обеспечены принципы SOLID

Источники: [docs/solid-review.md](solid-review.md) (ревью 19.11.2026),
[docs/abstractions.md](abstractions.md), [docs/refactoring-plan.md](refactoring-plan.md).
Номера находок ниже — сквозные по `solid-review.md`.

### 5.1. S — Single Responsibility

Ответственность разделена по проектам и по типам: `GameEngine.Dsl` занимается
только языком (`DslLexer`, `DslParser`, `DslCompiler` в
`src\GameEngine.Dsl`), `GameEngine.Adapters` — только генерацией адаптеров
(`DispatchProxyAdapterFactory`, `GameItemAdapterProxy`, `AutoPropertyStrategy`),
`GameEngine.Serialization` — только состоянием и его переносом
(`GameSnapshotFactory`, `GameSnapshotSerializer`, `SnapshotRestorer`,
`GameMigrator`, `HotMigrationReplica`, `GameHost`), исполнением — `GameSession`
и `RuleEngine` в `src\GameEngine.Runtime`. `GameEngine.Hosting` появился именно
ради SRP: extension-метод `GameBuilderDslExtensions` вынесен из Runtime, чтобы
сборка DSL и исполнение не жили в одном проекте. Остаточная проблема признана
осознанно: `GameSession` пока совмещает lifecycle, очередь, tick, правила и
метрики (находка №8), поэтому в плане рефакторинга предусмотрены
`GameLifecycle` и `TickExecutor`; на дату отчёта эти типы в коде отсутствуют.

### 5.2. O — Open/Closed

Расширение идёт добавлением данных и регистраций, а не правкой ядра. Новая игра —
это новый `.game`-файл (`games\starships.game`, `games\tanks.game`,
`games\chess.game`): capability `"Movement"` описывается в файле, компилятор сам
создаёт регистрацию в game scope. Новая команда — новый класс в
`GameEngine.Commands` или новая DSL-команда; новая стратегия свойства —
`IPropertyStrategy` в policy-библиотеке (`src\GameEngine.Policies.SpaceArena`) с
assembly-атрибутом `PropertyStrategyAttribute`. В ядре при этом нет ветвлений по
типу объекта: это зафиксировано правилами GE0001/GE0002 и arch-тестами
`CorePurityTests`. Конкретные игровые команды (`SpawnShipCommand`,
`DestroyShipCommand`, `MatchmakingCommands`) вынесены из `GameEngine.Commands` в
`GameEngine.Policies.SpaceArena`, поэтому OCP перестал быть формальным.

### 5.3. L — Liskov Substitution

Контракт `ICommand` (`Execute()`) соблюдается всеми реализациями, включая
`MacroCommand`: при отказе вложенной команды `CommandRejectedException`
пробрасывается без обёртки, иначе `GameSession` публиковал бы `CommandFailed`
вместо `ActionRejected` (исправление №1 в `solid-review.md`; якорные тесты
`Macro_preserves_command_rejected_exception`,
`Session_publishes_action_rejected_for_macro_rejection` в
`tests\GameEngine.Tests\SpawnAndRejectionTests.cs` и
`BuilderAndCommandTests.cs`). Подстановка реализаций свойств обеспечена
портом `IMutableGameItem`: `AutoPropertyStrategy` и rollback в DSL работают с
интерфейсом, а не с классом `GameItem` (исправление №5). Read-only стратегии
больше не «притворяются» записываемыми: у `IPropertyStrategy` есть `CanWrite`
(исправление №6, тест
`Read_only_strategy_rejects_write_with_clear_error`). Ранее открытое нарушение
LSP закрыто (находка №1): `Scope` больше не наследует
`Dictionary<string, Func<object[], object>>`, а хранит собственный словарь
регистраций и реализует `IScope, IRawScope`
(`src\GameEngine.IoC\Scope.cs`); `GameIoC.RegisterInScope` и
`GameScopes.CurrentSetCore` принимают `IScope` и требуют `IRawScope`, поэтому
downcast `scope as Scope` (`src\GameEngine.IoC\GameIoC.cs`) убран, хотя
`App.Scopes.DependencyResolver` преподавателя по-прежнему ожидает словарь —
адаптер отдаёт его через `IRawScope.Raw`.
Дополнительно ISP применён к стратегиям свойств: `IPropertyStrategy` разделён на
`IReadPropertyStrategy` (`CanWrite`, `Read`) и `IWritePropertyStrategy`
(`Write`), появились порты `IGameItemPropertyReader`/`IGameItemPropertyWriter`
(находка №11 закрыта), тест
`AdapterTests.Read_only_strategy_implementing_only_read_interface_is_supported`.

### 5.4. I — Interface Segregation

Вместо одного «толстого» интерфейса объекта используются узкие порты из
`src\GameEngine.Abstractions\Ports.cs`: `IMovingObject` (позиция и `Move`),
`IRotatingObject`, `IFueledObject`, `IArmedObject`, `IDestructibleObject`,
`ITeamObject`. Команда движения зависит только от `IMovingObject`, а не от всего
`IGameWorld`. Чтение объекта отделено от записи: `IGameItem` — read-only,
изменение property bag идёт через `IMutableGameItem`. `ICommandResolver` —
узкий порт резолва команд для intent-команд, чтобы `GameEngine.Commands` не
зависел от статического `GameIoC` (исправление №2, правило GE0004). В
`IScope` вместо доступа к словарю добавлен `RegistrationKeys`, поэтому
`GameSnapshotFactory` не делает downcast scope к `IEnumerable<KeyValuePair<...>>`
(исправление №4). Ширина интерфейсов контролируется тестами
`SolidStructureTests.Abstractions_interfaces_have_at_most_8_members`,
`...Scope_interface_has_at_most_10_members`,
`...Documented_ISP_violations_are_fixed`,
`...Documented_ISP_violations_are_real_and_documented`.

### 5.5. D — Dependency Inversion

Зависимости направлены к `Abstractions`: `Commands → Abstractions`,
`Adapters → Abstractions`, `Dsl → Abstractions`, `Runtime → Abstractions, IoC,
Adapters, Commands`, `Serialization → Runtime`. Абстракции ничего не знают о
реализациях: `IAdapterFactory`, `IPropertyStrategy`, `ICommand`, `IScope`,
`IGameRule`, `ICommandResolver`. Сборка приложения («composition root») —
`GameBuilder` в `src\GameEngine.Runtime\GameBuilder.cs` и точки входа
`src\GameEngine.Demo\Program.cs`, `src\GameEngine.Http\Program.cs`; ядро
получает зависимости через конструкторы, а не создаёт их само. Специально
проверяемые следствия DIP: `GameEngine.Commands` не тянет IoC/Adapters
(исправление №3), `GameSession.Tick` резолвит команду через внедрённый `IScope`,
а не через статический `GameIoC` (исправление №7), `Runtime` не зависит от DSL
(находка №3, вынесена в `GameEngine.Hosting`).

### 5.6. Таблица «принцип → механизм в коде → как проверить»

| Принцип | Механизм в коде | Как проверить |
|---|---|---|
| S | Разделение по проектам: `GameEngine.Dsl` (язык), `GameEngine.Adapters` (адаптеры), `GameEngine.Serialization` (snapshot/миграция), `GameEngine.Runtime` (исполнение); `GameEngine.Hosting` вынесен из Runtime | `DependencyDirectionTests` (7 тестов, `tests\GameEngine.ArchTests\DependencyDirectionTests.cs`); `CorePurityTests.Core_sources_do_not_mention_game_specific_types` |
| O | Игра описывается `games\*.game`; capability регистрируется строковым ключом; стратегии приходят из `GameEngine.Policies.SpaceArena`; ядро не правится | `DslTests.Two_game_files_load_in_one_process_and_run_in_different_scopes`, `DslTests.Knight_dsl_validates_chess_rule_without_engine_changes`; правила GE0001/GE0002; `StableCapabilityKeysTests.Core_does_not_mention_capability_keys_declared_in_game_files` |
| L | `MacroCommand` пробрасывает `CommandRejectedException`; `IMutableGameItem` вместо конкретного `GameItem`; `IPropertyStrategy.CanWrite` | `SpawnAndRejectionTests.Macro_preserves_command_rejected_exception`, `BuilderAndCommandTests.Session_publishes_action_rejected_for_macro_rejection`, `AdapterTests.Auto_strategy_writes_to_custom_mutable_item_without_concrete_GameItem`, `AdapterTests.Read_only_strategy_rejects_write_with_clear_error` |
| I | Узкие порты `IMovingObject`/`IRotatingObject`/`IFueledObject`/`IArmedObject`/`IDestructibleObject`/`ITeamObject`; `IGameItem` (read) vs `IMutableGameItem` (write); `ICommandResolver` | `SolidStructureTests` (4 теста, включая лимиты членов интерфейсов), `AdapterTests.Custom_strategies_are_separated_by_contract_full_name`; правила GE0004 |
| D | Зависимости только к `Abstractions`; `Runtime` не ссылается на `Dsl` (есть `Hosting`); `Commands` не ссылается на IoC/Adapters; резолв через внедрённый `IScope` | `DependencyDirectionTests.Abstractions_depends_on_no_other_engine_project`, `..._Runtime_does_not_depend_on_Dsl`, `..._Commands_depends_only_on_abstractions`, `..._Engine_projects_do_not_reference_external_nuget_packages`; `StaticGameIoCUsageAnalyzerTests` |

## 6. Ключевые механизмы

### 6.1. Адаптеры `DispatchProxy` и стратегии свойств

`AdapterFactoryBuilder.Create()` собирает фабрику, `DispatchProxyAdapterFactory`
генерирует реализацию запрошенного интерфейса (`DispatchProxy`), а
`GameItemAdapterProxy` перехватывает вызовы. Свойство читается так:
интерфейс → `GameItemPropertyAccessor` → `PropertyStrategyRegistry` →
пользовательская стратегия или `AutoPropertyStrategy` (reflection по
одноимённому свойству `GameItem`, кэш `PropertyInfo` по
`(runtime type, property name)`, поиск по базовым типам).

```text
IAdapterFactory.Create<IMovingObject>(item)
        │
        ▼
DispatchProxyAdapterFactory → GameItemAdapterProxy
        │  get Position
        ▼
GameItemPropertyAccessor → PropertyKey("<Контракт>.<Свойство>")
        │
        ├─ custom IPropertyStrategy (policy-библиотека)
        └─ AutoPropertyStrategy (reflection по property bag)
```

### 6.2. Полные ключи `<Контракт>.<Свойство>`

Ключ строится по **объявленному контракту**, для которого создаётся адаптер, а не
по имени сгенерированного прокси-класса:

```text
GameEngine.Examples.IMovingObject.Position
GameEngine.Examples.IShip.Velocity
GameEngine.Examples.ITank.Velocity
```

Поэтому два разных контракта с одинаковым именем свойства `Velocity` получают
разные стратегии и разные результаты (AC-03), а если для `IShip.Position`
стратегия не задана, используется стратегия `IMovingObject.Position` (AC-05).
Если свойства нет вовсе, ошибка содержит полный ключ
(`AdapterTests.Missing_property_throws_with_full_key`).

### 6.3. DSL

Грамматика на верхнем уровне: `game`, `team`, `interface` (свойства и
`command`-объявления), `object ... implements ...` (свойства со значениями),
`command` (тело из statements), `initial` (начальный объект),
`capability "<Строка>" = <Команда>`. Типы: `Number`, `Boolean`, `String`,
`Vector2`, ссылка на объект или интерфейс; имена типов могут быть составными
(`Game.Ship`). Файл целиком разбирается в `GameDefinition`/`CompiledGame`,
порядок объявлений не важен.

Statement-ы и выражения:

* `check <условие>` — предусловие; при ложном условии команда падает с
  `CommandRejectedException`, а свойства и созданные/уничтоженные объекты
  откатываются;
* `let name = <выражение>` — локальная переменная;
* `if`/`else`;
* вызов вложенной команды — основа macro-композиции;
* `spawn "<id>": <Тип>` — создать объект объявленного типа (`ObjectCreated`),
  повторный id отклоняется;
* `destroy "<id>"` — пометить объект уничтоженным (`ObjectDestroyed`), история
  destroyed сохраняется в snapshot;
* `return` — завершить DSL-команду и пропустить оставшиеся statements;
* выражения: арифметика `+ - * /`, сравнения, логика `&& || !`, доступ к
  свойствам (`tank.Position.x`), вызовы функций (`Distance`, `Cell`),
  `Random()`/`RandomInt(min, max)` через детерминированный `GameRandom`,
  векторные литералы `(2, 1)`, скобки; параметры команд могут иметь значения по
  умолчанию (`delta: Vector2 = (1, 0)`).

Откат (rollback) выполняется и для вложенных DSL-команд, поэтому
macro-композиция не оставляет частичных изменений: это проверяет
`DslTests.Dsl_check_failure_rolls_back_object_properties` и
`DslTests.Dsl_supports_dotted_types_spawn_destroy_return_and_rollback`.

> Расхождение в документации: [docs/serialization.md](serialization.md), раздел 6,
> ранее утверждал, что `spawn`/`destroy`/`return` «зарезервированы и отклоняются
> валидатором». Фактически они реализованы (см. [docs/dsl.md](dsl.md), раздел 7.3,
> и перечисленные тесты), а валидатором отклоняется только `spawn` неизвестного
> типа (`DslTests.Spawn_with_unknown_type_is_rejected_by_validator`).
> Обновлено 2026-11-28: устаревшее утверждение из `docs/serialization.md` убрано,
> документы согласованы.

### 6.4. Builder → `InitializeGameCommand` (macro)

`GameBuilder.Build()` не мутирует мир: он возвращает `GameBuildResult`, внутри
которого лежит `InitializeGameCommand` — `MacroCommand` из шагов
«зарегистрировать capability → создать начальные объекты → `StartGameCommand` →
`ShowStartCommand`» (плюс `RegisterCommandCommand`/`CreateObjectCommand`).
Инициализацию выполняет `GameSession.Start()` в game scope. Игровые действия —
тоже macro:

```text
Move  = CheckFuel + MoveForward + SpendFuel
Shoot = CheckAmmo + SpawnProjectile + SpendAmmo
Turn  = CheckAngularVelocity + Rotate
```

Так `Move`/`Shoot`/`Turn` перестают быть монолитными методами, а `Movement` в
DSL — это имя capability, а не класс. Сценарий подтверждён тестами
`BuilderAndCommandTests.Builder_creates_macro_and_starts_game`,
`...Movement_capability_resolves_to_macro_move`.

### 6.5. Ограниченная очередь и `IdempotencyKey`

`CommandQueue` (`src\GameEngine.Runtime\CommandQueue.cs`) хранит команды как
`CommandEnvelope(Sequence, ScopeId, CommandKey, Arguments, IdempotencyKey)`:
`Sequence` монотонен для принятых команд, размер ограничен `MaxQueueSize`,
переполнение и дубликат дают отказ, а не молчаливую потерю. Повторная команда с
тем же `IdempotencyKey` не применяется дважды; ключ можно вернуть клиенту для
диагностики. Проверки: `BuilderAndCommandTests.Queue_rejects_duplicate_and_full`,
`SerializationTests.Snapshot_preserves_idempotency_history_across_restart`,
`SerializationTests.Restored_queue_continues_sequence_after_world_sequence`.
Известные ограничения (обновлено 2026-11-28): ключ считается по канонической
форме JSON — `CanonicalJson` рекурсивно сортирует ключи словарей
(`StringComparer.Ordinal`), использует инвариантные числа и различает
`int`/`double`/`float`/`decimal`, поэтому порядок ключей больше не влияет
(находка №4 закрыта). Множество известных ключей ограничено: окно дедупликации
держит `MaxSize * 4` ключей с FIFO-вытеснением, поэтому очень старая команда
может быть принята повторно — это осознанный контракт (находка №19 закрыта,
XML-doc на `CommandQueue`). Проверки:
`RuntimeMetricsAndConcurrencyTests.Idempotency_key_ignores_dictionary_key_order_including_nested`,
`...Idempotency_key_keeps_list_order_and_value_types_apart`,
`...Dedup_window_evicts_oldest_key_and_accepts_that_command_again`.

### 6.6. Правила после команды

`RuleEngine` применяет `IGameRule`, зарегистрированные через `WithRule(...)`,
**после** выполнения команды и **до** инкремента tick. Правило получает
`GameRuleContext` с миром, scope, адаптерами, событиями и выполненной командой.
Если правило бросает исключение, публикуется `RuleFailed`, tick не растёт, но
команда остаётся применённой — отката нет. Это осознанная семантика, она
зафиксирована тестами `RuleEngineTests.Rules_run_after_command_and_before_tick_increment`
и `RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick`;
транзакционный rollback вынесен в план (`WorldTransactionCommand`, находка №7).

### 6.7. Snapshot, delta, холодная и горячая миграция

Snapshot (`GameSnapshotFactory.Capture` → `GameSnapshotSerializer.ToJson`,
есть `SaveToFile`/`LoadFromFile` и async-версии) содержит `formatVersion`,
`gameId`, `gameDefinitionHash`, описание `GameDefinition`, `currentScopeId` и
дерево scope с **описателями** регистраций, `tick`, `sequence`, статус и
matchmaking, состояние RNG (`GameRandom`, алгоритм `xorshift64*`), объекты и их
свойства, уничтоженные id, привязку игроков к team-ам, известные
`IdempotencyKey` и очередь `CommandEnvelope`. Ссылка на объект в аргументах
сохраняется как `GameItemRef` с id и после восстановления снова разрешается через
мир; `Vector2` пишется с маркером `"$type": "Vector2"`.

*Холодная миграция*: сервер A ставит игру на паузу, дожидается текущей команды,
снимает snapshot; сервер B собирает сессию Builder-ом из того же
`GameDefinition`, `GameMigrator.Cold(snapshot, target)` восстанавливает объекты,
очередь и `Sequence` (нумерация продолжается, выполненные команды не повторяются).
При несовпадении `GameDefinitionHash` — отказ; аддитивное изменение свойств
разрешается явно через `GameMigrator.ColdAdditive`.

*Горячая миграция*: B получает snapshot (`HotMigrationReplica.ApplySnapshot`),
затем дельты (`ApplyDelta`), отслеживает `LastSequence`, возвращает `Duplicate`
на повторную доставку и бросает `HotMigrationGapException` при разрыве
`Sequence`, требуя полный snapshot; после cutover старый лидер останавливается и
отклоняет команды. Дельта (`GameSnapshotDeltaFactory.Create`/`Apply`) проверяет
`GameId`, `BaseDefinitionHash` и `BaseSequence`, а очередь хранит целиком, чтобы
выполненные между базой и целью команды не остались в восстановленной очереди.
Операции `Pause/Snapshot/Stop/Start/Resume` реализованы в `GameHost`.
Проверки: 22 теста в `tests\GameEngine.Tests\SerializationTests.cs`.

## 7. Автоматический контроль качества

Качество держится на четырёх независимых контурах: обычные тесты, архитектурные
тесты, Roslyn-анализатор и скрипт/CI, который прогоняет всё вместе.

### 7.1. Тесты xUnit

`tests\GameEngine.Tests\GameEngine.Tests.csproj` — основной набор: unit,
интеграционные, конкурентные и migration-тесты (команды, DSL, IoC/scope,
адаптеры, правила, lifecycle, метрики, сериализация, HTTP-фасад). Разбивка по
файлам и число тест-методов — в разделе 8. Тесты HTTP работают через
`GameHttpRuntime` без запуска Kestrel (`HttpTests.cs`).

### 7.2. Архитектурные тесты

`tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj` — проверяют не
поведение, а структуру: направление зависимостей по `*.csproj`, отсутствие
игровых типов и `is/as/typeof` в исходниках ядра, отсутствие `for` в коде
движка, «чистоту» графа snapshot (нет делегатов, reflection-типов и живых
сервисов), лимиты членов интерфейсов и стабильность capability-ключей.
Внутренние помощники лежат в `tests\GameEngine.ArchTests\Architecture\`
(`ArchPaths`, `CSharpTextScanner`, `EngineTypeGraph`, `ProjectFile`,
`SourceFile`, `AssemblyMetadataReader`).

Независимая проверка «на прочность» описана в отчёте ревьюера
[docs/reviewer-report.md](reviewer-report.md). Помимо обычного прогона
проводилась мутационная проверка: при внесении `is Ship` и цикла `for` сборка
падает с диагностиками `error GE0001`/`error GE0003`, а из 29
архитектурных тестов валятся 4. Это подтверждает, что arch-тесты и анализатор
не вырождены и действительно защищают ядро от игровой лексики и `for`.
Итог независимой проверки и статус исправлений — раздел 0 того же отчёта.

### 7.3. SOLID-анализатор

`src\GameEngine.Analyzers\GameEngine.Analyzers.csproj` — Roslyn
`DiagnosticAnalyzer` (`netstandard2.0`, `Microsoft.CodeAnalysis.CSharp` 4.8.0,
`IsRoslynComponent`). Правила описаны в [docs/analyzers.md](analyzers.md),
все четыре правила (`GE0001`…`GE0004`) настроены в `AdaptiveGame\.editorconfig`
как `severity = error`: нарушение ломает сборку, а не проходит совещательно.
Тесты правил
(`tests\GameEngine.Analyzers.Tests`) запускают анализатор на компиляции в памяти
(`CSharpCompilation.WithAnalyzers(...).GetAnalyzerDiagnosticsAsync()`) и
проверяют `Id` диагностики: на каждое правило есть срабатывающий и молчащий
сценарий. Анализатор не поставляет `CodeFixProvider` — замена `for` на
`foreach`/LINQ неоднозначна и делается вручную.

Таблица «правило → что ловит»:

| ID | Что ловит | Область | Severity |
|---|---|---|---|
| GE0001 | Конкретный игровой тип в ядре: `x is Ship`, `x as Ship`, `(Ship)x`, `typeof(Ship)`, `x.GetType() == typeof(Ship)`, patterns (`is Ship s`, `is not Ship`, `case Ship:`). Список по умолчанию: `Ship`, `Starship`, `Tank`, `Knight`, `Meteor`, `FuelTruck`, `Projectile`, `ChessPiece` | namespace `GameEngine.Abstractions`, `.Commands`, `.Runtime`, `.Adapters`, `.IoC`, `.Dsl`, `.Serialization` | error |
| GE0002 | `using GameEngine.Dsl...` (`using`, `using static`, alias) там, где зависимость от DSL запрещена | `GameEngine.Abstractions`, `.Commands`, `.Runtime`, `.Adapters`, `.IoC` | error |
| GE0003 | Инструкция `for` в коде движка (нужны LINQ/`foreach`; `while` разрешён) | весь `GameEngine.*`, кроме тестов | error |
| GE0004 | Статическое обращение к `GameEngine.IoC.GameIoC` из команд | `GameEngine.Commands.*` | error |

Namespace-ы с сегментом `Tests`/`Test` исключены из всех правил; в
`GameEngine.Policies.SpaceArena` и `GameEngine.Demo` правило GE0001 не действует,
потому что конкретная игра живёт именно там.

### 7.4. Скрипт `tools\verify.ps1`

`AdaptiveGame\tools\verify.ps1` прогоняет пять шагов и печатает итог
«OK/FAIL» по каждому:

| Шаг | Что делает |
|---|---|
| 1/5 | `dotnet build GameEngine.sln` — ожидается 0 warnings, 0 errors; шаг — блокирующий контроль SOLID: при `severity = error` диагностики `GE0001`…`GE0004` ломают сборку, и шлюз падает на любом предупреждении или диагностике `GE****` (обойти можно только явным ключом `-AllowWarnings`) |
| 2/5 | `dotnet test` по каждому тестовому проекту, найденному в `tests/` (обход через `Get-ChildItem`, без `for`) |
| 3/5 | `dotnet run GameEngine.Demo` без аргументов — две игры в двух scope с одним ключом `Movement` |
| 4/5 | `dotnet run GameEngine.Demo` по каждому `games\*.game` |
| 5/5 | HTTP smoke: поднимается `GameEngine.Http` на порту и проверяются endpoints; шаг можно отключить флагом (`-SkipHttp`) |

### 7.5. CI-workflow

`AdaptiveGame\tools\github-workflows\adaptive-game-ci.yml` (файл подготовлен, но
должен лежать в `.github/workflows/` корня репозитория — GitHub читает только
этот каталог; на дату отчёта каталога `.github` нет). Job `build-and-test`:
`windows-latest`, `actions/setup-dotnet@v4` с `8.0.x`, затем restore, build в
`Release`, **SOLID gate** (повторный build и поиск `GE\d{4}` в выводе;
при находках — `exit 1`), тесты по каждому проекту из `tests/` и demo smoke
(демо без аргументов + прогон всех `games/*.game`). Триггеры: push в
`adaptive/develop` и `stage/**`, pull request в `adaptive/develop` и `main`,
`workflow_dispatch`.

## 8. Результаты проверок

Актуальный финальный прогон — **2026-12-28** (раздел 8.4): 326 + 29 + 27 =
**382** теста, 0 warnings, счётчик ветвлений 82 ≤ 99,
`verify.ps1` — «Все проверки пройдены: 15». Ниже — более ранние прогоны,
оставлены как история.

Числа первого прогона — результат прогона **2026-11-29**: `dotnet build
AdaptiveGame\GameEngine.sln` дал 0 warnings и 0 errors, тесты — 122 + 29 + 27 =
**178** пройдено, 0 пропущено (`[Theory]`/`[InlineData]` — 0, поэтому число
атрибутов равно числу тест-кейсов). `pwsh -File AdaptiveGame\tools\verify.ps1`
несколько раз подряд завершался строкой «Все проверки пройдены: 9» без
«плавающих» падений.

### 8.1. Команда → ожидаемый результат

| Команда | Ожидаемый результат |
|---|---|
| `dotnet build AdaptiveGame\GameEngine.sln` | 0 warnings, 0 errors (число проектов в solution — 15: 12 в `src`, 3 в `tests`) |
| `dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj --no-build` | 326 пройдено, 0 падений, 0 пропущено |
| `dotnet test AdaptiveGame\tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj --no-build` | 29 пройдено, 0 падений, 0 пропущено |
| `dotnet test AdaptiveGame\tests\GameEngine.Analyzers.Tests\GameEngine.Analyzers.Tests.csproj --no-build` | 27 пройдено (правила GE0001…GE0004), 0 падений |
| `dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj` | две игры в разных scope; `ship-1` сдвигается на `(2, 0)` и теряет топливо, `tank-1` — на `(0, 1)`; `IntentMove` принят, tick = 1 |
| `dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj -- run --file AdaptiveGame\games\starships.game` | `Loaded 'Starships'`, `ship-1 (Starship) position=(0, 0)`, уникальных scope — 1 |
| `... -- run --file AdaptiveGame\games\starships.game --file AdaptiveGame\games\tanks.game` | две игры, `Loaded games: 2; unique scopes: 2` |
| `AdaptiveGame\tools\verify.ps1` | пять шагов OK: сборка решения, три тестовых проекта, demo без аргументов, demo по каждому `games/*.game` (9 файлов), HTTP smoke (`/api/health`, `/api/state`, `POST /api/commands`, `POST /api/tick`, `GET /api/snapshot`, `POST /api/stop`) — «Все проверки пройдены: 15» |

### 8.2. Число тест-методов по файлам (исторические замеры, 2026-11-28)

Два замера: первый — сразу после начала работы над отчётом, второй — через
несколько минут; файлы тестов в это время правил другой агент (по времени
изменения: `RuntimeLifecycleTests.cs` 22:50, `CorePurityTests.cs` 22:54,
`TempProbe.cs` 22:54), поэтому числа — снимок, а не константа.

| Файл | 1-й замер | 2-й замер |
|---|---:|---:|
| `tests\GameEngine.Tests\AdapterTests.cs` | 10 | 10 |
| `tests\GameEngine.Tests\BuilderAndCommandTests.cs` | 10 | 10 |
| `tests\GameEngine.Tests\DslTests.cs` | 16 | 16 |
| `tests\GameEngine.Tests\HttpTests.cs` | 3 | 3 |
| `tests\GameEngine.Tests\IoCAndScopeTests.cs` | 9 | 9 |
| `tests\GameEngine.Tests\RuleEngineTests.cs` | 2 | 2 |
| `tests\GameEngine.Tests\RuntimeLifecycleTests.cs` | 3 | 3 |
| `tests\GameEngine.Tests\RuntimeMetricsAndConcurrencyTests.cs` | 2 | 2 |
| `tests\GameEngine.Tests\SerializationTests.cs` | 22 | 22 |
| `tests\GameEngine.Tests\SpawnAndRejectionTests.cs` | 4 | 4 |
| `tests\GameEngine.Tests\TempProbe.cs` (появился в ходе работы; похоже на временный файл-зонд) | — | 1 |
| **Итого `GameEngine.Tests`** | **81** | **82** |
| `tests\GameEngine.ArchTests\CorePurityTests.cs` | 1 | 5 |
| `tests\GameEngine.ArchTests\DependencyDirectionTests.cs` | 6 | 8 |
| `tests\GameEngine.ArchTests\IoContainerTests.cs` | 2 | 2 |
| `tests\GameEngine.ArchTests\NoForLoopTests.cs` | 1 | 2 |
| `tests\GameEngine.ArchTests\SerializationPurityTests.cs` | 3 | 3 |
| `tests\GameEngine.ArchTests\SolidStructureTests.cs` | 3 | 4 |
| `tests\GameEngine.ArchTests\StableCapabilityKeysTests.cs` | 1 | 2 |
| **Итого `GameEngine.ArchTests`** | **17** | **26** |
| `tests\GameEngine.Analyzers.Tests\ConcreteGameTypeAnalyzerTests.cs` | 8 | 8 |
| `tests\GameEngine.Analyzers.Tests\DslReferenceAnalyzerTests.cs` | 7 | 7 |
| `tests\GameEngine.Analyzers.Tests\ForLoopAnalyzerTests.cs` | 6 | 6 |
| `tests\GameEngine.Analyzers.Tests\StaticGameIoCUsageAnalyzerTests.cs` | 6 | 6 |
| **Итого `GameEngine.Analyzers.Tests`** | **27** | **27** |

Сверка с документами (обновлено 2026-11-29): `README.md`, `docs/solid-review.md`,
`HANDOFF.md` и `docs/traceability.md` приведены к текущему прогону — 122
(`GameEngine.Tests`) + 29 (`GameEngine.ArchTests`) + 27
(`GameEngine.Analyzers.Tests`) = **178** тестов. `[Theory]`/`[InlineData]` — 0,
поэтому число атрибутов равно числу тест-кейсов. Оба замера в таблице выше —
история промежуточных состояний (в них 81/82 и 17/26); актуальная разбивка
`GameEngine.Tests` по файлам после последнего раунда исправлений не
пересчитывалась — достоверны только итоги (122/29/27).

### 8.3. Замер 2026-11-28 после рефакторинга (история)

| Файл | `[Fact]` |
|---|---:|
| `tests\GameEngine.Tests\SerializationTests.cs` | 22 |
| `tests\GameEngine.Tests\DslTests.cs` | 19 |
| `tests\GameEngine.Tests\AdapterTests.cs` | 14 |
| `tests\GameEngine.Tests\IoCAndScopeTests.cs` | 14 |
| `tests\GameEngine.Tests\BuilderAndCommandTests.cs` | 12 |
| `tests\GameEngine.Tests\WorldTransactionTests.cs` | 7 |
| `tests\GameEngine.Tests\RuntimeMetricsAndConcurrencyTests.cs` | 6 |
| `tests\GameEngine.Tests\SpawnAndRejectionTests.cs` | 4 |
| `tests\GameEngine.Tests\HttpTests.cs` | 3 |
| `tests\GameEngine.Tests\RuntimeLifecycleTests.cs` | 3 |
| `tests\GameEngine.Tests\RuleEngineTests.cs` | 2 |
| **Итого `GameEngine.Tests`** | **106** |
| `tests\GameEngine.ArchTests\DependencyDirectionTests.cs` | 10 |
| `tests\GameEngine.ArchTests\CorePurityTests.cs` | 5 |
| `tests\GameEngine.ArchTests\SolidStructureTests.cs` | 5 |
| `tests\GameEngine.ArchTests\SerializationPurityTests.cs` | 3 |
| `tests\GameEngine.ArchTests\IoContainerTests.cs` | 2 |
| `tests\GameEngine.ArchTests\NoForLoopTests.cs` | 2 |
| `tests\GameEngine.ArchTests\StableCapabilityKeysTests.cs` | 2 |
| **Итого `GameEngine.ArchTests`** | **29** |
| `tests\GameEngine.Analyzers.Tests\ConcreteGameTypeAnalyzerTests.cs` | 8 |
| `tests\GameEngine.Analyzers.Tests\DslReferenceAnalyzerTests.cs` | 7 |
| `tests\GameEngine.Analyzers.Tests\ForLoopAnalyzerTests.cs` | 6 |
| `tests\GameEngine.Analyzers.Tests\StaticGameIoCUsageAnalyzerTests.cs` | 6 |
| **Итого `GameEngine.Analyzers.Tests`** | **27** |
| **Всего** | **162** |

Промежуточный файл-зонд `tests\GameEngine.Tests\TempProbe.cs` из второго замера
в финальном состоянии удалён.

### 8.4. Финальный прогон (2026-12-28)

| Проверка | Результат |
|---|---|
| `dotnet build AdaptiveGame\GameEngine.sln -c Release` | 0 warnings, 0 errors; диагностик `GE****` — 0 |
| `GameEngine.Tests` | **326** пройдено, 0 пропущено |
| `GameEngine.ArchTests` | **29** пройдено, 0 пропущено |
| `GameEngine.Analyzers.Tests` | **27** пройдено, 0 пропущено |
| **Всего** | **382** теста; `[Fact]`/`[Theory]`/`[InlineData]` — без параметризации, число тестов равно числу пройденных кейсов |
| Счётчик ветвлений (`if`/`?:`/`switch` в `AdaptiveGame/src`) | **82** (бюджет 99, шлюз CI — 99) |
| `pwsh -File AdaptiveGame\tools\verify.ps1` | «Все проверки пройдены: 15»: сборка, три тестовых проекта, demo без аргументов, demo по каждому из `games/*.game` (arena-fire, chess, movement-free, movement-heading, movement-maneuver, movement-paid, movement-tracks, starships, tanks), HTTP smoke (`/api/health`, `/api/state`, `POST /api/commands`, `POST /api/tick`, `GET /api/snapshot`, `POST /api/stop`) |

Число тестов выросло со 178 до 382 за этапы 2–5 плана (матч-изоляция,
валидация DSL, league-scopes, атомарные события, передача и миграция матча
между воркерами), конспект-паритета (PR #46), эксплуатационных механизмов
сервера (PR #47: аккаунты, heartbeat, cleanup, graceful drain), арены
(PR #48: лента событий, насос тиков, идемпотентный авто-тик) и кинематики
(PR #49: инерция, фитиль снарядов, попадания). Разбивка по файлам для
последних приращений не пересчитывалась — достоверны итоги прогона.

### 8.5. Исторический прогон (2026-11-29)

| Проверка | Результат |
|---|---|
| `dotnet build AdaptiveGame\GameEngine.sln` | 0 warnings, 0 errors |
| `GameEngine.Tests` | **122** пройдено, 0 пропущено |
| `GameEngine.ArchTests` | **29** пройдено, 0 пропущено |
| `GameEngine.Analyzers.Tests` | **27** пройдено, 0 пропущено |
| **Всего** | **178** тестов; `[Fact]` — 178, `[Theory]` — 0 |
| `pwsh -File AdaptiveGame\tools\verify.ps1` | «Все проверки пройдены: 9», несколько прогонов подряд без «плавающих» падений |

Число тестов выросло со 162 до 178 после последнего раунда исправлений:
связывание аргументов команды по объявленному порядку параметров, блокирующий
SOLID-контроль (`GE0001`…`GE0004` = `error`), содержательный ISP-тест
`IGameWorld`, отказ от глобального лока в `GameIoC`, глубокий откат значений
`StateSnapshotCopier`, вынос игровой лексики (`ShootProjectileCommand` в
`GameEngine.Policies.SpaceArena`), счёт метрик без двойного учёта и порт
`IRestorableWorldState`.

## 9. Ограничения и осознанные компромиссы

Источники: [docs/solid-review.md](solid-review.md) (разделы 4–5),
[docs/refactoring-plan.md](refactoring-plan.md), [docs/ioc.md](ioc.md),
[HANDOFF.md](../HANDOFF.md), [docs/serialization.md](serialization.md).

Что не делается и почему:

1. **Свой IoC-контейнер не пишется.** Используется IoC преподавателя
   (`lib\core.dll`, `lib\scopes.dll`) как есть, через фасад `GameEngine.IoC`.
   Компромисс снят частично: `Scope` больше не наследует
   `Dictionary<string, Func<object[], object>>`, а хранит собственный словарь
   регистраций и реализует `IScope, IRawScope`; `GameIoC.RegisterInScope` и
   `GameScopes.CurrentSetCore` принимают `IScope` и требуют `IRawScope`, downcast
   `scope as Scope` убран (находка №1 закрыта). `GameScopes.Root/Current/New/Enter`
   возвращают `IScope`.
2. **Часть плана рефакторинга выполнена, часть — нет.** Сделаны: вынос игровых
   команд в `GameEngine.Policies.SpaceArena` (№2), вынос интеграции с DSL в
   `GameEngine.Hosting` — `Runtime` больше не ссылается на `Dsl` (№3),
   канонический `CanonicalJson` для `IdempotencyKey` (№4), структурная проверка
   missing dependency вместо поиска по тексту исключения (№5), вызов фабрик вне
   глобального read-lock — путь совместимости больше не удерживает глобальный лок
   при вызове чужого контейнера (`InvokeForeignContainer` со счётчиком глубины
   разрешения; `Register`/`RegisterInScope` из тела фабрики дают понятный
   `InvalidOperationException` вместо `LockRecursionException`) (№6), разделение
   `IPropertyStrategy` на
   `IReadPropertyStrategy`/`IWritePropertyStrategy` и порты
   `IGameItemPropertyReader`/`IGameItemPropertyWriter` (№11), ISP-разделение
   `IGameWorld` (№10), `AdapterPropertyDispatcher`/`AdapterMethodDispatcher` с
   кэшем `MethodInfo` (№16), снятие остановленной сессии с учёта метрик (№17),
   ограничение окна ключей (№19), `ScopeRegistrationSnapshot.Kind` = `root`/
   `capability` (№20).
   Не сделаны (осталось): разрезание `GameSession` на `GameLifecycle`/
   `TickExecutor` (№8), порты сериализации `ISnapshotSource`/`IRestorableWorld`
   (№9 — частично: downcast `world is GameWorld` убран на пути транзакции, в
   `GameEngine.Abstractions` введён узкий порт `IRestorableWorldState` на 1 член,
   который реализует `GameWorld` и от которого зависит
   `WorldTransactionCommand`; портов для сериализации по-прежнему нет),
   перевод DSL на транзакционный декоратор (№12 — `WorldTransactionCommand`
   реализован, но `DslCommand` сохраняет свой снимок/откат), явная фабрика scope
   в `Build()` (№13), единое поведение `Resolve` (№14), порт `IScopeSwitcher`
   (№15), синхронизация `InMemoryGameEventSink` (№18), явное описание
   декоративных DSL-интерфейсов (№21), единые имена scope-ключей в документации
   (№22). Отсутствуют в коде: `GameLifecycle`, `TickExecutor`, `IScopeSwitcher`,
   `ISnapshotSource`, `IRestorableWorld`.
3. **Окно дедупликации ограничено** (находка №19 закрыта осознанным контрактом).
   Множество известных `IdempotencyKey` вытесняется по FIFO с размером
   `MaxSize * 4`; очень старая команда теоретически может быть принята повторно.
   Это компромисс ради ограничения памяти, зафиксированный в XML-doc
   `CommandQueue`.
4. **Нетранзакционность по умолчанию.** Ошибка `IGameRule` не откатывает уже
   выполненную команду: команда применена, tick не увеличен, опубликован
   `RuleFailed`. Семантика зафиксирована контрактом (FR-13 в [docs/TZ.md](TZ.md))
   и тестом-якорем
   `RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick`;
   транзакционный режим включается явно через
   `GameBuilder.WithTransactionalRules()` и реализуется декоратором
   `WorldTransactionCommand`, который снимает снимок мира и очередей и
   откатывает его при исключении (находка №7 закрыта, №12 частично). Откат
   значений свойств стал глубоким: `StateSnapshotCopier` (`GameEngine.Runtime`)
   рекурсивно копирует массивы, `IList`, `IDictionary` и `IEnumerable`, включая
   вложенные, сохраняя тип и `Comparer`, а при восстановлении записывает копии;
   произвольные пользовательские мутабельные объекты при этом копируются по
   ссылке — ограничение зафиксировано в XML-doc. Метрики,
   опубликованные события и внешние side effects не откатываются: снимок мира не
   может быть полным по определению, поэтому границы транзакции оговорены явно.
5. **Сериализуются описатели, а не сервисы.** Делегаты, `Type` без
   assembly-qualified имени, `PropertyInfo`, `IServiceProvider` и UI-состояние в
   JSON не попадают; scope-регистрации сохраняются как описатели ключей, а
   фабрики пересоздаёт Builder из `GameDefinition`. При несовпадении
   `GameDefinitionHash` миграция по умолчанию отказывает; аддитивное изменение
   свойств разрешается только явным `GameMigrator.ColdAdditive`.
6. **`IGameWorld` разделён (находка №10 закрыта).** Мир разбит на `IGameState`,
   `IGameObjectStore`, `IDestroyedObjectSet`, `IMatchmakingState`, `IRandomState`;
   `IGameWorld` остался агрегатом-наследником для совместимости.
   `GameRuleContext` отдаёт правила узкими видами `State`/`Objects`/`Destroyed`/
   `Matchmaking`/`RandomState`, `GameCommandContext` держит `ObjectStore`/
   `DestroyedObjects`/`RandomState`. Архитектурный ISP-тест стал содержательным:
   счёт членов интерфейса учитывает унаследованные, узкие порты ограничены
   8 членами, а `IGameWorld` обязан не иметь собственных объявленных членов и
   наследовать ровно документированные 5 портов; пустой белый список и два
   вырожденных теста удалены, добавлен self-check на синтетическом интерфейсе
   из 9 членов.
7. **DSL-интерфейсы декоративны.** Объявленный в `.game`-файле `interface`
   описывает контракт для документации и валидатора, но
   `IAdapterFactory.Create<T>` по нему невозможен — C#-интерфейсы подключаются на
   уровне Adapters/Hosting (находка №21).
8. **DSL v0 ограничен** ([docs/dsl.md](dsl.md), раздел 13): нет пользовательских
   функций кроме команд, нет циклов, нет сетевого DSL и асинхронных команд, нет
   hot-reload во время игры, один файл — одна игра.
9. **Не в объёме по ТЗ:** аккаунты, авторизация, рейтинги, матчмейкинг как
   продукт, UI/анимации/звук, баланс конкретной игры, runtime-агенты и боты
   внутри движка, нейросети, production-сеть. HTTP-хост — отладочный, не продукт.
10. **Организационные ограничения:** git-коммиты в рамках работы не создавались,
    [docs/git-strategy.md](git-strategy.md) — только план истории и веток;
    CI-workflow лежит в `tools\github-workflows\`, а не в `.github/workflows/`;
    автор работы в документах проекта не указан. Обновлено 2026-11-29: все 15
    проектов (включая `GameEngine.Analyzers`, `GameEngine.ArchTests` и
    `GameEngine.Analyzers.Tests`) входят в `GameEngine.sln`, а анализатор
    подключён к `src` через `OutputItemType="Analyzer"` в
    `src\Directory.Build.props`.

## 10. Вывод

В работе получился не игровой проект, а адаптивный игровой движок: правила и
состав объектов приходят из `games\starships.game`, `games\tanks.game` и
`games\chess.game`, а один и тот же бинарник загружает любой из них и запускает
игру в отдельном scope без перекомпиляции. Ключевая идея подтверждена: вызов
`GameIoC.Resolve<ICommand>("Movement", obj)` одинаков для корабля, танка и
шахматного коня, а конкретная команда выбирается из текущего scope. В ядре нет
`if (obj is Ship)`: это проверяется правилами GE0001/GE0002 и архитектурными
тестами.

Главное отличие от прошлого семестра: раньше была игра с жёстко зашитыми
правилами (`SpaceArena` — матч, корабли, снаряды, награды внутри кода), и любое
изменение поведения означало правку и пересборку. Теперь реализован движок,
который играет `.game`-файл: игровые правила можно заменить, не трогая ядро.
Дополнительно появились механизмы, которых раньше не было: генерация адаптеров
через `DispatchProxy` со стратегиями свойств и полными ключами
`<Контракт>.<Свойство>`, Builder, собирающий `InitializeGameCommand` как
`MacroCommand`, ограниченная очередь команд с `IdempotencyKey`, правила после
команды, snapshot/delta, холодная и горячая миграция, а также четыре контура
автоматического контроля: тесты xUnit, архитектурные тесты,
SOLID-анализатор GE0001…GE0004 и скрипт `tools\verify.ps1` вместе с CI-workflow.

Что осталось: доделать оставшуюся часть плана рефакторинга (разделы 9.2 и 9.4 в
[docs/refactoring-plan.md](refactoring-plan.md)) — разрезать `GameSession` (№8),
ввести порты `ISnapshotSource`/`IRestorableWorld` (№9), перевести DSL на
`WorldTransactionCommand` (№12), убрать скрытую зависимость `Build()` от
thread-local scope (№13), унифицировать поведение `Resolve` (№14), ввести
`IScopeSwitcher` (№15), синхронизировать `InMemoryGameEventSink` (№18), описать
декоративные DSL-интерфейсы (№21) и свести имена scope-ключей в документации
(№22); положить CI-workflow в `.github/workflows/`. Финальный прогон
`dotnet build`/`dotnet test` выполнен 2026-11-29: 0 warnings, 0 errors, 178 тестов
(122 + 29 + 27).

## 11. Приложение: файлы проекта и запуск

### 11.1. Состав проекта

```text
AdaptiveGame/
├─ GameEngine.sln                  solution (15 проектов: 12 src + 3 tests)
├─ README.md                       обзор и запуск
├─ HANDOFF.md                      передача проекта
├─ AGENTS.md (в корне workspace)   правила работы агентов
├─ .editorconfig                   severities GE0001..GE0004 и настройки стиля
├─ games/
│  ├─ starships.game               корабль: движение + расход топлива
│  ├─ tanks.game                   танк: движение по Direction TrackSpeed
│  └─ chess.game                   конь: два check на ход (2, 1)
├─ lib/                            core.dll, scopes.dll (IoC преподавателя)
├─ docs/                           TZ.md, dsl.md, abstractions.md, serialization.md,
│                                  ioc.md, implementation-plan.md, analyzers.md,
│                                  solid-review.md, refactoring-plan.md,
│                                  git-strategy.md, ai-agents.md, repo-reuse.md,
│                                  traceability.md, LAB-REPORT.md (этот отчёт),
│                                  onboarding.md
├─ src/
│  ├─ GameEngine.Abstractions/     контракты, GameItem, GameWorld, GameDefinition
│  ├─ GameEngine.IoC/              GameIoC, GameScopes, Scope, InSeparateScopeCommand
│  ├─ GameEngine.Adapters/         DispatchProxy-адаптеры и стратегии свойств
│  ├─ GameEngine.Commands/         общие команды и macro-композиции
│  ├─ GameEngine.Dsl/              lexer, parser, validator, compiler, runtime
│  ├─ GameEngine.Runtime/          GameBuilder, GameSession, CommandQueue, RuleEngine
│  ├─ GameEngine.Serialization/    snapshot, delta, миграция, GameHost
│  ├─ GameEngine.Hosting/          связка Runtime + Dsl
│  ├─ GameEngine.Policies.SpaceArena/  policy-библиотека конкретной игры
│  ├─ GameEngine.Demo/             CLI-демонстрация
│  ├─ GameEngine.Http/             минимальный Kestrel-хост
│  └─ GameEngine.Analyzers/        Roslyn-правила GE0001..GE0004
├─ tests/
│  ├─ GameEngine.Tests/            122 тест-метода
│  ├─ GameEngine.ArchTests/        29 архитектурных тестов
│  └─ GameEngine.Analyzers.Tests/  27 тестов анализатора
└─ tools/
   ├─ verify.ps1                   скрипт верификации (5 шагов)
   ├─ publish-history.ps1          сборка истории коммитов по этапам
   └─ github-workflows/adaptive-game-ci.yml   CI-workflow
```

### 11.2. Как запустить

```powershell
# сборка решения
dotnet build AdaptiveGame\GameEngine.sln

# тесты (основной набор, архитектурные, анализатор)
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj
dotnet test AdaptiveGame\tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj
dotnet test AdaptiveGame\tests\GameEngine.Analyzers.Tests\GameEngine.Analyzers.Tests.csproj

# демо: две игры в двух scope с одним ключом Movement
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj

# запуск конкретного файла игры
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj -- run --file AdaptiveGame\games\starships.game

# две игры в одном процессе (каждая в своём scope)
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj -- run --file AdaptiveGame\games\starships.game --file AdaptiveGame\games\tanks.game

# минимальный HTTP-хост
dotnet run --project AdaptiveGame\src\GameEngine.Http\GameEngine.Http.csproj -- --file AdaptiveGame\games\starships.game --urls http://127.0.0.1:5099

# скрипт верификации репозитория (из каталога AdaptiveGame)
AdaptiveGame\tools\verify.ps1
```

Endpoints HTTP-хоста: `GET /api/state`, `POST /api/commands`, `POST /api/tick`,
`POST /api/pause`, `POST /api/resume`, `GET /api/snapshot`, `POST /api/stop`.
