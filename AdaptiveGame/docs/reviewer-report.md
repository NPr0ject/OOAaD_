# Отчёт независимого ревьюера: AdaptiveGame

## 0. Статус исправлений (2026-11-29)

Исходный текст отчёта сохранён ниже без изменений как **история проверки** (на
2026-11-28). Ниже — статус каждой находки раздела 4 после последнего раунда
исправлений.

Проверки после исправлений: `dotnet build AdaptiveGame\GameEngine.sln` — **0
warnings, 0 errors**; тесты — **178** (122 + 29 + 27) пройдено, 0 пропущено;
`pwsh -File AdaptiveGame\tools\verify.ps1` — **зелёный** («Все проверки
пройдены: 9»), несколько прогонов подряд без «плавающих» падений.

| № | Находка | Статус | Чем исправлено |
|---|---|---|---|
| 1 | Связывание аргументов команды позиционное, а не по имени | исправлено | Аргументы связываются по объявленному порядку параметров: `CapabilityDefinition` получил `ParameterNames`, `DslCompiler` его заполняет, `CommandEnvelope.ToArguments(IReadOnlyList<string>?)` связывает по именам (индекс 0 — по имени, иначе по ключу `objectId`), `GameSession.Tick` передаёт имена, `DslRuntime.BindParameters` трактует `null` как «не передан» и берёт `DefaultValue`. Добавлены `ICapabilityParameterDeclaration` (`GameEngine.Abstractions/CapabilityCommandFactory.cs`) и `DslCapabilityFactory` (`GameEngine.Dsl`). Порядок ключей JSON больше не влияет на результат — публичный HTTP-контракт корректен |
| 2 | `LockRecursionException` на пути совместимости `GameIoC.Resolve` | исправлено | Путь совместимости больше не удерживает глобальный лок при вызове чужого контейнера: появился `InvokeForeignContainer` со счётчиком глубины разрешения; `Register`/`RegisterInScope` из тела фабрики дают понятный `InvalidOperationException` вместо `LockRecursionException`. Тест `IoCAndScopeTests.Compatibility_path_resolves_without_lock_recursion_when_factory_registers` воспроизводит исходный сценарий |
| 3 | Откат `WorldTransactionCommand` поверхностный | исправлено | Транзакция откатывает значения свойств глубоко: новый `StateSnapshotCopier` в `GameEngine.Runtime` рекурсивно копирует массивы, `IList`, `IDictionary`, `IEnumerable` (включая вложенные), сохраняя тип и `Comparer`; при восстановлении записываются копии. Ограничение (произвольные пользовательские мутабельные объекты копируются по ссылке) задокументировано в XML-doc |
| 4 | `CanonicalJson` не каноничен (вложенные словари, культура) | исправлено | `CanonicalJson` действительно каноничен: словари (`IDictionary`, включая необобщённый, и `Dictionary<string,T>`) разбираются до ветки `IEnumerable`, ключи сортируются `StringComparer.Ordinal`, все числа/даты/`Guid` форматируются через `CultureInfo.InvariantCulture`. Ключ идемпотентности не зависит ни от порядка ключей, ни от текущей культуры |
| 5 | «Автоматический контроль SOLID» не блокирует регрессии | исправлено | SOLID-правила анализатора переведены в `error` (`.editorconfig`), поэтому нарушение ломает сборку. `tools\verify.ps1` падает, если в выводе сборки есть предупреждения или диагностики `GE****` (есть ключ `-AllowWarnings`); CI-шаг «SOLID gate» ищет `GE\d{4}` и падает |
| 6 | ISP-тест обходится наследованием; вырожденные arch-тесты | исправлено | Архитектурный ISP-тест стал содержательным: счёт членов интерфейса учитывает унаследованные; узкие порты ≤8 членов; `IGameWorld` обязан не иметь собственных объявленных членов и наследовать ровно документированные 5 портов; пустой белый список и два вырожденных теста удалены; добавлен self-check на синтетическом интерфейсе из 9 членов |
| 7 | В ядре осталась игровая лексика, которую проверки не видят | исправлено | Из ядра убрана последняя игровая лексика: `ShootCommand` параметризован (`eventType`, `messageFactory`), нейтральное имя события по умолчанию — `ObjectSpawned`; игровой вариант `ShootProjectileCommand` (событие `ProjectileSpawned`) живёт в `GameEngine.Policies.SpaceArena`. В `GameEngine.Commands` и `GameEngine.Runtime` слов `Projectile`/`Rocket`/`Missile`/`Ship`/`Meteor`/`FuelTruck` больше нет |
| 8 | `GameSession` SRP не разрезан (Ш9 «нет») | осталось | `GameSession` по-прежнему совмещает lifecycle, tick, правила и метрики; `GameLifecycle`/`TickExecutor` не появились |
| 9 | `Runtime` делает downcast к конкретному миру | частично | На пути транзакции downcast `world is GameWorld` убран: в `GameEngine.Abstractions` добавлен узкий порт `IRestorableWorldState` (1 член, без типов сериализации), `GameWorld` его реализует, `WorldTransactionCommand` зависит от порта. Порты сериализации `ISnapshotSource`/`IRestorableWorld` по-прежнему не введены |
| 10 | Двойной учёт метрик при ошибке правила | исправлено | При ошибке правила команда учитывается только как неуспешная — счётчики взаимоисключающие; семантика описана в XML-doc `GameSession.ReportRuleFailure`. Появился тест на `TicksPerSecond` и согласованность `Ticks` |
| 11 | Сериализация связана с конкретными `GameSession`/`GameWorld` | осталось | Порты сериализации `ISnapshotSource`/`IRestorableWorld` не введены: сериализация по-прежнему принимает `GameSession`/`GameWorld` |
| 12 | `docs/traceability.md` противоречит сам себе по числам тестов | исправлено | Разделы «Числа», FR-19, NFR-09 и G-07 приведены к 122 + 29 + 27 = **178**; снято расхождение 81/108/162 |
| 13 | Остальные признанные долги | осталось | Остаются: `IScopeSwitcher` (статический `GameScopes` в runtime), скрытая зависимость `Build()` от thread-local scope, rollback в `DslCommand` (DSL не переведён на `WorldTransactionCommand`), несинхронизированный `InMemoryGameEventSink`, CLI `run --file` без тестов, отсутствие `[Theory]`/`[InlineData]` (0 параметризованных тестов) |

