# Покрытие конспекта (стр. 1–95) и новые подсистемы

Каждый раздел конспекта сопоставлен с реализацией в `AdaptiveGame/`.
Принципы SOLID/DI/IoC и паттерны Command + Adapter выдержаны по конспекту
лекций и требованиям ТЗ.

## Подсистемы по требованиям лабораторной

| Подсистема | Реализация |
|---|---|
| Перезапуск и остановка сервера | `GameHost.Restart` (snapshot → stop → пересоздание → restore), `GameSession.RequestSoftStop`/`Stop`, HTTP `POST /api/restart`, `/api/stop`, `/api/soft-stop`; на уровне сервера — `GameServer.SoftStop/StopNow/Pause/Resume/Restart` |
| Многопоточность и скоупы | `GameEngine.Server`: N воркеров-потоков (`WorkerLoop`), игра-актор закреплена за воркером по `HashGameRouter` (hash(gameId) mod N), тик выполняется с явным `GameScopes.Enter(scope)` — thread-local scope ставится на потоке воркера; root-scope потокобезопасен, game-scope обслуживается одним потоком |
| Конструктор правил | `RuleSpec`/`RuleBuilder`/`RuleComposer` в `GameEngine.Runtime` (декларативные условия: свойство объекта, aliveCount, tick, константа; режимы assert/deny); `RuleEngine.Add` — правила добавляются в работающую сессию; HTTP `POST /api/rules`, `GET /api/rules` |
| Визуализированный запуск | Дашборд `GET /` в `GameEngine.Http` (`DashboardPage`): лампа-статус, цепочка жизненного цикла, метрики tick/sequence/objects/rules, кнопки Tick/Pause/Resume/SoftStop/Stop/Restart, отправка команды, конструктор правил, таблица объектов, журнал операций; арена `GET /arena` (`ArenaPage`): canvas-рендер DSL-объектов, лента событий `GET /api/events?after=N` с эффектами (взрыв/ударная волна/кольцо), интерполяция между тиками, управление игрой и отправка команд |

## Стр. 1–4. Вычислимые функции и ОО-методология

| Тема конспекта | Реализация |
|---|---|
| Конечный автомат: конечное число элементов и связей | Ядро движка — конечный набор команд/стратегий; поведение собирается композиций, а не ветвлениями |
| Акторная модель: объект = идентичность + состояние + поведение | `GameItem` (Id, Type, Properties) + capability из scope |
| Класс как описание объекта, эквивалентность | Контракты (`IMovingObject`, `IRotatingObject`, …) — «описание объекта»; адаптер порождает экземпляр поведения |
| Наследование | Наследование контрактов + выбор стратегии по базовому контракту (`AdapterPropertyDispatcher.EnumerateKeys`), тесты `AdapterTests` |

## Стр. 5–12. Абстракции

| Тема | Реализация |
|---|---|
| `F: X → A` — сюръективное абстрагирование | `DispatchProxyAdapterFactory.Create<T>(item)`: множество объектов → контракт |
| Морфизм: `F(g(x1,x2)) = h(F(x1),F(x2))` | `Vector2`-арифметика сохраняет операции через адаптер (`MoveForwardCommand`); гомоморфизм без изоморфизма — это осознанно |
| Проблема переполнения (byte, 256≡0) | Устранена точным `Angle k/n` вместо double (см. стр. 33–42 «Вычислимость») |
| Обобщённое абстрагирование (`∃x,y: F(x)=F(y)`) | Разные `GameItem` → один контракт-адаптер |
| Адаптер одна реализация — все экземпляры команд | `DispatchProxyAdapterFactory`: замена реализации — одна точка, править «во всех местах» не нужно |

## Стр. 13–25. Паттерны проектирования

| Тема | Конспект | Реализация |
|---|---|---|
| IoC.Register / Resolve (кода вручную нет) | `SpaceBattle.Lib/Strategies/*` | `RegisterCapabilityCommand` + `GameBuilder`; регистрации генерируются компиляцией DSL (`GameEngine.Dsl`), без ручного кода |
| Singleton — антипаттерн | «IOneShot» через IoC | Общий объект регистрируется в scope фабрикой, возвращающей один и тот же экземпляр; статических singleton-классов в ядре нет |
| Зависимости с параметрами | `IoC.Resolve<AZ>("A", 1, "abc")` | `Scope.Resolve(key, params object[] args)`; связывание по объявленным именам (`CommandEnvelope.ToArguments(names)`) |
| Кодогенерация/рефлексия стратегий | `RegisterIoCDependency*` | `AutoPropertyStrategy` (reflection + кэш), `DispatchProxy`-генерация адаптеров |
| Алгоритм формирования стратегий для команд (суффикс Command, 1 параметр-интерфейс) | `RegisterIoCDependencyMoveCommand` | Компилятор DSL: `command Movement(...)` → capability-фабрика + адаптер по интерфейсу (`DslCompiler`, `DslCapabilityFactory`) |
| Адаптер по интерфейсу | `MovingObjectAdapter` | `GameItemAdapterProxy` (DispatchProxy) — без ручных классов-адаптеров |
| Замечания: приведения типов, лишняя память | — | Адаптер не копирует данные: свойства читаются стратегиями напрямую из `GameItem` |

