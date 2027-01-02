# Матрица трассируемости требований: AdaptiveGame

**Дата:** 2026-11-28
**Источник требований:** [TZ.md](TZ.md) (версия 1.1)
**Область:** `AdaptiveGame/src` (реализация) и `AdaptiveGame/tests` (тесты)

## 1. Как читать таблицу

* Пути указаны относительно `AdaptiveGame/`; `файл:строка` — номер строки из поиска по
  исходникам на 2026-11-28, а не «примерно там».
* Колонка **Реализация** — минимальный набор типов/членов, доказывающих требование.
* Колонка **Тест** — только реальные имена тестовых методов с файлом и строкой
  атрибута/объявления. Если теста нет — пишется `пробел`.
* **Статус:** `покрыто` — есть реализация и закрывающий тест; `частично` — реализация
  есть, тест покрывает требование не полностью; `пробел` — теста нет.
* Ссылки `файл:строка` без префикса `src/` или `tests/` не встречаются: все пути полные
  от корня `AdaptiveGame/`.

## 2. Функциональные требования (FR-01…FR-19)

| Требование | Приоритет | Реализация (файл:строка или тип) | Тест (файл: имя теста) | Статус | Комментарий |
|---|---|---|---|---|---|
| FR-01. Загрузка описания игры | Must | `src/GameEngine.Dsl/DslLexer.cs:44`, `DslParser.cs:14` (`Parse`), `DslCompiler.cs:22` (`CompileFile`), позиция ошибки `DslParser.cs:574`; CLI-разбор `src/GameEngine.Demo/Program.cs:11` (+ `GetDslFiles`: `run` / `--file`) | `tests/GameEngine.Tests/DslTests.cs:315` `Dsl_compiles_from_game_file`; `DslTests.cs:461` `Parser_reports_line_and_column_for_malformed_game_file`; `DslTests.cs:348` `Two_game_files_load_in_one_process_and_run_in_different_scopes` | покрыто | Разбор, текст ошибки с позицией и повторная загрузка двух файлов в одном процессе подтверждены. Сам CLI-разбор `run --file` тестами не покрыт (Demo вне тестового проекта). |
| FR-02. Описание команд и состава | Must | `src/GameEngine.Dsl/DslParser.cs:152` (команды), `DslAst.cs:59` `DslCommandDefinition`, операторы `DslAst.cs:71-103` (check/call/let/if/spawn/destroy/return); композиция `src/GameEngine.Commands/MacroCommand.cs:6`, `:48` `InitializeGameCommand`; `src/GameEngine.Abstractions/CapabilityCommandFactory.cs:8` | `tests/GameEngine.Tests/BuilderAndCommandTests.cs:40` `Builder_creates_macro_and_starts_game`; `:53` `Movement_capability_resolves_to_macro_move`; `tests/GameEngine.Tests/DslTests.cs:13` `Ship_dsl_compiles_and_moves_with_fuel_check`; `:426` `Dsl_local_variables_can_hold_vectors`; `:525` `Dsl_supports_dotted_types_spawn_destroy_return_and_rollback` | покрыто | Macro/sequence, предусловия `check`, вложенные вызовы, аргументы и локальные переменные, привязка команды к типу объекта — всё есть в DSL и закрыто тестами. |
| FR-03. Произвольное перемещение | Must | `src/GameEngine.Commands/MovementCommands.cs:217` `MoveCommand`, `:34` `MoveForwardCommand`, `:135` `CheckPositionCommand` (правило зоны отдельно от движения), `:62` `SpendFuelCommand`; семантика задаётся DSL-файлом | `tests/GameEngine.Tests/DslTests.cs:107` `Tank_dsl_uses_its_own_movement_formula`; `:156` `Knight_dsl_validates_chess_rule_without_engine_changes`; `:203` `Knight_dsl_rejects_illegal_move`; `tests/GameEngine.Tests/SpawnAndRejectionTests.cs:40` `CheckPosition_rejects_object_outside_bounds`; `tests/GameEngine.Tests/BuilderAndCommandTests.cs:211` `Knight_movement_is_defined_by_capability_not_core` | покрыто | Вектор (корабль), клетки (танк), буква «Г» (конь) и запрет выхода за зону покрыты раздельными тестами; запрет зоны — `check`/`CheckPositionCommand`, а не `if` в `MoveCommand`. Телепорт-семантика отдельным тестом не закрыта. |
| FR-04. Адаптеры по интерфейсу | Must | `src/GameEngine.Adapters/DispatchProxyAdapterFactory.cs:37` (`Create<T>`), `:18` (`RegisterMethodHandler`); `GameItemAdapterProxy.cs:26` (`Invoke`); сборка `AdapterFactoryBuilder.cs:9`; доступ к свойствам `GameItemPropertyAccessor.cs:16` | `tests/GameEngine.Tests/AdapterTests.cs:55` `Auto_strategy_reads_and_writes_property_bag`; `:119` `Adapter_methods_can_be_delegated_to_registered_handler`; `:157` `Auto_strategy_writes_to_custom_mutable_item_without_concrete_GameItem` | покрыто | Реализация — `DispatchProxy` (`GameItemAdapterProxy.cs:7`). Ручного класса-адаптера в тестах нет: единственный класс со словом «Adapter» в `tests/GameEngine.Tests` — сам `AdapterTests` (`AdapterTests.cs:8`). В тестах используется узкий контракт `ITestMoving` (`TestContracts.cs:5`), а не `IMovingObject`. |
| FR-05. Автоматические стратегии свойств | Must | `src/GameEngine.Adapters/AutoPropertyStrategy.cs:11`, кэш `:13` (`ConcurrentDictionary<(Type,string), PropertyInfo?>`), поиск по базовым типам `:66-78`, понятные ошибки `:33`, `:62` | `tests/GameEngine.Tests/AdapterTests.cs:55`; `:139` `Auto_strategy_finds_and_writes_inherited_clr_property`; `:187` `Missing_property_throws_with_full_key` | покрыто | Наследование CLR-свойств подтверждено через `DerivedTestItem : GameItem` (`TestContracts.cs:70`); ошибка отсутствующего свойства содержит полный ключ. |
| FR-06. Пользовательские стратегии | Must | `src/GameEngine.Abstractions/IPropertyStrategy.cs:4`, `:15` `ReadOnlyPropertyStrategy`; атрибут `PropertyStrategyAttribute.cs:8`; `src/GameEngine.Adapters/PropertyStrategyRegistry.cs:22` (`RegisterFromAssembly`), `:40` (`RegisterFromAssemblies`); `AdapterFactoryBuilder.cs:9` | `tests/GameEngine.Tests/AdapterTests.cs:75` `Custom_strategies_are_separated_by_contract_full_name`; `:175` `Read_only_strategy_rejects_write_with_clear_error`; политики — `tests/GameEngine.Tests/TestPolicies.cs`, `TestContracts.cs:90-107` | покрыто | Метаданные задаются assembly-атрибутами в отдельной policy-сборке; замена сборки меняет набор стратегий. Внешний JSON-policy-файл (открытый вопрос ТЗ №4) не реализован — это допускалось. |
| FR-07. Ключи зависимостей по полному имени | Must | `src/GameEngine.Abstractions/PropertyKey.cs:7` (`record struct PropertyKey`), `:9`/`:14` (`For`, `Type.FullName`), `:25` (`ToString`); потребление `PropertyStrategyRegistry.cs:13`, `GameItemPropertyAccessor.cs:16` | `tests/GameEngine.Tests/AdapterTests.cs:75`; `:97` `More_specific_contract_strategy_overrides_base_strategy` | покрыто | Ключ строится по контракту (`IShip.Velocity` / `ITank.Velocity`), не по runtime-типу сгенерированного прокси. |
| FR-08. Наследование и полиморфизм | Must | `src/GameEngine.Adapters/GameItemAdapterProxy.cs:83-98` (`EnumerateKeys`: объявленный контракт → `GetInterfaces()` → `BaseType`), `:57-68` (`ReadWithInheritance`), `:70-81`; fallback обработчиков по базовому контракту `DispatchProxyAdapterFactory.cs:62-68`; порты `src/GameEngine.Abstractions/Ports.cs:13` (`IMovingObject`) | `tests/GameEngine.Tests/AdapterTests.cs:88` `Derived_contract_uses_base_strategy_when_specific_one_is_missing`; `:97`; `:110` `Polymorphic_call_through_base_contract_uses_declared_specific_adapter` | покрыто | Приоритет у более конкретного ключа; при полиморфном вызове через базовый контракт используется стратегия объявленного контракта. Наследование `GameItem`-классов — см. FR-05. |
| FR-09. IoC: Register/Resolve | Must | `src/GameEngine.IoC/GameIoC.cs:86` (`Resolve<T>`), `:106` (`Resolve`), `:145` (`Register`), `:156` (`RegisterInScope`); parent lookup `Scope.cs:31-43`; ошибки `GameIoC.cs:99`, `:119` | `tests/GameEngine.Tests/IoCAndScopeTests.cs:45` `Resolve_falls_back_to_parent_scope_and_child_can_override`; `:74` `Missing_key_and_type_mismatch_raise_clear_errors` | покрыто | Контейнер — внешний (`core.dll`, `scopes.dll`), движок даёт фасад. Ключ-строка и фабрика `Func<object[], object>` сохранены; поведение при отсутствии ключа и несовпадении типа проверено. |
| FR-10. Скоупы | Must | `src/GameEngine.IoC/Scope.cs:10` (`Id`, `Parent`, `IsRoot`, словарь регистраций `:12-13`), `:31` (`Resolve`), `:46` (`Register`); root `GameIoC.cs:31`, `:49`; создание дочерних `GameScopes.cs:43` (`CurrentSet`), `:69` (`New`) | `tests/GameEngine.Tests/IoCAndScopeTests.cs:45`; `:190` `Same_key_resolves_to_different_commands_in_different_scopes`; `tests/GameEngine.Tests/DslTests.cs:348` | покрыто | Одинаковый ключ в дочернем scope перекрывает родительский; root — общий, game scope — не потокобезопасный `Dictionary` (как и разрешено ТЗ). |
| FR-11. Текущий scope и thread-local | Must | `src/GameEngine.IoC/GameScopes.cs:18` (`Current`), `:43` (`CurrentSet`), `:51` (`CurrentSetCore`), `:62` (запись через IoC преподавателя), диагностика `:10` (`ConcurrentDictionary<int,string> ThreadScopes`); источник истины — ThreadLocal преподавателя (`:28-33`) | `tests/GameEngine.Tests/IoCAndScopeTests.cs:115` `Current_scope_is_thread_local`; `:159` `Root_scope_supports_concurrent_register_and_resolve`; `:177` `Root_registration_is_visible_from_another_thread_without_manual_scope_setup`; `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs:84` `Parallel_games_keep_their_own_scope_and_state` | покрыто | Ровно схема ТЗ: `ThreadLocal<IScope>` как истина + вспомогательный словарь thread id → scope для диагностики. |
| FR-12. Команда-матрёшка для scope | Must | `src/GameEngine.IoC/InSeparateScopeCommand.cs:6` (`ICommand`), `:19-27` (`previous` → `CurrentSet` → `try/finally` → восстановление) | `tests/GameEngine.Tests/IoCAndScopeTests.cs:138` `InSeparateScopeCommand_restores_scope_and_supports_nesting`; `:213` `InSeparateScopeCommand_restores_scope_after_exception` | покрыто | Закрыты оба требования: вложенность и восстановление исходного scope при исключении. |
| FR-13. Исполнение игры | Must | `src/GameEngine.Runtime/GameSession.cs:161` (`Tick`), `:247` (`Run`), `:130` (`Enqueue`); `CommandQueue.cs:51` (`Enqueue`), `:81` (монотонный `Sequence`), `:69` (дубликат), `:76` (переполнение), `:27` (`MaxSize`); правила `RuleEngine.cs:28`; события `src/GameEngine.Abstractions/GameEvent.cs:8` | `tests/GameEngine.Tests/RuleEngineTests.cs:43` `Rules_run_after_command_and_before_tick_increment`; `:65` `Rule_failure_is_reported_and_does_not_increment_tick`; `tests/GameEngine.Tests/BuilderAndCommandTests.cs:129` `Queue_rejects_duplicate_and_full`; `tests/GameEngine.Tests/SpawnAndRejectionTests.cs:74` `Macro_preserves_command_rejected_exception`; `tests/GameEngine.Tests/SerializationTests.cs:333` `Restored_queue_continues_sequence_after_world_sequence` | покрыто | Монотонный `Sequence`, ограничение очереди, идемпотентность и порядок «команда → правила → tick» покрыты. Теста на отсутствие deadlock/livelock и на порядок при конкурентном `Enqueue` нет (см. §6, п.3). |
| FR-14. Сериализация состояния | Must | `src/GameEngine.Serialization/GameSnapshot.cs:42` (`GameSnapshot`: версия, hash, tick, sequence, RNG, scopes, objects, queue, результат), `:26` `ScopeRegistrationSnapshot` (описатели), `:8` `CommandEnvelopeSnapshot`; `GameSnapshotSerializer.cs:7`, `:13`; JSON и конвертеры `SnapshotJson.cs:10-21`, `:30` (`ObjectValueJsonConverter`); сборка `GameSnapshotFactory.cs:6` | `tests/GameEngine.Tests/SerializationTests.cs:59` `Snapshot_roundtrip_preserves_state_and_queue`; `:318` `Snapshot_json_contains_descriptors_but_no_live_delegates`; `:102` `Snapshot_scope_registrations_are_descriptors_without_delegates`; `:139` `Restore_rejects_unknown_snapshot_format_version`; `:196` `Restored_snapshot_replays_remaining_commands_to_same_final_tick`; `:301` `Snapshot_restores_rng_state_and_continues_sequence` | покрыто | Делегаты, `Type`, `PropertyInfo` и сервисы не сериализуются (проверено тестом `:318`); формат версионируется, `Vector2` и полиморфные значения — через конвертер. |
| FR-15. Холодная миграция | Must | `src/GameEngine.Serialization/SnapshotRestorer.cs:119` (`GameMigrator`), `:122` (`Cold`), `:129` (`ColdAdditive`), `:14` (`Restore`); совместимость `MigrationCompatibility.cs:5`; `GameHost.cs:70` (`StartFromSnapshot`), `:83` (`StartFromLastSnapshot`) | `tests/GameEngine.Tests/SerializationTests.cs:153` `Cold_migration_continues_a_paused_game_with_pending_commands`; `:232` `Cold_migration_marks_target_initialized_without_reinitializing`; `:245` `Cold_migration_rejects_definition_hash_mismatch_by_default`; `:256` `Cold_migration_can_allow_explicit_additive_property`; `:383` `Snapshot_preserves_idempotency_history_across_restart` | покрыто | Hash-mismatch → отказ, продолжение `Sequence` и неповторное исполнение уже выполненных команд подтверждены. Передача по сети и переподключение клиентов вне объёма (разд. 3 ТЗ). |
| FR-16. Горячая миграция | Should (Must к защите) | `src/GameEngine.Serialization/HotMigrationReplica.cs:36`, `:53` (`ApplyDelta`), `:67` (`Duplicate`), `:70`/`:80` (`HotMigrationGapException`), `:96` (`ApplySnapshot`); `SnapshotRestorer.cs:133` (`Hot`) | `tests/GameEngine.Tests/SerializationTests.cs:269` `Hot_migration_applies_snapshot_to_running_session_with_same_definition`; `:290` `Hot_migration_rejects_definition_hash_mismatch`; `:444` `Hot_replica_applies_delta_and_ignores_duplicate`; `:473` `Hot_cutover_stops_old_leader_and_replica_accepts_commands`; `:523` `Hot_replica_detects_gap_and_requires_full_snapshot`; `:117` `Delta_can_reconstruct_target_snapshot` | покрыто | Закрыты все четыре требования: идемпотентность дельт, обнаружение разрыва `Sequence` с запросом snapshot, безопасная повторная доставка, остановка старого лидера после cutover. |
| FR-17. Остановка и перезапуск | Must | `src/GameEngine.Runtime/GameSession.cs:68` (`Start`), `:94` (`Pause`), `:104` (`Resume`), `:114` (`Stop`); `src/GameEngine.Serialization/GameHost.cs:34` (`Pause`), `:36` (`Resume`), `:38` (`Snapshot`), `:44` (`Stop`), `:57` (`StartNew`), `:70` (`StartFromSnapshot`) | `tests/GameEngine.Tests/RuntimeLifecycleTests.cs:37` `Paused_game_rejects_commands_and_resumes_without_losing_state`; `:67` `Stop_keeps_state_and_requires_explicit_restart`; `:88` `Start_cannot_run_initialization_twice`; `tests/GameEngine.Tests/SerializationTests.cs:566` `Host_pause_snapshot_stop_restore_and_resume_round_trip`; `:599` `Host_start_new_uses_explicit_new_game_mode` | покрыто | Режим после `Start` задаётся явно: `StartNew` против `StartFromSnapshot` — обе ветки покрыты тестами. |
| FR-18. Наблюдаемость и нагрузка | Should | `src/GameEngine.Runtime/GameMetrics.cs:21` (`GameMetrics`: `QueueCount` `:52`, `CommandsEnqueued/Executed/Rejected/Failed` `:54-60`, `Ticks` `:62`, `TicksPerSecond` `:17` при `Capture` `:75`), `:152` (`GameMetricsRegistry`), `:157` (`ActiveGames`); thread id → scope `GameScopes.cs:10`; HTTP-демо `src/GameEngine.Http/GameHttpRuntime.cs:34` | `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs:46` `Metrics_track_queue_ticks_scope_and_active_games`; `:84` `Parallel_games_keep_their_own_scope_and_state` (6 игр × 25 команд); `tests/GameEngine.Tests/HttpTests.cs:28` `Runtime_accepts_http_style_command_and_advances_tick` | покрыто | Все перечисленные метрики есть, включая `TicksPerSecond` и ошибки команд. Нагрузочный сценарий N=6, M=25 без потери состояния и гонок подтверждён. Метрики `TicksPerSecond` и согласованность `Ticks` покрыты отдельным тестом (см. §6, п.4); команда при ошибке правила учитывается только как неуспешная — счётчики `CommandsFailed`/`CommandsExecuted` взаимоисключающие (см. XML-doc `GameSession.ReportRuleFailure`). |
| FR-19. Тесты | Must | `tests/GameEngine.Tests/*.cs` — 122 `[Fact]`; `tests/GameEngine.ArchTests/*.cs` — 29; `tests/GameEngine.Analyzers.Tests/*.cs` — 27 (итого **178**) | Группы 1-10: IoC/Scopes/InSeparateScope — `tests/GameEngine.Tests/IoCAndScopeTests.cs`; Adapters/Inheritance — `AdapterTests.cs`; DSL — `DslTests.cs`; Runtime — `BuilderAndCommandTests.cs`, `DslTests.cs:348`; Serialization/Migration — `SerializationTests.cs`; Concurrency — `RuntimeMetricsAndConcurrencyTests.cs:84`; Rules/Rejection — `RuleEngineTests.cs`, `SpawnAndRejectionTests.cs`, `WorldTransactionTests.cs` | покрыто | Все 10 обязательных групп присутствуют. `[Theory]`/`[InlineData]` — 0: параметризации нет, однотипные проверки дублируются `[Fact]`. |