---

**Дата:** 2026-11-28
**Роль:** независимый критик. Код проекта не правился; внесённые для проверок
нарушения откатаны (см. §3 и §7).
**Объём:** ТЗ разд. 3, 5, 6, 8, 11, 14; `docs/solid-review.md`;
`docs/refactoring-plan.md` (статус + разд. 5); `docs/traceability.md` §6;
точечно код IoC/Runtime/Hosting/Policies.SpaceArena/Http/ArchTests и
`src/Directory.Build.props`.
**Инструменты:** прогон сборки, трёх тестовых проектов, официального шлюза
`tools/verify.ps1`; мутационная проверка архитектурных тестов; отдельная
одноразовая программа-проба в `%TEMP%` (4 поведенческие проверки сверх набора
тестов проекта); ручной прогон HTTP-хоста с разным порядком ключей JSON.

---

## 1. Резюме

Проект в целом **работоспособен и заметно честнее типичной учебной сдачи**:
сборка даёт ровно 0 warnings / 0 errors, 162 теста (106 + 29 + 27) проходят,
0 пропущено; архитектурные тесты не «пустые» — при внесении реального нарушения
падают 4 из 29, правила анализатора GE0001/GE0003 реально срабатывают. Но
**официальный шлюз `tools/verify.ps1` на нетронутом дереве КРАСНЫЙ**: HTTP smoke
падает (`http smoke FAIL`, exit 1), при том что `docs/TZ.md` §14,
`docs/traceability.md` и `docs/solid-review.md` заявляют полную зелень.
Причина — не флак окружения, а реальный дефект ядра: `CommandEnvelope.ToArguments()`
(`src/GameEngine.Abstractions/CommandEnvelope.cs:11`) связывает аргументы
**позиционно по порядку ключей словаря**, игнорируя их имена. Одна и та же
логическая команда `Movement{objectId, delta}`, отправленная по HTTP, при
порядке ключей `delta, objectId` падает с `Expected IGameItem or item id, got
'GameEngine.Abstractions.Vector2'`, а при порядке `objectId, delta` выполняется
успешно (воспроизведено дважды). Порядок ключей JSON семантически незначим,
поэтому публичный HTTP-контракт проекта неверен. Дополнительно **три находки
`docs/solid-review.md`, помеченные «закрыто», закрыты не полностью и это
воспроизводится запуском**: на пути совместимости `GameIoC.Resolve` фабрика
по-прежнему вызывается под read-lock и `Register` из неё даёт
`LockRecursionException` (ровно тот симптом, что объявлен устранённым);
`CanonicalJson` не каноничен для вложенных типизированных словарей и зависит от
культуры потока, из-за чего повторная команда принимается второй раз; откат
`WorldTransactionCommand` поверхностный, поэтому мутация изменяемого значения
свойства переживает откат. Наконец, «автоматический контроль SOLID» —
совещательный: GE0001–GE0004 имеют severity `warning`, а `tools/verify.ps1`
считает предупреждения, но не падает на них, поэтому регрессия `item is Ship`
сборку не ломает. Незакрытые Ш7/Ш8/Ш9/Ш11/Ш12/Ш15 (`GameSession` SRP, порты
snapshot, статический `GameScopes`, DSL-rollback, downcast `world is GameWorld`,
документация scope-ключей) признаны авторами и по коду действительно не сделаны.

---

## 2. Вердикт по каждому принципу SOLID

### SRP

**Доказано кодом и тестами:**

* `ICommand` объявляет ровно один метод — проверяется
  `SolidStructureTests.Command_interface_declares_exactly_one_execute_method`.
* Разделение read/write в стратегиях свойств выполнено:
  `IReadPropertyStrategy`/`IWritePropertyStrategy` + агрегат
  `IPropertyStrategy` (`src/GameEngine.Abstractions/IPropertyStrategy.cs`);
  read-only стратегия больше не обязана реализовывать `Write`
  (`AdapterTests.Read_only_strategy_implementing_only_read_interface_is_supported`).
* Dispatch свойств/методов адаптера разделён (`AdapterPropertyDispatcher`,
  `AdapterMethodDispatcher`) — находка №16 закрыта.
* `MacroCommand`, `TickCommand`, `SpawnObjectCommand` — у каждой одна
  обязанность; macro собирает композицию.

**Заявлено/частично, но не доказано:**

* `GameSession` (`src/GameEngine.Runtime/GameSession.cs`, 344 строки) совмещает
  lifecycle, очередь, tick, правила, метрики, публикацию событий и
  преобразование ошибок — находка №8 «осталось», Ш9 не выполнен. Разреза на
  `GameLifecycle`/`TickExecutor` нет, и **архитектурного теста на это нет**:
  `SolidStructureTests` смотрит только интерфейсы `GameEngine.Abstractions`,
  классы не проверяются вообще.