## Стр. 26–32. Стратегии, команды и макрокоманды

| Тема | Конспект | Реализация |
|---|---|---|
| Переработка адаптера: IoC напрямую не вызывается | `MovingObjectAdapter` через `IoC.Resolve` | В командах нет статического IoC: правило GE0004 запрещает `GameIoC` в командах, зависимости — `ICommandResolver`/`IAdapterFactory` из контекста |
| Проблема сложности: `Velocity: int`, `Angle: k/n` | `SpaceBattle.Lib/DataType/Angle.cs` | `GameEngine.Abstractions.Angle` — точная дробь k/n, сокращение на НОД, `ToRadians()` только для тригонометрии |
| Действия = 3 команды; `IoC.Resolve<ICommand>(cmdType, gameItem)` | — | `MoveCommand`/`RotateCommand`/`BurnFuel`-аналог (`SpendFuelCommand`) как macro |
| Композиция объектов для временных свойств (`{action}.Config`) | `CreateMacroCommandStrategy` | `SpecMacroCommand`: состав берётся из `{specKey}.Config` в scope |
| Макрокоманда | `MacroCommand` | `GameEngine.Commands.MacroCommand` (+ `InitializeGameCommand`) |
| Множества/функции принадлежности | — | Напоминание о вложенности множеств: предусловия-проверки идут до действий (`CheckFuel` → `MoveForward` → `SpendFuel`) |
| Множественное наследование под запретом, композиция объектов | — | Композиция команд вместо наследования классов; arch-тесты фиксируют границы |
| Регистрация `Commands.Move` = `new MoveCommand(new MovingObjectAdapter(...))` | `RegisterIoCDependencyMoveCommand` | `GameBuilder.WithCapability("Movement", ...)` + capability-фабрики DSL |
| «Нужно учитывать временной фактор» | — | Очередь с монотонным `Sequence`; тик выполняет команды в детерминированном порядке |

## Стр. 33–42. Адаптеры, фабрики и архитектура сервера

| Тема | Конспект | Реализация |
|---|---|---|
| Адаптер получает значение через механизм разрешения зависимостей | `get => IoC.Resolve<Point>("Location", _item)` | `GameItemPropertyAccessor` → `PropertyStrategyRegistry` (auto-стратегия / custom) — тот же механизм разрешения, но через порт, а не статический IoC |
| «К адаптеру нужно написать фабрику» | — | `IAdapterFactory` + `DispatchProxyAdapterFactory` |
| `[Dependency(typeof(IMovingObject), "Velocity", typeof(Utility.Vector))]` | `RegisterFireDependencies` | `[assembly: PropertyStrategyAttribute(typeof(IShip), "Velocity", typeof(ShipVelocityStrategy))]` — метаданные глобально, интерфейсы не меняются |
| Вычислимость, ограниченный недетерминизм | — | Детерминированный `GameRandom` (xorshift64*) — состояние в snapshot |
| CAP: любые 2 из 3, CP по умолчанию | — | Cold/hot миграция (`HotMigrationReplica`): согласованность + устойчивость к разделению |
| Акторы (Хьюитт): меняют состояние, создают акторов, шлют сообщения | — | Игра-актор: одна игра = один scope + очередь; команды-сообщения; `InSeparateScopeCommand` — вход в «почтовый ящик» игры |
| Thread Local | `ThreadLocal<Scope>` | `GameScopes` поверх ThreadLocal преподавателя + карта `threadId → scopeId` для диагностики |
| Передача сообщений: ключ потока, команда, ID пользователя | `CommandEnvelope` | `CommandEnvelope(Sequence, ScopeId, CommandKey, Arguments, IdempotencyKey)` |
| Демаршалирование | `JsonCommandArgumentParser` | `GameHttpRuntime.FromArguments` + canonical JSON |
| Планировщик | `GameTickService` | `RoundRobinScheduler` обходит игры воркера; авто-тик матча ставит маркер-команду в очередь |
| «Реализовать softStop сервера» | — | `GameSession.RequestSoftStop` + `GameHost.SoftStop` + HTTP `POST /api/soft-stop` |