## 3. Нефункциональные требования (NFR-01…NFR-10)

| Требование | Реализация (файл:строка или тип) | Тест (файл: имя теста) | Статус | Комментарий |
|---|---|---|---|---|
| NFR-01. SOLID: ядро не зависит от конкретной игры | `src/GameEngine.Analyzers/ConcreteGameTypeAnalyzer.cs:19` (анализатор), список запрещённых типов `:27-33`, правило `:43`; gate по namespace `AnalyzerGate.cs:16`; ядро без игровой лексики `src/GameEngine.Commands` (обобщённые `SpawnObjectCommand`/`DestroyObjectCommand`), игровая лексика — `src/GameEngine.Policies.SpaceArena` | `tests/GameEngine.Analyzers.Tests/ConcreteGameTypeAnalyzerTests.cs:16`, `:36`, `:62`, `:81`, `:104`, `:135`; `tests/GameEngine.ArchTests/CorePurityTests.cs`; `tests/GameEngine.ArchTests/DependencyDirectionTests.cs` | покрыто | Правило проверяется компилятором (analyzer, 8 тестов) и архитектурными тестами `GameEngine.ArchTests` (29 тестов: чистота ядра, направление зависимостей, ISP/SRP, запрет `for`, отсутствие своего IoC). Мутационная проверка ревьюера: внесение `is Ship` + `for` в ядро валит сборку с диагностиками `error GE0001`/`error GE0003` (правила переведены в `severity = error`) и 4 из 29 архитектурных тестов. |
| NFR-02. OCP: новая игра/команда/стратегия без правки ядра | Игры описаны файлами `games/starships.game`, `games/tanks.game`, `games/chess.game`; валидация нового описания `DslCompiler.cs:37` (`Validate`); запрет зависимости ядра от DSL `src/GameEngine.Analyzers/DslReferenceAnalyzer.cs:15` | `tests/GameEngine.Tests/DslTests.cs:348`; `:156` `Knight_dsl_validates_chess_rule_without_engine_changes`; `tests/GameEngine.Analyzers.Tests/DslReferenceAnalyzerTests.cs:15`, `:33`, `:49`, `:65`, `:81`, `:97`, `:113` | покрыто | Новая игра — новый `.game`-файл; анализатор гарантирует, что ядро не ссылается на DSL-типы. |
| NFR-03. DIP: зависимости через интерфейсы, DI в composition root | Порты: `src/GameEngine.Abstractions/IScope.cs:4`, `IRawScope`, `IAdapterFactory.cs:24`, `Ports.cs:7` (`ICommandResolver`), `IGameWorld.cs:4` (узкие порты `IGameState`/`IGameObjectStore`/`IDestroyedObjectSet`/`IMatchmakingState`/`IRandomState`), `GameRule.cs:45`; composition root: `src/GameEngine.Runtime/GameBuilder.cs:12`, `src/GameEngine.Adapters/AdapterFactoryBuilder.cs:9`, `src/GameEngine.Demo/Program.cs`, `src/GameEngine.Http/GameHttpRuntime.cs:34`; зависимости времени сборки (анализатор) отделены от runtime `src/Directory.Build.props` | `tests/GameEngine.Tests/BuilderAndCommandTests.cs` `GameBuilder_accepts_fake_adapters_and_event_sink` (composition root с двойниками `RecordingAdapterFactory`/`RecordingEventSink`); `tests/GameEngine.ArchTests/DependencyDirectionTests.cs` `Solid_analyzer_is_referenced_as_a_build_time_analyzer_only`; `tests/GameEngine.Tests/IoCAndScopeTests.cs` (`ForeignScope` — своя реализация `IScope`+`IRawScope`) | покрыто | Зависимости идут через интерфейсы, подмена портов в composition root проверена тестом; `IGameWorld` разделён на узкие контракты (ISP), собственная реализация `IScope` работает без приведения к конкретному классу. |
| NFR-04. Никаких `if (obj is Ship)` в движке | Поиск по `src/**/*.cs` по `\b(Ship\|Tank\|Knight\|Meteor\|FuelTruck\|Projectile)\b` даёт только: список запрещённых типов `src/GameEngine.Analyzers/ConcreteGameTypeAnalyzer.cs:27-33`, комментарии `ConcreteGameTypeAnalyzer.cs:15-16`, `:43`, `src/GameEngine.Abstractions/CapabilityCommandFactory.cs:5`; строковые имена типов объектов в Demo `src/GameEngine.Demo/Program.cs:51` (`"ship"`), `:71` (`"tank"`); локальные переменные `src/GameEngine.Commands/CombatCommands.cs:94`, `:144`, `:172`. Проверок вида `is Ship`/`as Tank` нет | `tests/GameEngine.Analyzers.Tests/ConcreteGameTypeAnalyzerTests.cs:104` `All_default_banned_types_are_detected`; `:135` `Interface_check_is_not_reported`; `:163` `Policy_library_namespace_is_not_reported`; `:182` `Test_namespace_is_not_reported` | покрыто | Реальных `is/as/typeof`-проверок конкретной игры в ядре нет; правило принудительно обеспечивается анализатором с тестами. Demo-строки `"ship"`/`"tank"` — имена типов объектов в DSL-демонстрации, не проверки типа. |
| NFR-05. Детерминированный порядок команд | `src/GameEngine.Runtime/CommandQueue.cs:81` (монотонный `++_nextSequence`), `:82` (`CommandEnvelope` с sequence), `:89` (`TryDequeue`, FIFO), `:127` (`OrderBy(Sequence)` при восстановлении), `:135` (отказ при sequence ≤ уже обработанного) | `tests/GameEngine.Tests/SerializationTests.cs:196` `Restored_snapshot_replays_remaining_commands_to_same_final_tick`; `:333` `Restored_queue_continues_sequence_after_world_sequence`; `tests/GameEngine.Tests/BuilderAndCommandTests.cs:129`; `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs` `Concurrent_enqueue_yields_unique_monotonic_sequences` | покрыто | Порядок задан `Sequence`; уникальность и монотонность при конкурентном `Enqueue` из нескольких потоков проверена тестом. |
| NFR-06. Понятные ошибки с ключом, scope и типом | `src/GameEngine.IoC/GameIoC.cs:99`, `:119`; `Scope.cs:41`; `src/GameEngine.Adapters/AutoPropertyStrategy.cs:33`, `:62`; `GameItemAdapterProxy.cs:117`; `CommandQueue.cs:71`, `:77`, `:138`, `:161`; `src/GameEngine.Abstractions/CommandRejectedException.cs:4`; `src/GameEngine.Dsl/DslExceptions.cs:3`, `:17`; `DslCompiler.cs:56`, `:67`, `:82`, `:90`, `:98`, `:145`, `:149` | `tests/GameEngine.Tests/IoCAndScopeTests.cs:74`; `tests/GameEngine.Tests/AdapterTests.cs:175`, `:187`; `tests/GameEngine.Tests/DslTests.cs:461`, `:605` `Spawn_with_unknown_type_is_rejected_by_validator`, `:634` `Unknown_capability_command_is_rejected_by_validator`; `tests/GameEngine.Tests/SerializationTests.cs:139`, `:245` | покрыто | Тексты ошибок включают ключ зависимости/свойства, `Id` scope и имя типа. |
| NFR-07. Потокобезопасность root scope; game scope — один поток | root: `src/GameEngine.IoC/GameIoC.cs:31`, `:49`; регистрации `GameIoC.cs:156` (`RegisterInScope`), `Scope.cs:10` (наследник `Dictionary`); thread-local обёртка и диагностический словарь `GameScopes.cs:10`, `:28-33`; game scope не синхронизирован намеренно | `tests/GameEngine.Tests/IoCAndScopeTests.cs:159` `Root_scope_supports_concurrent_register_and_resolve`; `:177` `Root_registration_is_visible_from_another_thread_without_manual_scope_setup`; `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs:84` | покрыто | Потокобезопасность root обеспечивает IoC преподавателя; тест параллельных register/resolve есть. Game scope — `Dictionary` без блокировок, что соответствует «один поток/актор». |
| NFR-08. Сериализация не тащит UI и инфраструктуру в ядро | Snapshot — только записи данных `src/GameEngine.Serialization/GameSnapshot.cs:3-63`; регистрации как описатели `:26`; очередь как `CommandEnvelopeSnapshot` `:8`; конвертеры `SnapshotJson.cs:30` | `tests/GameEngine.Tests/SerializationTests.cs:318` `Snapshot_json_contains_descriptors_but_no_live_delegates`; `:102` `Snapshot_scope_registrations_are_descriptors_without_delegates` | покрыто | UI в ядре отсутствует (UI вне объёма, разд. 3 ТЗ); в JSON нет делегатов и живых сервисов. |
| NFR-09. Покрытие ключевых сценариев тестами | 122 `[Fact]` в `tests/GameEngine.Tests` + 29 в `tests/GameEngine.ArchTests` + 27 в `tests/GameEngine.Analyzers.Tests` (итого **178**, пропущенных 0) | Все AC-01…AC-11 закрыты — см. §4 | покрыто | 11 из 11 приёмочных сценариев имеют минимум один тест. |
| NFR-10. Документация DSL и миграции | `docs/dsl.md` (15 969 Б), `docs/serialization.md` (8 579 Б), `docs/ioc.md` (4 867 Б), `docs/abstractions.md` (10 847 Б), `docs/analyzers.md` (6 639 Б), `docs/implementation-plan.md` (12 276 Б), `README.md`, `HANDOFF.md` | пробел (не тестируемо) | покрыто | Документация присутствует по обеим темам (DSL и миграция). Тест «примеры из doc компилируются» отсутствует; ТЗ этого не требует (см. §6, п.7). |