* `DslCommand` по-прежнему совмещает исполнение и rollback (Ш11 «нет»),
  `WorldTransactionCommand` для DSL не подключён.
* `WorldTransactionCommand` сам совмещает роли снимка, отката и специального
  случая конкретного мира (см. §4.9).

### OCP

**Доказано:** новая игра = новый `.game`-файл (`games/starships.game`,
`tanks.game`, `chess.game`); `DslTests.cs:348`
`Two_game_files_load_in_one_process_and_run_in_different_scopes`;
`Knight_dsl_validates_chess_rule_without_engine_changes`. Расширение стратегий —
assembly-атрибут в отдельной библиотеке политик
(`PropertyStrategyRegistry.RegisterFromAssemblies`).

**Не доказано/ограничено:** открытый вопрос ТЗ №4 (внешний JSON-policy-файл) не
реализован — это допускалось ТЗ, но в оценке готовности стоит назвать прямо.
Набор policy-команд `src/GameEngine.Policies.SpaceArena` (3 файла, 187 строк)
используется только тестами: ни `Demo`, ни `Http` его не подключают, то есть
расширение через C#-policy-библиотеку продемонстрировано лишь в тестах.

### LSP

**Доказано:** `Scope` больше не наследует `Dictionary` — композиция
(`src/GameEngine.IoC/Scope.cs:15`, `:35`), порт `IRawScope` в Abstractions;
`RegisterInScope`/`CurrentSetCore` принимают `IScope` и проверяют `IRawScope`
(`GameIoC.cs:255`, `GameScopes.cs:61`); тест
`IoCAndScopeTests.Foreign_scope_is_registered_and_resolved_without_downcast`.
`CommandRejectedException` не подменяется обёрткой (`MacroCommand`),
`AutoPropertyStrategy` работает с `IMutableGameItem`, а не с конкретным
`GameItem`.

**Заявлено, но не проверено:** заменяемость `IGameWorld` — «свой» `IGameWorld`
нельзя ни сериализовать, ни откатить полностью: сериализация принимает
конкретные `GameSession`/`GameWorld` (Ш7 «нет»), а
`WorldTransactionCommand.RestoreWorld` делает `world is GameWorld`
(`WorldTransactionCommand.cs:164`). LSP для мира не выполняется ни в одной из
двух подсистем, и это не покрыто тестом.

### ISP

**Доказано:** `IGameWorld` разделён на `IGameState`, `IGameObjectStore`,
`IDestroyedObjectSet`, `IMatchmakingState`, `IRandomState`; `GameRuleContext`
отдаёт узкие виды. Порог ≤ 8 членов на публичный интерфейс Abstractions
проверяется тестом.

**Не доказано — тест слабее заявления:**

* `SolidStructureTests` считает **только объявленные** члены
  (`BindingFlags.DeclaredOnly`, `SolidStructureTests.cs:171-182`). Поэтому
  `IGameWorld` (`src/GameEngine.Abstractions/IGameWorld.cs:78-85`) с 22
  унаследованными членами и 0 собственными проходит как «узкий». Разбиение на
  N частей с наследованием — легальный обход порога.
* Белый список `DocumentedIspViolations` пуст
  (`SolidStructureTests.cs:28-29`), поэтому два теста —
  `Documented_ISP_violations_are_fixed` и
  `Documented_ISP_violations_are_real_and_documented` — сейчас **вырождены**:
  проходят всегда, независимо от кода. Это корректный «сторож долга», но в
  отчёте о 29 архитектурных тестах 2 из них ничего не доказывают.
* Порог применяется только к интерфейсам `GameEngine.Abstractions`; ISP внутри
  `Runtime`/`Adapters` не проверяется.

### DIP

**Доказано:** `GameEngine.Commands` зависит только от `Abstractions`
(`DependencyDirectionTests.Commands_depends_only_on_abstractions`);
`GameEngine.Runtime` не ссылается на `GameEngine.Dsl` — интеграция вынесена в
`GameEngine.Hosting` (проверено мутацией, §3); intent-команды получают
`ICommandResolver`, а не статический `GameIoC`; composition root
(`GameBuilder`, `AdapterFactoryBuilder`) принимает двойники — тест
`GameBuilder_accepts_fake_adapters_and_event_sink`.

**Не доказано/осталось:** `GameSession` и `InSeparateScopeCommand` используют
статический `GameScopes` (Ш8 «нет»); `GameBuilder.Build()` меняет thread-local
scope (Ш12); сериализация знает конкретные типы (Ш7). Направление
`Serialization → Runtime` сохранено, но связь через порты не конкретизирована —
DIP в этой ветке держится на конкретных классах. Отдельно: контракт
`Enqueue` в HTTP-части объявлен именованным (`Dictionary<string, object?>`), а
фактически используется позиционно (см. §4.1) — это нарушение подстановочности
контракта, а не только удобства.

---

## 3. Проверенные «на прочность» утверждения

Мутационные проверки делались на рабочем дереве с обязательным откатом:

* мутация A — файл `src/GameEngine.Commands/__MutationProbe.cs` с
  `internal sealed class Ship` + `IsShip(object item) => item is Ship` + цикл `for`;