## Стр. 43–52. Очереди, планировщик, скопы

| Тема | Реализация |
|---|---|
| Scope — набор зависимостей; объекты в словаре scope | `Scope` (словарь регистраций) + `Game.Objects`; у игры свой scope и очередь |
| Коллизии: команда, смещающая игровой тик | `TickCommand` ставится после каждой команды (`GameSession.Tick`); `CollisionCheckRule` из policy-библиотеки проверяет контакт и свип-пересечение через `CollisionChecker` |
| Универсальная команда проверки прав (в макрокоманды) | `GameEngine.Policies.SpaceArena.CheckAccessCommand` + `IUserAccessValidator`; доступ к матчам проверяется в `MatchInbox`/account-фильтре |
| ExceptionHandler (последняя страница конспекта) | `IExceptionHandler`/`FailedCommandView` в Abstractions + `ExceptionHandler` в Commands: стратегия по типу исключения (`RetryStrategy`/`LogAndDropStrategy`/`EscalateStrategy`), выбор наиболее конкретного типа по иерархии наследования, cap повторов; подключается `GameBuilder.WithExceptionHandler`, применяется в `GameSession.Tick` (reject проходит мимо обработчика) |
| «Изменение velocity?» (последняя страница конспекта) | `StartMovementCommand`/`ChangeVelocityCommand`/`EndMovementCommand` + контракт `IVelocityControlledObject`: движение как жизненный цикл скорости, композиция в macro |
| Создать объект: пустой → Init → положение → до запуска | `CreateObjectCommand`/`SpawnObjectCommand` в `InitializeGameCommand` до `StartGameCommand` |
| Partial Class | Не используется: регистрация стратегии — assembly-атрибут, а не расширение класса |
| Thread-Safe Queue, head/tail, 0 < count < n | `CommandQueue` (lock + Queue) с ограничением `MaxSize` и отказом при переполнении |
| Producer–Consumer, защита от простоя/перегруза | `MaxQueueSize` на игру; `Run(maxTicks)` — дожим очереди; N игр параллельно (тест); авто-тик в серверном режиме через `/simulation/start|stop` |
| Резервирование/Proxy, таблица gameId → поток | `HashGameRouter` (устойчивый FNV-1a + явные закрепления), `GameServer.Handoff`, админ-эндпоинты `POST /api/admin/matches/{id}/migrate` и `/api/admin/workers/scale`; `GameScopes.ThreadScopeMap` и `GameMetricsRegistry` |
| Синхронизация/эксперимент с пропускной способностью | `GameMetrics.TicksPerSecond`, нагрузочный тест параллельных игр и `HandoffThroughputTests` |
| Остановка/восстановление, снимок, перенос игры | `GameHost` (Pause/Snapshot/Stop/Start/Resume) + cold/hot миграция; HTTP `/api/matches`, `/api/matches/{id}`, `/events`, `/tick` |
| Регистрация текущего скопа, `ThreadLocal<Scope>` | `Scopes.Current`/`Scopes.CurrentSet` (`GameScopes`) |

## Стр. 53–62. Скопы, полиморфизм и классификация языков

| Тема | Реализация |
|---|---|
| `InSeparateScopeCommand` | `GameEngine.IoC.InSeparateScopeCommand` — восстановление scope в `finally` |
| Иерархия скопов (parent) | `Scope.Parent`, поиск вверх по цепочке, перекрытие ключей |
| Параметрический полиморфизм (`List<T>`, вывод типов) | `IAdapterFactory.Create<T>`, generic-ограничение `where T : class` |
| Полиморфизм включения/подтипов (Лисков) | `IShip : IMovingObject` — стратегия базового контракта работает через производный адаптер |
| Ковариантность/контравариантность | Возврат `IReadOnlyList`/`IEnumerable` в публичных API |
| Ad hoc полиморфизм, перегрузка | Перегрузки `MacroCommand(params)`/`MacroCommand(IEnumerable)`, `ToArguments()`/`ToArguments(names)` |
| Классификация языков | C# 8/net8.0: строгая типизация, статическое связывание; DSL — динамическая типизация поверх |

## Стр. 63–82. Паттерны GoF и Builder