## 4. Приёмочные сценарии (AC-01…AC-11)

| Сценарий | Закрывающие тесты (файл: имя теста) | Статус |
|---|---|---|
| AC-01. Два мира, один ключ | `tests/GameEngine.Tests/IoCAndScopeTests.cs:190` `Same_key_resolves_to_different_commands_in_different_scopes`; `tests/GameEngine.Tests/DslTests.cs:348` `Two_game_files_load_in_one_process_and_run_in_different_scopes`; `tests/GameEngine.Tests/BuilderAndCommandTests.cs:95` `Intent_command_resolves_capability_from_current_scope` | покрыто |
| AC-02. Шахматный конь | `tests/GameEngine.Tests/DslTests.cs:156` `Knight_dsl_validates_chess_rule_without_engine_changes`; `DslTests.cs:203` `Knight_dsl_rejects_illegal_move`; `tests/GameEngine.Tests/BuilderAndCommandTests.cs:211` `Knight_movement_is_defined_by_capability_not_core` | покрыто |
| AC-03. Одинаковые имена свойств | `tests/GameEngine.Tests/AdapterTests.cs:75` `Custom_strategies_are_separated_by_contract_full_name`; `AdapterTests.cs:97` `More_specific_contract_strategy_overrides_base_strategy` (`ShipVelocityStrategy`/`TankVelocityStrategy`, `TestContracts.cs:100-107`) | покрыто |
| AC-04. Адаптер без ручного класса | `tests/GameEngine.Tests/AdapterTests.cs:55` `Auto_strategy_reads_and_writes_property_bag`; `:119` `Adapter_methods_can_be_delegated_to_registered_handler`; `:157` `Auto_strategy_writes_to_custom_mutable_item_without_concrete_GameItem` | покрыто (тесты используют `ITestMoving`, `TestContracts.cs:5`; класса `MovingObjectAdapter` в тестовом проекте нет) |
| AC-05. Наследование | `tests/GameEngine.Tests/AdapterTests.cs:88` `Derived_contract_uses_base_strategy_when_specific_one_is_missing`; `:97`; `:110` `Polymorphic_call_through_base_contract_uses_declared_specific_adapter` | покрыто |
| AC-06. Scope-матрешка | `tests/GameEngine.Tests/IoCAndScopeTests.cs:138` `InSeparateScopeCommand_restores_scope_and_supports_nesting`; `:213` `InSeparateScopeCommand_restores_scope_after_exception` | покрыто |
| AC-07. Thread-local | `tests/GameEngine.Tests/IoCAndScopeTests.cs:115` `Current_scope_is_thread_local`; `:159` `Root_scope_supports_concurrent_register_and_resolve`; `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs:84` `Parallel_games_keep_their_own_scope_and_state` | покрыто |
| AC-08. Холодная миграция | `tests/GameEngine.Tests/SerializationTests.cs:153` `Cold_migration_continues_a_paused_game_with_pending_commands`; `:196` `Restored_snapshot_replays_remaining_commands_to_same_final_tick`; `:232` `Cold_migration_marks_target_initialized_without_reinitializing`; `:245` `Cold_migration_rejects_definition_hash_mismatch_by_default` | покрыто |
| AC-09. Горячая миграция | `tests/GameEngine.Tests/SerializationTests.cs:269` `Hot_migration_applies_snapshot_to_running_session_with_same_definition`; `:444` `Hot_replica_applies_delta_and_ignores_duplicate`; `:473` `Hot_cutover_stops_old_leader_and_replica_accepts_commands`; `:523` `Hot_replica_detects_gap_and_requires_full_snapshot` | покрыто |
| AC-10. Сериализация не тащит сервисы | `tests/GameEngine.Tests/SerializationTests.cs:318` `Snapshot_json_contains_descriptors_but_no_live_delegates`; `:102` `Snapshot_scope_registrations_are_descriptors_without_delegates` | покрыто |
| AC-11. Очередь и дубликаты | `tests/GameEngine.Tests/BuilderAndCommandTests.cs:129` `Queue_rejects_duplicate_and_full`; `tests/GameEngine.Tests/SerializationTests.cs:383` `Snapshot_preserves_idempotency_history_across_restart`; `tests/GameEngine.Tests/BuilderAndCommandTests.cs:243` `Session_publishes_action_rejected_for_macro_rejection`; `tests/GameEngine.Tests/SpawnAndRejectionTests.cs:62` `Reject_action_publishes_rejection` | покрыто |