* мутация B — добавление `<ProjectReference Include="..\GameEngine.Dsl\GameEngine.Dsl.csproj" />`
  в `src/GameEngine.Runtime/GameEngine.Runtime.csproj` (копия в `%TEMP%`,
  восстановлена).

| Утверждение | Как проверял | Результат |
|---|---|---|
| Сборка даёт 0 warnings / 0 errors | `dotnet build AdaptiveGame\GameEngine.sln -v:minimal` (до и после мутаций) | **Подтвердилось:** «Предупреждений: 0, Ошибок: 0» |
| 162 теста, 0 пропущено | три `dotnet test` (`Tests` / `ArchTests` / `Analyzers.Tests`) | **Подтвердилось:** 106 + 29 + 27 = 162, пропущено 0 |
| Архитектурный тест NFR-04 (`CorePurityTests`) реально ловит игровой тип в ядре | мутация A, `dotnet test ArchTests` | **Подтвердилось:** упали 3 из 3 проверок — `Core_sources_do_not_mention_game_specific_types`, `Core_sources_do_not_check_game_types_with_is_as_or_typeof`, `Core_assemblies_do_not_declare_game_specific_types_or_members` |
| Архитектурный тест запрета `for` (`NoForLoopTests`) реально ловит цикл | мутация A (цикл `for` в том же файле) | **Подтвердилось:** `Engine_sources_do_not_use_for_statement` упал |
| Архитектурный тест направлений (`DependencyDirectionTests`) реально ловит ссылку `Runtime → Dsl` | мутация B | **Подтвердилось:** `Runtime_does_not_depend_on_Dsl` упал (< 1 мс), остальные 28 зелёные |
| Анализатор GE0001/GE0003 срабатывает на нарушение | сборка с мутацией A | **Подтвердилось:** `warning GE0001` («не должен проверять конкретный игровой тип 'Ship'») и `warning GE0003` («Цикл 'for'») |
| Нарушение SOLID ломает сборку («severity = error → защита от регрессий») | сборка с мутацией A | **НЕ подтвердилось:** `dotnet build` завершился успешно, exit 0, «Ошибок: 0», только 2 предупреждения. В `.editorconfig` GE0001–GE0004 = `warning`, а `tools/verify.ps1:71-74` считает `warnCount`, но помечает `dotnet build` OK по одному `ExitCode` |
| Шлюз `tools/verify.ps1` проходит целиком | `pwsh -File AdaptiveGame\tools\verify.ps1` на нетронутом дереве | **НЕ подтвердилось:** `[FAIL] http smoke tick 0->0; объектов=1; enqueue=Accepted; commandExecuted=False`, «ПРОВАЛЕНО проверок: 1», exit 1. Остальные 9 проверок OK (сборка, 3 тестовых проекта, 4 demo-запуска) |
| HTTP-команда выполняется независимо от порядка ключей JSON | ручной прогон Kestrel (`--file games\starships.game`): две одинаковые команды, отличающиеся только порядком ключей `arguments` | **НЕ подтвердилось:** `{"delta":…,"objectId":…}` → `commandExecuted=true, error="Expected IGameItem or item id, got 'GameEngine.Abstractions.Vector2'. (Parameter 'value')"`, `tick=0`, `Position=(0,0)`; `{"objectId":…,"delta":…}` → `error=null`, `tick=1`, `Position=(2,1)`. Причина — `CommandEnvelope.ToArguments()` (`src/GameEngine.Abstractions/CommandEnvelope.cs:11`) берёт `Arguments.Values`, теряя имена |
| Находка №6 «фабрики больше не выполняются под глобальным read-lock» | программа-проба в `%TEMP%`: прямой `IoC.Scope.Current.Set` «чужого» словаря, затем фабрика, вызывающая `GameIoC.Register` | **НЕ подтвердилось:** `System.Threading.LockRecursionException: Write lock may not be acquired with read lock held`. Причина — fallback `GameIoC.cs:132-135` (`App.Ioc.Resolve<T>` под `ReadScopeLock`), тогда как `_resolveDepth` растёт только в `InvokeFactory` (`GameIoC.cs:211`), который на этом пути не вызывается, а `Register` берёт write-lock (`GameIoC.cs:240`) |
| Находка №4 «idempotency key канонический, не зависит от порядка ключей и от культуры» | программа-проба: `CommandQueue.Enqueue` с логически равными наборами аргументов | **Частично:** плоский словарь и вложенный `Dictionary<string, object?>` — duplicate детектируется; **вложенный `Dictionary<string, string>` — нет** (вторая команда `Accepted`); **вложенный `Dictionary<string, double>` даёт разные ключи в `de-DE` и `en-US`** (обе `Accepted`). Причина — `CanonicalJson.cs:85-90` матчит только словари со значением `object?`, иначе значение уходит в `IEnumerable` → `KeyValuePair<,>` → `default:` → `FormatUnknown` (`:222-223`) с `object.ToString()` под текущей культурой |
| Находка №7 / FR-13 «`WorldTransactionCommand` откатывает мир при исключении» | программа-проба: `GameWorld` + команда, добавляющая элемент в `List<string>` из property bag, меняющая скалярное свойство и падающая | **Частично:** скалярное свойство, `Tick`, `Sequence` восстанавливаются; **изменяемое значение — нет**: после отката `Tags=[a,b]` вместо `[a]`. Причина — `WorldTransactionCommand.cs:150-159` копирует property bag поверхностно (новая `Dictionary`, те же ссылки на значения) |
| FR-09 / NFR-06 «понятная ошибка с ключом» для незарегистрированного ключа | программа-проба: `GameIoC.Resolve<string>("No.Such.Key")` и `scope.Resolve("No.Such.Key")` | **Подтвердилось по ключу:** обе — `InvalidOperationException` с ключом. **Находка №14 осталась:** тексты разные — «IoC dependency 'No.Such.Key' is not registered in the current scope or its parents.» против «Dependency 'No.Such.Key' is not registered in scope 'game-…' or its parents.» |
| «162 теста, 0 пропущено» и «81 `[Fact]` в `GameEngine.Tests`» из `docs/traceability.md` | сверка §2/§3 (`traceability.md:41`, `:55`, `:84`) с §7 и `docs/TZ.md:992` | **Не согласовано:** таблицы FR-19, NFR-09 и G-07 всё ещё называют 81 `[Fact]` и итог 108, тогда как фактически 106 и 162. Документ противоречит сам себе |

