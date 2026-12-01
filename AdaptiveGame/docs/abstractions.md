# Карта абстракций

Документ показывает, из каких частей состоит движок и как они связаны. Это не
финальная диаграмма классов, а карта ответственностей и зависимостей.

Открыть визуальную версию в Obsidian: [abstractions.canvas](abstractions.canvas).

---

## 1. Общая картина

```mermaid
flowchart LR
    subgraph DSL["Входной слой"]
        F["*.game<br/>DSL-файл"]
        L["Lexer"]
        P["Parser"]
        V["Validator"]
        C["Compiler"]
    end

    subgraph DEF["Определение игры"]
        GD["GameDefinition<br/>teams / objects / commands / rules / capabilities"]
    end

    subgraph RUNTIME["Исполнение"]
        GS["GameSession"]
        TICK["TickLoop"]
        Q["CommandQueue<br/>CommandEnvelope + Sequence"]
        RULE["DSL check / policy rules"]
        STATE["GameState<br/>objects / tick / rng"]
        CMD["ICommand<br/>Execute()"]
    end

    subgraph IOC["IoC и Scope"]
        IOCF["IoC<br/>Register / Resolve"]
        SROOT["Root Scope<br/>thread-safe"]
        SGAME["Game Scope<br/>per session"]
        TL["ThreadLocal&lt;IScope&gt;"]
        MAT["InSeparateScopeCommand"]
    end

    subgraph ADAPTERS["Адаптеры и стратегии"]
        AF["IAdapterFactory<br/>Create&lt;T&gt;(item)"]
        PROXY["Dynamic Proxy<br/>DispatchProxy / Reflection.Emit"]
        ACC["IGameItemPropertyAccessor"]
        AUTO["AutoStrategy<br/>reflection"]
        POL["Policy Library<br/>global attributes"]
        KEY["PropertyKey<br/>FullName.Property"]
    end

    subgraph SERIAL["Сериализация и миграция"]
        SNAP["Snapshot<br/>state + scopes + queue"]
        DELTA["Delta<br/>sequence"]
        MIG["Migration<br/>cold / hot"]
        SRV["Server A / Server B"]
    end

    F --> L --> P --> V --> C --> GD
    GD --> GS
    GD --> SGAME
    GS --> TICK
    TICK --> Q
    TICK --> RULE
    TICK --> STATE
    Q --> CMD
    CMD --> IOCF
    IOCF --> SROOT
    IOCF --> SGAME
    SROOT --> TL
    SGAME --> TL
    SGAME --> MAT
    CMD --> AF
    AF --> PROXY
    PROXY --> ACC
    ACC --> AUTO
    ACC --> POL
    ACC --> KEY
    STATE --> SNAP
    Q --> SNAP
    SGAME --> SNAP
    SNAP --> MIG
    DELTA --> MIG
    MIG --> SRV
```

---

## 2. Абстракции ядра

```mermaid
classDiagram
    direction LR

    class IGameItem {
        <<interface>>
        +string Id
        +string Type
        +IReadOnlyDictionary~string,object~ Properties
    }

    class ICommand {
        <<interface>>
        +Execute() void
    }

    class IScope {
        <<interface>>
        +string Id
        +IScope? Parent
        +bool IsRoot
        +Resolve(string key, object[] args) object
    }

    class IAdapterFactory {
        <<interface>>
        +Create~T~(IGameItem item) T
    }

    class IPropertyStrategy {
        <<interface>>
    }

    class IReadPropertyStrategy {
        <<interface>>
        +bool CanWrite
        +Read(IGameItem item, PropertyKey key) object
    }

    class IWritePropertyStrategy {
        <<interface>>
        +Write(IGameItem item, PropertyKey key, object value) void
    }

    class IGameState {
        <<interface>>
        +GameStatus Status
        +string WinnerTeam
        +int Tick
        +long Sequence
        +bool IsFinished
    }

    class IGameObjectStore {
        <<interface>>
        +Objects
        +Find(string id) IGameItem
        +Add(IGameItem item) void
        +Remove(string id) bool
        +FindByType(string type)
        +Alive()
    }

    class IDestroyedObjectSet {
        <<interface>>
        +IReadOnlyCollection~string~ Destroyed
        +MarkDestroyed(string id) void
        +UnmarkDestroyed(string id) bool
        +IsDestroyed(string id) bool
    }

    class IMatchmakingState {
        <<interface>>
        +MatchmakingStatus MatchmakingStatus
        +string Mode
        +PlayerTeams
        +AssignPlayer(string playerId, string team) void
    }

    class IRandomState {
        <<interface>>
        +GameRandom Random
    }

    class IGameWorld {
        <<interface>>
    }

    class IGameDefinition {
        <<interface>>
        +string Id
        +string Hash
        +IReadOnlyList~ObjectDefinition~ Objects
        +IReadOnlyList~CommandDefinition~ Commands
        +IReadOnlyList~CapabilityDefinition~ Capabilities
    }

    class IGameSession {
        <<interface>>
        +string Id
        +IScope Scope
        +GameState State
        +Tick() void
        +Enqueue(CommandEnvelope command) void
    }

    class ISnapshotCodec {
        <<interface>>
        +Serialize(GameSession session) string
        +Deserialize(string json) GameSession
    }

    class IMigrationCoordinator {
        <<interface>>
        +CreateSnapshot() Snapshot
        +ApplyDelta(Delta delta) void
        +Cutover() void
    }

    IGameSession --> IScope
    IGameSession --> IGameDefinition
    IGameSession --> ICommand
    IGameSession --> IAdapterFactory
    IAdapterFactory --> IGameItem
    IAdapterFactory --> IPropertyStrategy
    IPropertyStrategy --|> IReadPropertyStrategy
    IPropertyStrategy --|> IWritePropertyStrategy
    IPropertyStrategy --> IGameItem
    IGameWorld --|> IGameState
    IGameWorld --|> IGameObjectStore
    IGameWorld --|> IDestroyedObjectSet
    IGameWorld --|> IMatchmakingState
    IGameWorld --|> IRandomState
    ISnapshotCodec --> IGameSession
    IMigrationCoordinator --> ISnapshotCodec
```