## 5. Цели (G-01…G-07)

| Цель | Где достигается (реализация) | Доказательство |
|---|---|---|
| G-01. Описать игру внешним DSL-файлом и загрузить без перекомпиляции | `src/GameEngine.Dsl/DslCompiler.cs:22` (`CompileFile`), `DslLexer.cs:44`, `DslParser.cs:14`; файлы `games/starships.game`, `games/tanks.game`, `games/chess.game`; CLI `src/GameEngine.Demo/Program.cs:11` | `tests/GameEngine.Tests/DslTests.cs:315` `Dsl_compiles_from_game_file`; `DslTests.cs:348` |
| G-02. Генерировать адаптеры по интерфейсам, а не писать вручную | `src/GameEngine.Adapters/DispatchProxyAdapterFactory.cs:37` (`Create<T>`), `GameItemAdapterProxy.cs:7`/`:26`, `AdapterFactoryBuilder.cs:9` | `tests/GameEngine.Tests/AdapterTests.cs:55`, `:119`; отсутствие ручного класса-адаптера в `tests/GameEngine.Tests` |
| G-03. Поддерживать автоматические и пользовательские стратегии свойств | `src/GameEngine.Adapters/AutoPropertyStrategy.cs:11`; `PropertyStrategyRegistry.cs:13`, `:22`, `:40`; `src/GameEngine.Abstractions/PropertyStrategyAttribute.cs:8`, `IPropertyStrategy.cs:4` | `tests/GameEngine.Tests/AdapterTests.cs:55`, `:75`, `:139`, `:175` |
| G-04. IoC со scope, parent-scope и thread-local текущим scope | `src/GameEngine.IoC/Scope.cs:10`/`:31`; `GameScopes.cs:18`, `:43`, `:51`, `:69`; `GameIoC.cs:31`, `:86`, `:145`; `InSeparateScopeCommand.cs:6` | `tests/GameEngine.Tests/IoCAndScopeTests.cs:45`, `:115`, `:138`, `:159`, `:190` |
| G-05. Одинаковый вызов `IoC.Resolve<ICommand>("Movement", obj)` для разных игр | `src/GameEngine.IoC/GameIoC.cs:86` (`Resolve<T>`); `src/GameEngine.Abstractions/CapabilityCommandFactory.cs:8`; `src/GameEngine.Commands/RegisterCapabilityCommand.cs:5`; демо `src/GameEngine.Demo/Program.cs:93`, `:99` | `tests/GameEngine.Tests/IoCAndScopeTests.cs:190`; `tests/GameEngine.Tests/DslTests.cs:348`; `tests/GameEngine.Tests/BuilderAndCommandTests.cs:53`, `:95` |
| G-06. Сериализовать состояние и переносить игру между серверами | `src/GameEngine.Serialization/GameSnapshotSerializer.cs:7`, `:13`; `SnapshotRestorer.cs:14`, `:119`, `:122`, `:133`; `HotMigrationReplica.cs:53`; `GameHost.cs:38`, `:70` | `tests/GameEngine.Tests/SerializationTests.cs:59`, `:153`, `:473`, `:566` |
| G-07. Покрыть ключевые сценарии тестами, включая конкуренцию и миграцию | 122 `[Fact]` в `tests/GameEngine.Tests` + 29 в `tests/GameEngine.ArchTests` + 27 в `tests/GameEngine.Analyzers.Tests` (итого **178**) | `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs:84` (конкуренция); `tests/GameEngine.Tests/SerializationTests.cs:153-599` (миграция); `tests/GameEngine.Tests/IoCAndScopeTests.cs:115` |