---

## 4. Найденные слабые места

По убыванию серьёзности.

1. **Связывание аргументов команды позиционное, а не по имени → публичный
   HTTP-контракт неверен, и шлюз проекта красный.**
   Файл: `src/GameEngine.Abstractions/CommandEnvelope.cs:11`
   (`public object[] ToArguments() => Arguments.Values.Select(value => (object)value!).ToArray();`).
   Сценарий поломки: клиент отправляет `POST /api/commands` с
   `arguments = {objectId: "ship-1", delta: {x:2,y:1}}`. Порядок ключей JSON
   семантически незначим, но `ToArguments()` отдаёт значения в порядке
   перечисления словаря, а DSL-команда ожидает `(ship, delta)`. Воспроизведено
   дважды на нетронутом дереве:
   `{"delta":…,"objectId":…}` → `commandExecuted=true`,
   `error="Expected IGameItem or item id, got 'GameEngine.Abstractions.Vector2'. (Parameter 'value')"`,
   `tick=0`, `Position=(0,0)`;
   `{"objectId":…,"delta":…}` → `error=null`, `tick=1`, `Position=(2,1)`.
   Последствия: (а) `tools/verify.ps1` падает на шаге HTTP smoke (PowerShell
   `ConvertTo-Json` выдаёт `delta` первым) — официальный шлюз **красный**, хотя
   `docs/TZ.md` §14, `docs/traceability.md` и `docs/solid-review.md` заявляют
   зелень; (б) любой внешний клиент, сериализующий JSON в другом порядке,
   получает либо ошибку, либо **молча другое поведение** — самый опасный
   вариант, когда типы аргументов совпадают; (в) `HttpTests.Runtime_accepts_http_style_command_and_advances_tick`
   проходит только потому, что литерал словаря в тесте случайно стоит в нужном
   порядке — тест хрупкий и создаёт ложное чувство покрытия.
   Это не флак среды: порядок ключей JSON не является частью контракта, значит
   дефект в движке, а не в шлюзе.

2. **`LockRecursionException` на пути совместимости `GameIoC.Resolve`
   (находка №6 отмечена «закрыто» — неверно).**
   Файлы: `src/GameEngine.IoC/GameIoC.cs:111-136`, `:209-220`, `:233-246`.
   Сценарий поломки: внешний код (или сам преподавательский IoC) ставит текущий
   scope напрямую через `IoC.Scope.Current.Set`, минуя `GameScopes`. Тогда
   `FindRegistration` возвращает `ScopeChainIsKnown = false`, и `Resolve`
   уходит в fallback `App.Ioc.Resolve<T>` **под `ReadScopeLock`**
   (`GameIoC.cs:132-135`). Фабрика внутри вызывает `GameIoC.Register`:
   `EnsureNoActiveResolve` пропускает вызов (счётчик `_resolveDepth` не
   увеличивался — его увеличивает только `InvokeFactory`, а здесь фабрику
   вызывает контейнер), и `Register` берёт `WriteScopeLock`. Итог —
   воспроизведённый `LockRecursionException: Write lock may not be acquired with
   read lock held`. Ровно тот симптом, который в `docs/solid-review.md:17` и
   `docs/refactoring-plan.md:16` объявлен устранённым; тесты проекта его не
   покрывают, так как идут только через «свой» scope.

3. **Откат `WorldTransactionCommand` поверхностный — TZ FR-13 обещает больше,
   чем делает код.**
   Файлы: `src/GameEngine.Runtime/WorldTransactionCommand.cs:142-160` (снимок),
   `:164`, `:194-271` (восстановление); `docs/TZ.md` FR-13 («объекты и их
   свойства», «откатывает всё»).
   Сценарий поломки: правило или команда мутирует значение свойства на месте
   (`List`, `Dictionary`, любой изменяемый объект в property bag) и затем
   падает. `CaptureWorld` кладёт в снимок **новую `Dictionary` со старыми
   ссылками на значения**, поэтому после отката мутация сохраняется.
   Воспроизведено: `Tags=[a,b]` вместо `[a]`. Это не косметика: заявленный
   контракт транзакции — основание утверждения «ошибка правила не портит
   состояние», и для игр с инвентарём, списками или вложенными структурами это
   тихая порча состояния.