Уточнения после SOLID-ревью:

* `IGameItem` остаётся read-only. Запись в property bag идёт через
  `IMutableGameItem`, чтобы адаптеры и DSL не зависели от конкретного
  `GameItem`.
* `IScope.RegistrationKeys` отдаёт только ключи, без делегатов; snapshot не
  должен знать, что scope реализован как словарь.
* `Scope` больше не наследует `Dictionary`: он хранит собственный словарь
  регистраций и реализует `IScope, IRawScope`, где порт
  `IRawScope { object Raw { get; } }` отдаёт «сырое» представление для
  `DependencyResolver` преподавателя. Downcast `scope as Scope` убран:
  `GameIoC.RegisterInScope` и `GameScopes.CurrentSetCore` принимают `IScope` и
  требуют `IRawScope`, а `GameScopes.Root/Current/New/Enter` возвращают `IScope`.
  Обновлено 2026-11-28.
* `IPropertyStrategy` разделён на `IReadPropertyStrategy` (`CanWrite`, `Read`) и
  `IWritePropertyStrategy` (`Write`); агрегат `IPropertyStrategy` сохранён для
  совместимости, а read-only стратегия реализует только чтение.
* Широкий `IGameWorld` разделён на `IGameState`, `IGameObjectStore`,
  `IDestroyedObjectSet`, `IMatchmakingState` и `IRandomState`; сам `IGameWorld`
  — агрегат-наследник без собственных членов (совместимость). Команды, правила,
  DSL и сериализация зависят от узких частей.
* `ICommandResolver` — узкий порт для intent-команд; статический `GameIoC`
  остаётся только на границе приложения.

---

## 3. Как резолвится `Movement`

```mermaid
sequenceDiagram
    autonumber
    participant Caller as Код игры
    participant IoC as IoC
    participant Scope as Текущий Scope
    participant Parent as Parent Scope
    participant Cmd as ICommand

    Caller->>IoC: Resolve<ICommand>("Movement", obj)
    IoC->>Scope: Resolve("Movement", obj)
    alt ключ есть в текущем scope
        Scope-->>IoC: factory(args)
    else ключа нет
        Scope->>Parent: Resolve("Movement", obj)
        Parent-->>Scope: factory(args)
        Scope-->>IoC: factory(args)
    end
    IoC-->>Caller: ICommand
    Caller->>Cmd: Execute()
```

Для игры A в scope зарегистрирован `ShipMovement`, для игры B — `TankMovement`.
Текст вызова при этом не меняется:

```csharp
var command = IoC.Resolve<ICommand>("Movement", obj);
command.Execute();
```

---

## 4. Как создаётся адаптер

```mermaid
sequenceDiagram
    autonumber
    participant Client as Клиент
    participant AF as IAdapterFactory
    participant Proxy as Dynamic Proxy
    participant Accessor as AdapterPropertyDispatcher
    participant Policy as Policy Library
    participant Auto as Reflection

    Client->>AF: Create<IMovingObject>(item)
    AF->>Proxy: сгенерировать реализацию IMovingObject
    Proxy-->>Client: adapter
    Client->>Proxy: get Position
    Proxy->>Accessor: property-dispatch(item, "Namespace.IMovingObject.Position")
    Accessor->>Policy: есть пользовательская read-стратегия?
    alt есть
        Policy-->>Accessor: значение
    else нет
        Accessor->>Auto: найти свойство Position
        Auto-->>Accessor: значение
    end
    Accessor-->>Proxy: значение
    Proxy-->>Client: Position
```