## 6. Пробелы

Нумерованный список требований без теста или с частичным покрытием: что именно добавить и в какой файл.

> **Обновление 2026-11-29.** Пробелы закрыты новыми тестами в
> `tests/GameEngine.Tests` и `tests/GameEngine.ArchTests`; исходный список ниже
> сохранён как история.
>
> | Пробел | Статус | Чем закрыт |
> |---|---|---|
> | №2 FR-03 (три семантики движения, телепорт, граница зоны) | закрыто | `tests/GameEngine.Tests/DslTests.cs:635` `Three_movement_semantics_in_one_process`; `:731` `Teleport_capability_moves_object_instantly`; `:780` `Zone_boundary_is_enforced_by_dsl_check_not_by_command_branch` |
> | №3 FR-13 / NFR-05 (конкурентный `Enqueue`) | закрыто | `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs:247` `Concurrent_enqueue_yields_unique_monotonic_sequences`; `:98` `Parallel_games_keep_their_own_scope_and_state` |
> | №4 FR-18 (метрики) | закрыто | `CommandsFailed` проверяется в `tests/GameEngine.Tests/WorldTransactionTests.cs:187` (`Transactional_rollback_keeps_metrics_and_published_events`); добавлен тест на `TicksPerSecond` и согласованность `Ticks` в `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs` (точное имя метода не сверялось); при ошибке правила команда учитывается только как неуспешная |
> | №5 NFR-03 (composition root с двойниками портов) | закрыто | `tests/GameEngine.Tests/BuilderAndCommandTests.cs:279` `GameBuilder_accepts_fake_adapters_and_event_sink` |
> | №7 NFR-01/NFR-02/NFR-03 (архитектурные проверки) | закрыто | `tests/GameEngine.ArchTests` — 29 тестов в `DependencyDirectionTests.cs`, `CorePurityTests.cs`, `SerializationPurityTests.cs`, `SolidStructureTests.cs`, `IoContainerTests.cs`, `NoForLoopTests.cs`, `StableCapabilityKeysTests.cs` |
> | №9 AC-11 (ключ идемпотентности клиенту) | закрыто | `tests/GameEngine.Tests/BuilderAndCommandTests.cs:310` `Enqueue_returns_idempotency_key_and_duplicate_does_not_change_state_twice` |
> | №1 FR-01 (CLI `run --file`) | **осталось** | Теста или тестируемого типа разбора аргументов не появилось: `src/GameEngine.Demo` по-прежнему содержит только `Program.cs`, ссылок на Demo в тестах нет |
> | №6 NFR-10 (документация) | не тестируемо | Без изменений: требование не покрывается тестами по природе |
> | №8 FR-19 (параметризация) | **осталось** | `[Theory]`/`[InlineData]` по-прежнему 0 (см. §7) |

1. **FR-01 (частично, CLI).** Реализация `run --file <path>` живёт в локальной функции
   `GetDslFiles` (`src/GameEngine.Demo/Program.cs:11`) и тестами не покрыта вообще.
   Добавить `tests/GameEngine.Tests/DemoCliTests.cs` с тестом
   `Cli_run_file_argument_loads_two_games` (вынести разбор аргументов в тестируемый тип,
   например `GameEngine.Demo.CliArguments`, и проверить список файлов для
   `run --file a.game --file b.game`).
2. **FR-03 (частично).** Приёмка требует «в одном запуске: корабль по вектору, танк по
   клеткам, конь буквой Г», а также возможен телепорт — таких тестов нет (вектор/клетки/«Г»
   проверяются раздельно). Добавить в `tests/GameEngine.Tests/DslTests.cs`
   `Three_movement_semantics_in_one_process` (по образцу `DslTests.cs:348`) и
   `Teleport_capability_moves_object_instantly`.
3. **FR-13 / NFR-05 (частично).** Нет теста на порядок исполнения команд при конкурентном
   `Enqueue` (сейчас подтверждён только порядок `Sequence` после восстановления) и нет
   теста, доказывающего отсутствие deadlock/livelock при тике. Добавить в
   `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs`:
   `Concurrent_enqueue_keeps_sequence_order_in_ticks` и
   `Tick_completes_within_timeout_under_contention` (таймаут = отсутствие deadlock).
4. **FR-18 (частично).** Метрики `TicksPerSecond` (`src/GameEngine.Runtime/GameMetrics.cs:17`)
   и `CommandsFailed` (`:60`) реализованы, но тест
   `Metrics_track_queue_ticks_scope_and_active_games` (`RuntimeMetricsAndConcurrencyTests.cs:46`)
   их не проверяет. Добавить туда же `Metrics_report_ticks_per_second_and_failed_commands`.
5. **NFR-03 (частично).** Нет DIP-теста на сборку composition root с подменёнными
   зависимостями. Добавить `tests/GameEngine.Tests/CompositionRootTests.cs`, тест
   `GameBuilder_accepts_fake_adapters_and_event_sink` — собрать
   `src/GameEngine.Runtime/GameBuilder.cs:12` с fake-реализациями `IAdapterFactory`
   (`src/GameEngine.Abstractions/IAdapterFactory.cs:24`) и `IGameEventSink`
   (`src/GameEngine.Abstractions/GameEvent.cs:8`).
6. **NFR-10 (не тестируемо).** Документация не покрывается тестами по природе требования.
   При желании: тест `Docs_dsl_examples_compile` в `tests/GameEngine.Tests/DslTests.cs`,
   компилирующий примеры из `docs/dsl.md`.