4. **`CanonicalJson` не каноничен: типизированные вложенные словари и культура
   потока.**
   Файлы: `src/GameEngine.Runtime/CanonicalJson.cs:82-90`, `:222-223`;
   `src/GameEngine.Runtime/CommandQueue.cs:261-269`; заявления —
   `CanonicalJson.cs:9-10` («не зависит от порядка ключей… и от культуры
   потока»), `docs/solid-review.md:15` (№4 «закрыто»),
   `docs/refactoring-plan.md:12`.
   Сценарий поломки: значение аргумента — `Dictionary<string, string>` или
   `Dictionary<string, double>` (не `object?`). Такой словарь не матчится ни
   одним `case` для словарей, попадает в `IEnumerable`, а его элементы
   `KeyValuePair<,>` — в `default:` → `FormatUnknown` → `object.ToString()`.
   Последствия: (а) порядок ключей наследуется от порядка вставки, поэтому две
   логически одинаковые команды дают разные ключи и **вторая применяется
   повторно** (нарушены FR-13 и AC-11); (б) `KeyValuePair.ToString()`
   форматирует числа под текущей культурой, поэтому один и тот же объект даёт
   разные ключи в `de-DE` и `en-US`. Обе поломки воспроизведены. Парадокс: в
   `GameDefinition.cs:124` тот же проект уже решает эту задачу через
   `IFormattable` + `CultureInfo.InvariantCulture`.
   Оговорка честности: штатный HTTP-путь (`GameHttpRuntime.FromJson:140-144`)
   строит именно `Dictionary<string, object?>`, поэтому этой дыры не задевает;
   она достижима из клиентского SDK/тестов/будущих хостов.

5. **«Автоматический контроль SOLID» не блокирует регрессии и не сообщает
   правду о причине сбоя.**
   Файлы: `.editorconfig` (`dotnet_diagnostic.GE0001..GE0004.severity = warning`),
   `tools/verify.ps1:71-74`, `:168-186`, `src/Directory.Build.props`.
   Сценарий поломки: разработчик добавляет в `src/GameEngine.Commands` метод с
   `item is Ship`. Сборка завершается успешно (exit 0), шлюз считает
   `warnCount = 2`, но помечает `dotnet build` как **OK** (условие только по
   `ExitCode`), тесты `GameEngine.Tests` зелёные. Нарушение ловит только
   `GameEngine.ArchTests`, то есть заявление «severity = error → нарушение
   ломает сборку» из `.editorconfig` не соответствует фактической настройке.
   Второй дефект шлюза: при падении HTTP smoke он печатает ответ **последней**
   попытки тика, а реальная ошибка была в первой — в отчёте видно
   `error=` (пусто) вместо `Expected IGameItem or item id…`, поэтому диагностика
   уводит от причины.

6. **ISP-тест можно обойти наследованием; 2 из 29 архитектурных тестов сейчас
   вырождены.**
   Файлы: `tests/GameEngine.ArchTests/SolidStructureTests.cs:28-29`,
   `:171-182`; `src/GameEngine.Abstractions/IGameWorld.cs:78-85`.
   Сценарий: `Abstractions_interfaces_have_at_most_8_members` считает
   `DeclaredOnly`, поэтому `IGameWorld` (0 собственных членов, 22 унаследованных)
   проходит как узкий контракт. Любой широкий интерфейс обходится тем же
   приёмом. Дополнительно `DocumentedIspViolations` пуст, поэтому
   `Documented_ISP_violations_are_fixed` и
   `Documented_ISP_violations_are_real_and_documented` всегда зелёные.

7. **В ядре осталась игровая лексика, которую обе проверки намеренно не видят.**
   Файл: `src/GameEngine.Commands/CombatCommands.cs:92-100`.
   `ShootCommand` — обобщённая команда ядра — жёстко задаёт имя события
   `"ProjectileSpawned"` и текст `"Projectile '…' was spawned."`.
   `CorePurityTests` заменяет строковые литералы пробелами
   (`CSharpTextScanner.BlankCommentsAndLiterals`), а идентификатор `projectile`
   написан со строчной буквы и не матчится case-sensitive маркером. Формально
   NFR-04 говорит про `if (obj is Ship)` и не нарушено; фактически `Ship`,
   `Meteor`, `FuelTruck` вынесли в `Policies.SpaceArena`, а «снаряд» оставили в
   ядре — первое, что заметит придирчивый преподаватель.

8. **`GameSession` SRP не разрезан и ничем не защищён (Ш9 «нет»).**
   Файл: `src/GameEngine.Runtime/GameSession.cs` (344 строки): lifecycle,
   очередь, tick, правила, метрики, события, преобразование ошибок,
   restore-хуки (`MarkInitialized`, `SynchronizeMetrics`). Архитектурного теста
   на размер класса нет, поэтому долг может только расти. В
   `refactoring-plan.md:20` это честно отмечено как невыполненное.

9. **`Runtime` всё ещё делает downcast к конкретному миру — тот самый приём,
   который убрали из IoC.**
   Файл: `src/GameEngine.Runtime/WorldTransactionCommand.cs:164`
   (`if (world is GameWorld concreteWorld)`), плюс `RestoreWorldThroughPorts` с
   оговоркой в XML-doc, что у «чужого» мира лишние записи property bag и player
   team могут остаться. Находка №9 (Ш7 «нет») не закрыта, поэтому кастомный
   `IGameWorld` не получает ни полноценного отката, ни сериализации.

10. **Двойной учёт метрик при ошибке правила.**
    Файл: `src/GameEngine.Runtime/GameSession.cs:235`, `:248-251`, `:329-343`.
    Сценарий: команда выполнилась → `Metrics.OnCommandExecuted()`
    (`CommandsExecuted++`), затем правило упало → `ReportRuleFailure` вызывает
    `Metrics.OnCommandFailed()` (`CommandsFailed++`). Одна команда попадает и в
    «исполнено», и в «ошибки». Тестом не зафиксировано; `TicksPerSecond`
    вообще не ассертится ни в одном тесте (подтверждено поиском:
    `CommandsFailed` встречается один раз — `WorldTransactionTests.cs:187`,
    `TicksPerSecond` — ни разу).