| Тема | Конспект | Реализация |
|---|---|---|
| GoF-каталог | — | Используются: Command (`ICommand`), Adapter, Builder (`GameBuilder`), Singleton-как-объект-scope, Factory, Proxy, Composite (`MacroCommand`), Decorator (`WorldTransactionCommand`) |
| Builder: IsHighTriangle через MatrixReader | — | `GameBuilder` собирает `InitializeGameCommand`; чтение с накоплением — `ObjectTypeBuilder` (fluent-аналог Builder, не буквальный `MatrixReader`) |
| ComplexMatrixReader/MacroMatrixBuilder | `ComplexMatrixReader` | Композиция шагов инициализации + macro-композиции действий |
| StringBuilder как Builder, ORM | — | `CanonicalJson` — каноническая сборка JSON для idempotency key |
| «Каждый метод интерфейса заменить на команду» (SOLID/OCP) | — | Ядро: команды вместо fat-интерфейсов; ISP-разбиение `IGameWorld` на 5 узких портов |

## Стр. 73–95. Prototype, Proxy, управление объектами

| Тема | Конспект | Реализация |
|---|---|---|
| Prototype / виртуальный конструктор | `IClonable.Clone` | `GameItem.Clone()`; snapshot-восстановление строит объекты заново (StateSnapshotCopier) |
| Bridge: поведение меняется во время выполнения | `Matrix` + `MatrixImpl` | Адаптер/стратегия заменяются регистрацией в scope без правки клиента |
| Proxy: изоляция слоёв, фасад для БД/ORM | — | `GameHost`/`GameHttpRuntime` — фасады над сессией; `GameItemAdapterProxy` — прокси-адаптер |
| Виртуальные функции, VPTR | — | Обычный полиморфизм C#; ручной vtable не эмулируется |
| Smart_ptr / подсчёт ссылок | `Base` + `smart_ptr<T>` | Управление временем жизни — GC .NET; идемпотентность и sequence снимают необходимость ручного счётчика |
| Proxy для ленивых вычислений `(A*B+C)[0][2]` | — | Ленивое разрешение: capability резолвится в момент тика, а не при регистрации |
| Builder — частный случай Proxy | — | `GameBuilder` отложенно строит `InitializeGameCommand` |

## Соответствие принципам

* **SOLID** — анализатор GE0001–GE0004 (игровая лексика в ядре, `using Dsl` в ядре,
  `for`, статический `GameIoC` в командах) + arch-тесты (границы проектов, ISP,
  запрет for, запрет собственного IoC) + `tools/verify.ps1`;
* **DI/IoC** — IoC преподавателя (`core.dll`/`scopes.dll`) через фасад
  `GameEngine.IoC`; свои контейнеры запрещены arch-тестом;
* **Command** — все действия ядра суть `ICommand`; макро-композиции
  `Move`/`Shoot`/`Turn`; `SpecMacroCommand` — состав из конфигурации scope;
* **Adapter** — генерация по интерфейсу (`DispatchProxy`), ключи
  `ПолноеИмяКонтракта.Свойство`, авто- и пользовательские стратегии.

## Серверный контур и защита запросов

* `ApiGuard` (`GameEngine.Http`): единый JSON ошибок (`400/413/500/503`), лимит
  размера тела (1 МБ, restore — 16 МБ), ограничение параллельных запросов и
  `Retry-After` для временных отказов; token bucket подключён к `POST .../commands`.
* Серверный режим поддерживает `GET /api/matches`, `GET /api/matches/{id}`,
  `GET /api/matches/{id}/events`, `POST /api/matches/{id}/tick`,
  `POST /api/matches/{id}/simulation/start|stop`; админ-контур — `state` с
  воркерами, `scale` и `migrate` с журналом переносов.
* Маршрутизация воркеров устойчива между процессами (FNV-1a), явные закрепления
  обновляются при `Handoff`, `ScaleWorkers` корректно меняет пул и переносит игры.
* У каждого воркера ограниченная очередь с `Reject/Wait`, таймаутом постановки,
  счётчиками и пиком глубины; при переполнении команда отклоняется до изменения
  состояния матча.
* Миграция матча замораживает приём команд (503), ставит барьер после уже
  принятых команд и ведёт журнал переносов; dump/restore работают в окне
  обслуживания (503 для команд).
* `ApiGuard` читает тело с таймаутом (408), ограничивает размер и параллелизм;
  token bucket поддерживает TTL и LRU-вытеснение.
* В серверном режиме отдаются визуальные страницы: `/` и `/arena` — выбор
  матча, canvas-арена с объектами DSL, командами, лентой событий, автотиком и
  перезапуском; `/admin` — воркеры, очереди, матчи, журнал переносов,
  масштабирование и dump/restore. Страницы generic: не знают конкретной игры.