7. **NFR-01/NFR-02/NFR-03 (архитектурные тесты).** Проект `tests/GameEngine.ArchTests`
   содержит только инфраструктуру (`Architecture/ArchPaths.cs`, `CSharpTextScanner.cs`,
   `ProjectFile.cs`, `SourceFile.cs`) и ни одного тестового класса, поэтому правила
   разд. 8.1 ТЗ («`Abstractions` не зависит от остальных проектов», направления
   зависимостей) не проверяются автоматически. Добавить
   `tests/GameEngine.ArchTests/DependencyDirectionTests.cs` с тестом
   `Abstractions_has_no_project_references`.
8. **FR-19 (частично, параметризация).** `[Theory]`/`[InlineData]` — 0; однотипные проверки
   дублируются `[Fact]`. Добавить параметризованный `[Theory]` `Validator_rejects_invalid_definitions`
   с `[InlineData]` по сообщениям валидатора (`src/GameEngine.Dsl/DslCompiler.cs:56`, `:67`,
   `:82`, `:145`) в `tests/GameEngine.Tests/DslTests.cs`.
9. **AC-11 (частично).** Поведение «клиент получает хеш/ключ для диагностики» проверяется
   косвенно (`SerializationTests.cs:383`, `BuilderAndCommandTests.cs:129`); отдельного
   ассерта на возврат `IdempotencyKey`/`CommandHash` клиенту нет. Добавить в
   `tests/GameEngine.Tests/BuilderAndCommandTests.cs` тест
   `Enqueue_returns_idempotency_key_in_result`.

## 7. Числа