11. **Сериализация по-прежнему связана с конкретными `GameSession`/`GameWorld`.**
    Каталог: `src/GameEngine.Serialization`; `docs/refactoring-plan.md:18`
    (Ш7 «нет»). Порты `ISnapshotSource`/`IRestorableWorld` не введены, поэтому
    NFR-03 в этой ветке выполняется только формально — «зависимость через
    интерфейс» подменена зависимостью от класса.

12. **`docs/traceability.md` противоречит сам себе по числам тестов.**
    Файл: `docs/traceability.md:41` (FR-19 — «81 `[Fact]`»), `:55` (NFR-09 —
    «81 + 27 (итого 108)»), `:84` (G-07 — то же) против §7 и `docs/TZ.md:992`
    («106 + 29 + 27 = 162»). Фактически верно 162. Для NFR-06/NFR-10 это прямая
    претензия: документ, на который ссылается Definition of Done, содержит
    устаревшие числа без пометки «история».

13. **Остальные признанные долги, по коду подтверждённые:** Ш8 (статический
    `GameScopes` в `GameSession.cs:203` и `InSeparateScopeCommand`), Ш12
    (`GameBuilder.Build()` меняет thread-local scope через `GameScopes.New`;
    два разных текста ошибки `Resolve` — воспроизведено), Ш11 (`DslCommand`
    держит собственный rollback), Ш14/№18 (`InMemoryGameEventSink` без
    синхронизации, при том что он используется всеми параллельными играми в
    `Parallel_games_keep_their_own_scope_and_state`), FR-01 CLI `run --file`
    (разбор аргументов в локальной функции `src/GameEngine.Demo/Program.cs:11`,
    тестов нет), FR-19 (`[Theory]`/`[InlineData]` = 0 — параметризации нет).

---

## 5. Вопросы, которые задаст придирчивый преподаватель

1. **«Ваш шлюз `verify.ps1` зелёный?»**
   Нет. На нетронутом дереве он красный: HTTP smoke падает, exit 1, при том что
   `docs/TZ.md` §14 и `docs/traceability.md` заявляют полную зелень. Причина —
   §4.1: аргументы команды связываются по порядку ключей JSON.

2. **«Покажите, что архитектурный тест не всегда зелёный».**
   Показано: мутация с `Ship`/`for` валит 4 теста, ссылка `Runtime → Dsl` валит
   `Runtime_does_not_depend_on_Dsl`. Тесты настоящие, но 2 из 29 (ISP-белый
   список) сейчас вырождены.

3. **«Вы писали, что фабрики больше не вызываются под локом. Где это
   проверено?»**
   Нигде. Тесты покрывают только путь через «свой» `Scope`. На пути
   совместимости (`GameIoC.cs:132-135`) фабрика вызывается под read-lock, и
   `Register` из неё даёт `LockRecursionException` — воспроизведено.

4. **«Транзакция реально откатывает состояние?»**
   Только скалярные поля и состав объектов. Изменяемое значение свойства
   (список/словарь в property bag) переживает откат — воспроизведено; FR-13
   обещает «объекты и их свойства».

5. **«Ключ идемпотентности канонический?»**
   Для плоских аргументов и вложенных `Dictionary<string, object?>` — да. Для
   вложенных типизированных словарей — нет, и он зависит от культуры потока;
   вторая логически та же команда принимается.

6. **«Почему команда с теми же аргументами то работает, то нет?»**
   Потому что `ToArguments()` теряет имена аргументов и берёт значения в порядке
   словаря. Порядок ключей JSON не значим, а поведение движка от него зависит.

7. **«Анализатор действительно защищает сборку?»**
   Нет. GE0001–GE0003 = `warning`; шлюз не падает на предупреждениях. Регрессия
   проходит `dotnet build` и `verify.ps1`, ловится только ArchTests.

8. **«ISP: `IGameWorld` узкий?»**
   У него 0 объявленных членов и 22 унаследованных. Тест считает только
   объявленные, поэтому «узость» достигается агрегацией, а не дроблением
   зависимостей потребителей.

9. **«Сколько тестов и сколько параметризованных?»**
   162 `[Fact]`, `[Theory]`/`[InlineData]` — 0. Однотипные проверки
   дублируются; групповое покрытие FR-19 по букве есть, параметризации нет, и
   это признано в `traceability.md`.

10. **«Что с SRP `GameSession` и с числами в трассируемости?»**
    `GameSession` не разрезан: 344 строки, семь причин изменения,
    `GameLifecycle`/`TickExecutor` отсутствуют (Ш9), архитектурного теста нет.
    Числа расходятся: FR-19/NFR-09/G-07 называют 81 и 108, фактически 106 и 162.

---

## 6. Что я НЕ проверял

* **Не читал полностью** `docs/dsl.md`, `docs/serialization.md`, `docs/ioc.md`,
  `docs/abstractions.md`, `docs/analyzers.md`, `README.md`, `HANDOFF.md`,
  `docs/implementation-plan.md`, `docs/git-strategy.md`, `docs/pull-requests.md`;
  разделы ТЗ, кроме 3/5/6/8/11/14; `docs/refactoring-plan.md` — только «Статус
  выполнения» и разд. 5.