Прокси только маршрутизирует вызов: свойства уходят в
`AdapterPropertyDispatcher` (чтение — `IReadPropertyStrategy`, запись —
`IWritePropertyStrategy`), методы — в `AdapterMethodDispatcher`, который
кэширует найденный `MethodInfo` по (тип объекта, метод контракта).

Ключ строится по **контракту адаптера**, а не по имени сгенерированного класса:

```text
GameEngine.Examples.IMovingObject.Position
GameEngine.Examples.IShip.Velocity
GameEngine.Examples.ITank.Velocity
```

---

## 5. Scope-матрешка

```mermaid
flowchart TD
    ROOT["Root Scope<br/>thread-safe<br/>общие команды"]
    A["Game Scope A<br/>ShipMovement"]
    B["Game Scope B<br/>TankMovement"]
    T1["Thread 1<br/>ThreadLocal → A"]
    T2["Thread 2<br/>ThreadLocal → B"]

    ROOT --> A
    ROOT --> B
    T1 -.-> A
    T2 -.-> B

    A --> C1["Movement → ShipMovement"]
    B --> C2["Movement → TankMovement"]
```

`InSeparateScopeCommand`:

```text
old = Scopes.Current
Scopes.CurrentSet(newScope)
try:
    command.Execute()
finally:
    Scopes.CurrentSet(old)
```

---

## 6. Жизненный цикл и миграция

```mermaid
stateDiagram-v2
    [*] --> Loading
    Loading --> Ready: DSL загружен
    Ready --> Running: Start
    Running --> Paused: Pause
    Paused --> Running: Resume
    Running --> Snapshotting: Stop / migrate
    Snapshotting --> Transferred: snapshot готов
    Transferred --> Restoring: Server B
    Restoring --> Running: Resume
    Running --> Finished: win condition
    Finished --> [*]
```

Горячая миграция:

```mermaid
sequenceDiagram
    autonumber
    participant A as Server A (leader)
    participant B as Server B (replica)
    participant C as Client

    A->>B: snapshot(seq=N)
    B->>B: restore
    loop пока A лидер
        A->>B: delta(seq=N+1)
        B->>B: apply + ack
    end
    A->>A: freeze
    A->>B: last sequence + ack
    B->>B: cutover
    B-->>C: new leader
    A-->>A: reject commands
```

---

## 7. Таблица ответственностей

| Абстракция | Ответственность | Не должна знать |
|---|---|---|
| `IGameItem` | данные объекта | о командах и scope |
| `IMutableGameItem` | изменять property bag объекта | о командах и scope |
| `ICommand` | выполнить действие | о парсере и JSON |
| `ICommandResolver` | разрешить команду по ключу | о конкретном IoC |
| `IScope` | хранить регистрации и искать по parent | о конкретной игре |
| `IAdapterFactory` | создать адаптер по интерфейсу | о DSL |
| `IReadPropertyStrategy` | прочитать свойство (и сообщить `CanWrite`) | о записи и UI |
| `IWritePropertyStrategy` | записать свойство | о чтении и UI |
| `IPropertyStrategy` | агрегат read+write для совместимости | о UI |
| `IGameState` | статус, победитель, tick, sequence | о конкретной игре |
| `IGameObjectStore` | хранить, искать и добавлять объекты | о командах и правилах |
| `IDestroyedObjectSet` | помечать и проверять уничтоженные объекты | о командах |
| `IMatchmakingState` | режим, статус подбора, команды игроков | о правилах игры |
| `IRandomState` | детерминированный RNG мира | о правилах игры |
| `IGameWorld` | агрегат состояния мира (совместимость) | о конкретной игре |
| `IGameDefinition` | описание игры | о runtime |
| `IGameSession` | исполнить игру | о транспорте |
| `IGameRule` | применить правило после команды до tick | о парсере и JSON |
| `ISnapshotCodec` | сериализовать состояние | о конкретных командах |
| `IMigrationCoordinator` | перенести игру | о UI |
| `GameRandom` | детерминированный RNG с сериализуемым state | о правилах игры |
| `GameMetricsRegistry` | активные сессии и счётчики | о UI |
| `HotMigrationReplica` | приём snapshot + delta, gap/duplicate | о транспорте |
| `GameHost` | Pause/Snapshot/Stop/Start/Resume | о конкретной игре |

---

## 8. Минимальный порядок реализации

1. `IGameItem`, `ICommand`, `IScope`, `IAdapterFactory`, `IPropertyStrategy`.
2. IoC-адаптер над IoC преподавателя + `ThreadLocal`.
3. `InSeparateScopeCommand` + тесты.
4. Генерация адаптеров + auto/custom стратегии.
5. DSL-парсер + `GameDefinition`.
6. `GameSession` + очередь + `Movement`.
7. Snapshot/delta + холодная миграция.
8. Горячая миграция + нагрузка.