**Обновление 2026-12-28.** Всего тестовых методов: **382** — **326** в
`tests/GameEngine.Tests`, **29** в `tests/GameEngine.ArchTests`,
**27** в `tests/GameEngine.Analyzers.Tests`. Прогон: 326 + 29 + 27 = 382
пройдено, 0 пропущено; `dotnet build AdaptiveGame\GameEngine.sln -c Release` —
0 warnings, 0 errors; счётчик ветвлений `AdaptiveGame/src` — **82** (бюджет 99);
`pwsh -File AdaptiveGame\tools\verify.ps1` — «Все проверки пройдены: 15»
(сборка, три тестовых проекта, demo без аргументов, demo по каждому из
`games/*.game` — 9 файлов, HTTP smoke). Тесты добавлены этапами 3–5 плана,
конспект-паритета (PR #46), server-ops (PR #47), арены (PR #48) и кинематики
(PR #49); по файлам добавленные тесты не пересчитывались.

**Обновление 2026-12-27.** Всего тестовых методов: **341** — **285** в
`tests/GameEngine.Tests` (включая 1 async-тест `HotMigrationProcessTests`),
**29** в `tests/GameEngine.ArchTests`, **27** в `tests/GameEngine.Analyzers.Tests`.
Прогон: 285 + 29 + 27 = 341 пройдено, 0 пропущено; `dotnet build
AdaptiveGame\GameEngine.sln -c Release` — 0 warnings, 0 errors. Добавленные
позже 2026-11-29 тесты (этапы плана) по файлам не пересчитывались; новые файлы
этапов 3–4: `tests/GameEngine.Tests/WorkerHandoffTests.cs` (2),
`GameServerTests.cs` (6), `HotMigrationProcessTests.cs` (1).

**Обновление 2026-11-29.** Всего тестовых методов (`[Fact]`): **178** —
**122** в `tests/GameEngine.Tests`, **29** в `tests/GameEngine.ArchTests`,
**27** в `tests/GameEngine.Analyzers.Tests`. Прогон: 122 + 29 + 27 = 178
пройдено, 0 пропущено; `dotnet build AdaptiveGame\GameEngine.sln` — 0 warnings,
0 errors. `pwsh -File AdaptiveGame\tools\verify.ps1` — «Все проверки пройдены: 9»
несколько прогонов подряд без «плавающих» падений.

| Атрибут | Количество |
|---|---|
| `[Fact]` | 178 |
| `[Theory]` | 0 |
| `[InlineData]` | 0 |

Разбивка `GameEngine.Tests` по файлам для 122 методов не пересчитывалась; ниже —
замер 2026-11-28 (история, итог 162):

| Файл | `[Fact]` |
|---|---|
| `tests/GameEngine.Tests/SerializationTests.cs` | 22 |
| `tests/GameEngine.Tests/DslTests.cs` | 19 |
| `tests/GameEngine.Tests/AdapterTests.cs` | 14 |
| `tests/GameEngine.Tests/IoCAndScopeTests.cs` | 14 |
| `tests/GameEngine.Tests/BuilderAndCommandTests.cs` | 12 |
| `tests/GameEngine.Tests/WorldTransactionTests.cs` | 7 |
| `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs` | 6 |
| `tests/GameEngine.Tests/SpawnAndRejectionTests.cs` | 4 |
| `tests/GameEngine.Tests/HttpTests.cs` | 3 |
| `tests/GameEngine.Tests/RuntimeLifecycleTests.cs` | 3 |
| `tests/GameEngine.Tests/RuleEngineTests.cs` | 2 |
| `tests/GameEngine.ArchTests/DependencyDirectionTests.cs` | 10 |
| `tests/GameEngine.ArchTests/CorePurityTests.cs` | 5 |
| `tests/GameEngine.ArchTests/SolidStructureTests.cs` | 5 |
| `tests/GameEngine.ArchTests/SerializationPurityTests.cs` | 3 |
| `tests/GameEngine.ArchTests/IoContainerTests.cs` | 2 |
| `tests/GameEngine.ArchTests/NoForLoopTests.cs` | 2 |
| `tests/GameEngine.ArchTests/StableCapabilityKeysTests.cs` | 2 |
| `tests/GameEngine.Analyzers.Tests/ConcreteGameTypeAnalyzerTests.cs` | 8 |
| `tests/GameEngine.Analyzers.Tests/DslReferenceAnalyzerTests.cs` | 7 |
| `tests/GameEngine.Analyzers.Tests/ForLoopAnalyzerTests.cs` | 6 |
| `tests/GameEngine.Analyzers.Tests/StaticGameIoCUsageAnalyzerTests.cs` | 6 |
| **Итого** | **162** |

Ниже — исходные числа до обновления, оставлены как история (на момент 2026-11-28).

Всего тестовых методов (`[Fact]`): **108**, из них 81 в `tests/GameEngine.Tests` и
27 в `tests/GameEngine.Analyzers.Tests`.

| Атрибут | Количество |
|---|---|
| `[Fact]` | 108 |
| `[Theory]` | 0 |
| `[InlineData]` | 0 |

Распределение по файлам:

| Файл | `[Fact]` |
|---|---|
| `tests/GameEngine.Tests/SerializationTests.cs` | 22 |
| `tests/GameEngine.Tests/DslTests.cs` | 16 |
| `tests/GameEngine.Tests/AdapterTests.cs` | 10 |
| `tests/GameEngine.Tests/BuilderAndCommandTests.cs` | 10 |
| `tests/GameEngine.Tests/IoCAndScopeTests.cs` | 9 |
| `tests/GameEngine.Tests/SpawnAndRejectionTests.cs` | 4 |
| `tests/GameEngine.Tests/HttpTests.cs` | 3 |
| `tests/GameEngine.Tests/RuntimeLifecycleTests.cs` | 3 |
| `tests/GameEngine.Tests/RuleEngineTests.cs` | 2 |
| `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs` | 2 |
| `tests/GameEngine.Analyzers.Tests/ConcreteGameTypeAnalyzerTests.cs` | 8 |
| `tests/GameEngine.Analyzers.Tests/DslReferenceAnalyzerTests.cs` | 7 |
| `tests/GameEngine.Analyzers.Tests/ForLoopAnalyzerTests.cs` | 6 |
| `tests/GameEngine.Analyzers.Tests/StaticGameIoCUsageAnalyzerTests.cs` | 6 |
| **Итого** | **108** |

Вспомогательные (не тестовые) методы, попавшие в поиск по сигнатурам:
`AdapterTests.cs:34` `SetProperty`, `IoCAndScopeTests.cs:16`, `:23`, `:32` и
`BuilderAndCommandTests.cs:288`, `DslTests.cs:628` — это `Execute()`/`SetProperty`
локальных fake-типов, а не тесты. `tests/GameEngine.ArchTests` тестовых методов не
содержит вовсе.

> Уточнение 2026-11-28: `tests/GameEngine.ArchTests` теперь содержит 29 тестов
> (см. обновлённую таблицу выше), а числа `[Fact]` по файлам изменились.

## 8. Definition of Done (ТЗ §14)

В исходном ТЗ пункты помечены `[ ]`; ниже — фактическое состояние с доказательством.

- [x] DSL-файл загружается без перекомпиляции — `src/GameEngine.Dsl/DslCompiler.cs:22`;
  `tests/GameEngine.Tests/DslTests.cs:315`, `:348`; файлы `games/*.game`.
- [x] `IAdapterFactory.Create<T>` генерирует адаптер — `src/GameEngine.Adapters/DispatchProxyAdapterFactory.cs:37`;
  `tests/GameEngine.Tests/AdapterTests.cs:55`.
- [x] auto- и custom-стратегии работают — `src/GameEngine.Adapters/AutoPropertyStrategy.cs:11`,
  `src/GameEngine.Adapters/PropertyStrategyRegistry.cs:22`; `tests/GameEngine.Tests/AdapterTests.cs:55`, `:75`.
- [x] ключи содержат полные имена контрактов — `src/GameEngine.Abstractions/PropertyKey.cs:14`;
  `tests/GameEngine.Tests/AdapterTests.cs:75`.
- [x] `IoC.Resolve<ICommand>("Movement", obj)` одинаков в разных scope — `src/GameEngine.IoC/GameIoC.cs:86`;
  `tests/GameEngine.Tests/IoCAndScopeTests.cs:190`; `tests/GameEngine.Tests/DslTests.cs:348`.
- [x] `InSeparateScopeCommand` восстанавливает scope — `src/GameEngine.IoC/InSeparateScopeCommand.cs:6`, `:19-27`;
  `tests/GameEngine.Tests/IoCAndScopeTests.cs:138`, `:213`.
- [x] два потока не смешивают текущие scope — `src/GameEngine.IoC/GameScopes.cs:18`, `:43`;
  `tests/GameEngine.Tests/IoCAndScopeTests.cs:115`; `tests/GameEngine.Tests/RuntimeMetricsAndConcurrencyTests.cs:84`.
- [x] snapshot → JSON → snapshot сохраняет поведение — `src/GameEngine.Serialization/GameSnapshotSerializer.cs:7`, `:13`;
  `tests/GameEngine.Tests/SerializationTests.cs:59`, `:196`.
- [x] холодная миграция восстанавливает игру — `src/GameEngine.Serialization/SnapshotRestorer.cs:122`;
  `tests/GameEngine.Tests/SerializationTests.cs:153`, `:232`.
- [x] горячая миграция реализована (Should выполнен) — `src/GameEngine.Serialization/HotMigrationReplica.cs:53`,
  `SnapshotRestorer.cs:133`; `tests/GameEngine.Tests/SerializationTests.cs:444`, `:473`, `:523`.
- [x] ограниченная очередь и идемпотентность команд работают — `src/GameEngine.Runtime/CommandQueue.cs:27`, `:69`, `:76`;
  `tests/GameEngine.Tests/BuilderAndCommandTests.cs:129`; `tests/GameEngine.Tests/SerializationTests.cs:383`.
- [x] тесты покрывают AC-01…AC-11 — §4: 11 из 11 сценариев `покрыто`.
- [x] README и docs описывают запуск и расширение — `README.md`, `HANDOFF.md`,
  `docs/dsl.md`, `docs/serialization.md`, `docs/ioc.md`, `docs/abstractions.md`,
  `docs/analyzers.md`, `docs/implementation-plan.md`.

## 9. Обновление 2026-12-27: этапы 3–5 плана (сверх ТЗ)

Три этапа `implementation-plan.md`, добавленные после закрытия ТЗ. Требований
ТЗ не меняют — см. таблицы выше.

### Этап 3. Передача матча между воркерами внутри сервера

| Что | Где | Тест |
|---|---|---|
| Маршрутизация игр по воркерам | `src/GameEngine.Server/GameRouter.cs:21` (`HashGameRouter`, детерминированный хеш), `IGameRouter` `:11` | `tests/GameEngine.Tests/GameServerTests.cs` `Router_spreads_games_and_is_deterministic` |
| Перенос игры на другого воркера | `src/GameEngine.Server/GameServer.cs:217` (`Handoff`), `:231` (`Relocate`); статусы `HandoffStatus` `:28` | `tests/GameEngine.Tests/WorkerHandoffTests.cs` `Handoff_reports_unknown_match_idle_target_and_closed_server` |
| Передача матча с сохранением порядка очереди | `src/GameEngine.Server/MatchLifecycle.cs:169` (`Handoff` под замком жизненного цикла) | `tests/GameEngine.Tests/WorkerHandoffTests.cs` `Handoff_moves_match_between_workers_and_keeps_queue_order` |
| Многоворкерный сервер, тик под замком исполнителя | `src/GameEngine.Server/GameServer.cs:117-119` (`WorkerLoop` × `WorkerCount`), `:105` | `tests/GameEngine.Tests/GameServerTests.cs` `Attach_dispatches_and_worker_executes_tick`; `SoftStop_drains_queues_and_games_stop` |

Инвариант: у матча в любой момент один исполнитель; порядок очереди
сохраняется, команды не теряются и не исполняются дважды.

### Этап 4. Горячая миграция между процессами

| Что | Где | Тест |
|---|---|---|
| Реплика-воркер отдельного процесса (режим `--migration-replica`) | `src/GameEngine.Demo/Program.cs:12`, `:21`; `src/GameEngine.Demo/MigrationReplicaWorker.cs:26` (`Run`), протокол команд `:91` (`snapshot`/`delta`) | — (процессный CI-тест ниже) |
| Дельта и полный snapshot в работающую сессию | `src/GameEngine.Serialization/HotMigrationReplica.cs:54` (`ApplyDelta`), `:107` (`ApplySnapshot`) | `tests/GameEngine.Tests/HotMigrationProcessTests.cs` `Owner_switch_between_processes_is_exactly_once_and_gap_recoverable` |
| Ровно-один раз при смене владельца; разрыв `Sequence` → запрос snapshot | протокол Demo-воркера + `HotMigrationGapException` (`HotMigrationReplica.cs:12`) | тот же тест: доставка после разрыва восстанавливается полным снимком |

Базовая (внутрипроцессная) горячая миграция — FR-16, AC-09 в §2 и §4.

### Этап 5. Счётчик ветвлений в `src` ≤ 99

| Метрика | Значение |
|---|---|
| Узлы Roslyn: `if` (включая else-if), `?:`, `switch`-statement, `switch`-expression | **79** (было 517 до этапа, 224 после раунда 1) |
| Шлюз CI | `BRANCH_BUDGET=99`, блокирующий (`exit 1`) — `.github/workflows/adaptive-game-ci.yml`, `tools/count-branches.ps1` |
| Поведение | без изменений: 285 unit + 29 Arch + 27 Analyzers тестов, 0 warnings |

### Этап 6. Накопительный PR

Накопительный PR сдачи (`submission/final`) вливается отдельным решением —
рабочие PR этапов уже в `main` (PR #41, #42, #43, #44). Накопительный PR сдачи
влит: PR #45, `main` содержит всё дерево `AdaptiveGame` поверх архива.

### Конспект-паритет (PR #46, 2026-12-28)

Механизмы лекционного конспекта, ранее заменённые эквивалентами, реализованы
как в конспекте:

| Конспект | Реализация | Тест |
|---|---|---|
| Кодогенерация регистраций: команды `*Command` с одним интерфейсным конструктором → `Commands_<ПолноеИмя>` + `<Контракт>_Adapter` | `src/GameEngine.Hosting/CommandAutoRegistration.cs` (`CommandRegistration.RegisterFrom`), идемпотентно | `tests/GameEngine.Tests/CommandAutoRegistrationTests.cs` (5) |
| «Планировщик — какой игре отдать предпочтение» | `src/GameEngine.Server/Scheduler.cs` (`IGameScheduler`, `RoundRobinScheduler`), обход игр воркера сдвигается каждый проход | `tests/GameEngine.Tests/WorkerScaleTests.cs` |
| «Увеличивать или уменьшать количество потоков» | `GameServer.ScaleWorkers(target)` — рост/уменьшение пула в рантайме, перенос игр под замком исполнителя | тот же файл |
| «Резервный» исполнитель для перегруженных игр | `GameServer.RelocateOverloaded(limit)` — перенос на наименее загруженного воркера | тот же файл |
| Singleton как антипаттерн; одна ссылка через IoC | `tests/GameEngine.Tests/IocSingletonPatternTests.cs` (+ `Lazy`: ровно один конструктор при 32 параллельных Resolve) | тот же файл |
| «Эксперимент с проверкой пропускной способности при переносе игры на другой поток» | `tests/GameEngine.Tests/HandoffThroughputTests.cs`: ~60–97 тыс. команд/с до и после `Handoff` | тот же файл |

После PR #46: тесты **299 + 29 + 27 = 355**, счётчик ветвлений **79**
(бюджет 99), сборка 0 warnings.

### Эксплуатационные механизмы сервера (PR #47, 2026-12-28)

Эксплуатационная готовность сервера к длительной работе: ограничение частоты
запросов, проверки здоровья, административные операции над всеми играми и
фоновое продвижение игр.

| Механизм | Реализация | Тест |
|---|---|---|
| Дросселирование запросов (token bucket, 429 + `Retry-After`) | `src/GameEngine.Http/Throttling.cs`: `IRequestThrottle.TryAcquire`, `TokenBucketThrottle(capacity, refillRate)` с ленивой вытеснением неактивных корзин, промежуточный слой `UseRequestThrottle` по имени аккаунта в authenticated-режиме | `tests/GameEngine.Tests/ThrottleAndReadinessTests.cs` (8) |
| `/healthz` (живость) и `/readyz` (готовность) | `src/GameEngine.Http/OperationsHttp.cs`: `/readyz` учитывает `ServerState` серверного режима и статус сессии single-режима | тот же файл |
| Административные операции над всеми играми | `src/GameEngine.Http/AdminHttp.cs`: `POST /api/admin/dump` (снимок всех игр одним документом), `POST /api/admin/restore` (отчёт restored/skipped с причинами, битый JSON → 400), `GET /api/admin/state` (сводка с закреплением матчей за воркерами); поверх `MatchLifecycle.Capture/RestartFrom/MatchIds/ServerState` | `tests/GameEngine.Tests/AdminEndpointTests.cs` (5) |
| Авто-тик командой в очереди | `src/GameEngine.Runtime/GameSession.cs`: таймер ставит маркер-команду `Engine.AutoTick` с фиксированным ключом идемпотентности, дубликаты гасит очередь (`CommandQueue.ReleaseKey` освобождает ключ после извлечения); пауза/стоп останавливают | `tests/GameEngine.Tests/AutoTickTests.cs` (4) |

Проектные решения:

* Дроссель — классический token bucket на `ConcurrentDictionary` со списанием
  без ветвлений (ноль узлов в бюджете) и ленивой очисткой корзин простаивающих
  ключей: выделенный таймер очистки не нужен. Неаутентифицированный запрос
  (ключ null) проходит свободно.
* Авто-тик следует архитектуре движка: периодический источник лишь ставит
  маркер-команду в игровую очередь, воркер исполняет её как обычную команду —
  никакого отдельного потока тиков, дубликаты гасит идемпотентность очереди.
* Маркер авто-тика — шум живого таймера, а не состояние игры: он и его ключ
  идемпотентности отфильтрованы из снимков (`GameSnapshotFactory`), поэтому
  холодная миграция не отвергает снимок с ждущим тиком, а после restore дедуп
  не блокирует включение нового тика. Таймер не сериализуется (правило
  «не сериализовать живые сервисы»).
* Восстановление из внешнего документа — только в серверном режиме: у
  single-хостинга нет публичного API запуска из произвольного снимка.
* Продакшен-путь `MatchHttp.RunAsync` мапит operations/admin; `Build` остаётся
  чистым — тесты мапят нужные группы сами. В `AccountHttp.BuildAsync` явная
  цепочка `UseRouting → UseAuthentication → UseRequestThrottle →
  UseAuthorization` до маппинга эндпоинтов.

После PR #47: тесты **316 + 29 + 27 = 372**, счётчик ветвлений **81**
(бюджет 99), сборка 0 warnings.

### Живой просмотр игры — арена (PR #48, 2026-12-28)

Страница `/arena` (`src/GameEngine.Http/ArenaPage.cs`) — canvas-визуализация
single-режимой игры поверх уже существующего HTTP API, generic поверх
DSL-свойств: ядро не знает о рендере, страница читает `/api/state` и `/api/events`.

| Механизм | Реализация | Тест |
|---|---|---|
| Лента событий с устойчивыми индексами | `GET /api/events?after=N` (`GameHttpRuntime.Events`, окно 100 событий; `after = -1` — вся лента); данные событий упрощаются до JSON-безопасных значений | `tests/GameEngine.Tests/ArenaTests.cs` |
| Насос тиков single-режима | `src/GameEngine.Http/SessionPump.cs`: фоновая задача исполняет `Tick` пока игра Running (в серверном режиме очередь качают воркеры, здесь воркера нет); выходит на Stopped/Failed/Finished и на остановке приложения; темп задаёт авто-тик | тот же файл |
| Идемпотентный авто-тик | `POST /api/auto-tick` перезапускает таймер при повторном включении; регистрация маркера `Engine.AutoTick` в scope — однократная (иначе повторное включение падало «same key») | тот же файл |
| Canvas-рендер и эффекты | отрисовка объектов с `Position` (цвет по team, поворот по Angle/Direction/Velocity, полоски Fuel/HP/Ammo, шлейфы, вектор скорости), интерполяция между снапшотами по alpha, эффекты из событий (`ObjectDestroyed` → взрыв, `CollisionDetected` → ударная волна, `ObjectCreated` → кольцо); кнопки команд на карточках объектов, «авто-огонь» по кругу | смоук через реальный Kestrel |
| Кинематика из policy-библиотеки | `src/GameEngine.Policies.SpaceArena/Kinematics.cs`: `InertiaRule` — шаг интеграции `Position += Velocity` на тик, `Fuel` тает за тик движения (у снарядов фитиль тикает всегда), ноль топлива уничтожает; `ProjectileImpactRule` — снаряд вплотную к чужому объекту взрывается, `HP` цели тает до уничтожения, свои выстрелы друг в друга не бьют; снаряд покидает носитель с удвоенной скоростью и фитилем 8 тиков | `tests/GameEngine.Tests/KinematicsTests.cs` |
| Команды в состоянии | `/api/state` отдаёт `commands` каждого объекта (capability его типа) и `statusName` — строку статуса: числовой энумер в JS не сравнить со строкой | `tests/GameEngine.Tests/KinematicsTests.cs` |

Проектные решения:

* Рендер generic: арена рисует любые DSL-игры по наличию свойств
  (`Position`, `Angle k/n`, `Direction`, `Velocity`, `Fuel`, `HP`, `Ammo`)
  и цвет по свойству `team` — никакой игровой лексики в коде страницы.
* Маркер авто-тика — шум живого таймера, а не состояние игры: он отфильтрован
  из снимков вместе с ключом идемпотентности (иначе холодная миграция
  отвергает снимок, а после restore дедуп блокирует новый тик).
* Опрос (120 мс) + лента событий вместо WebSocket: устойчивые индексы событий
  дают дешёвое «догружаю после N», состояние — обычный опрос `/api/state`.
* Кинематика — тоже policy, а не ядро: интеграция скорости, расход топлива и
  попадания живут в `GameEngine.Policies.SpaceArena` и подключаются точкой
  сборки HTTP-хоста. В движке тик равен исполнению одной команды, поэтому
  шаг интеграции совпадает с тиком; DSL-игры, тратящие топливо в командах
  (`starships.game`), не задвоают расход — их объекты без `Velocity` правилом
  не трогаются.

После PR #49: тесты **326 + 29 + 27 = 382**, счётчик ветвлений **82**
(бюджет 99), сборка 0 warnings.

**Обновление 2026-12-31.** Серверный контур: устойчивый FNV-1a-роутер с
явными закреплениями и корректным `ScaleWorkers`, ограниченные очереди воркеров
с `Reject/Wait` и статистикой, HTTP-эндпоинты состояния, списка, событий,
ручного тика и авто-тика матча, админ-масштабирование, миграция с заморозкой,
барьером и журналом, окно обслуживания для dump/restore, `ApiGuard` (JSON-ошибки,
лимит тела, таймаут 408, параллельные запросы, дроссель с TTL/LRU), правило
`CollisionCheckRule` в HTTP-арене. Добавлены серверные страницы `/`, `/arena`
(выбор матча, canvas-арена, команды, события, автотик) и `/admin` (воркеры,
очереди, матчи, миграции, dump/restore). Тесты: **340 + 29 + 27 = 396**, сборка
0 warnings / 0 errors, счётчик ветвлений **48** (бюджет 99; оставлены только
диспетчеризация типов/парсер DSL/сериализация/анализаторы), `verify.ps1` — 15/15.