* **Не читал исходники целиком**: `GameEngine.Dsl` (лексер/парсер/компилятор),
  `GameEngine.Serialization` (кроме упомянутых мест), `GameEngine.Adapters`
  (кроме затронутых находками мест), `GameEngine.Demo`, `GameEngine.Http`
  (кроме `FromJson`) — семантика DSL, корректность дельт горячей миграции и
  качество JSON-конвертеров проверены **только** прогоном существующих тестов,
  а не собственным анализом.
* **Не проверял HTTP-часть системно**: только шаги из `verify.ps1` и ручной
  сценарий «enqueue → tick → state» с двумя порядками ключей. Реальные задержки,
  переподключение клиентов, поведение под нагрузкой сверх `N=6, M=25` из
  имеющегося теста не проверялись.
* **Не проверял производительность** и отсутствие deadlock/livelock под
  длительной конкуренцией — теста на таймаут тика в проекте нет.
* **Не запускал** `tools/publish-history.ps1`, CI-workflow, `git` (запрещено) —
  история коммитов, ветки и PR не оценивались.
* **Не проверял** `SpaceArena/` и `repo_last_semester/` (архив, по AGENTS.md не
  трогаем).
* **Не оценивал** качество документации по существу (полнота, соответствие
  грамматике DSL) — только факт наличия и внутреннюю согласованность чисел.

---

## 7. Итоговая оценка готовности

**Состояние рабочего дерева после ревью (проверено в конце работы):**

* `dotnet build AdaptiveGame\GameEngine.sln -v:minimal` — **0 warnings, 0 errors**;
* `GameEngine.Tests` — **106/106** зелёные, пропущено 0;
* `GameEngine.ArchTests` — **29/29** зелёные, пропущено 0;
* `GameEngine.Analyzers.Tests` — **27/27** зелёные, пропущено 0;
* **официальный шлюз `pwsh -File AdaptiveGame\tools\verify.ps1` — КРАСНЫЙ:**
  `[FAIL] http smoke`, «ПРОВАЛЕНО проверок: 1», exit 1; 9 из 10 проверок OK
  (сборка, 3 тестовых проекта, demo без аргументов, demo по `chess.game`,
  `starships.game`, `tanks.game`);
* мутационный файл `src/GameEngine.Commands/__MutationProbe.cs` удалён,
  `src/GameEngine.Runtime/GameEngine.Runtime.csproj` восстановлен из резервной
  копии (ссылки на `GameEngine.Dsl` в нём нет), временная программа-проба и
  файлы `%TEMP%` (`reviewprobe`, `http-*.log`) удалены; в `AdaptiveGame`
  изменён **только** этот файл отчёта.

**Готово к защите (доказано):** DSL-загрузка и две игры в одном процессе,
генерация адаптеров через `DispatchProxy` без ручных классов, auto/custom
стратегии и ключи по полному имени контракта, наследование и полиморфизм
адаптеров, IoC со scope/parent lookup/thread-local, `InSeparateScopeCommand` с
восстановлением при исключении, macro-композиции, ограниченная очередь с
монотонным `Sequence`, snapshot → JSON → snapshot, холодная и горячая миграция,
lifecycle `Pause/Stop/Start/Resume`, отсутствие `is Ship` в ядре и правильное
направление зависимостей. Тесты по этим пунктам действительно падают при
внесении нарушения — главная сильная сторона проекта.

**Стоит доработать до защиты (по убыванию отдачи):**

1. Починить связывание аргументов: `ToArguments()`/`Scope.Resolve` должны
   сопоставлять аргументы **по именам параметров** команды, а не по порядку
   ключей словаря; добавить тест «два порядка ключей JSON дают одинаковый
   результат» и прогнать `tools/verify.ps1` до зелёного. Без этого пункта
   шлюз красный и HTTP-контракт неверен.
2. Закрыть fallback-путь `GameIoC.Resolve` (вызов фабрики вне read-lock либо
   перенос проверки `_resolveDepth` и на этот путь) и добавить тест на
   `Register` из фабрики для «чужого» scope — иначе заявление №6 ложно.
3. Сделать снимок `WorldTransactionCommand` глубоким (или явно сузить контракт
   TZ FR-13 до «скалярных свойств и состава объектов») и добавить тест на
   мутацию изменяемого значения.
4. В `CanonicalJson` обрабатывать произвольный `IDictionary`/`IEnumerable<KeyValuePair<,>>`
   с сортировкой ключей и инвариантным форматированием (или бросать
   `NotSupportedException` вместо `FormatUnknown`), плюс тесты на типизированный
   словарь и на `de-DE`.
5. Поднять GE0001–GE0004 до `error` (или заставить `verify.ps1` падать при
   `warnCount > 0`) и починить диагностику шлюза, чтобы он печатал ошибку первой
   упавшей попытки, а не последней.
6. Привести `docs/traceability.md` (строки 41, 55, 84) к 106/162; убрать игровую
   лексику `Projectile` из `GameEngine.Commands/CombatCommands.cs` или явно
   обосновать; усилить ISP-тест учётом унаследованных членов.

**Общий вердикт:** по функциональности и архитектуре ядра проект **близок к
готовности** (уровень «хорошо»), но **не готов к защите в текущем виде**: его
собственный шлюз красный из-за реального дефекта связывания аргументов в
публичном HTTP-контракте, три «закрытые» находки закрыты частично, а
автоматический контроль SOLID не может остановить регрессию. Наиболее вероятные
вопросы на защите — §5.1, §5.3, §5.4, §5.6 и §5.7.
