# Snapshot, delta и миграция

Сериализуется **состояние**, а не живые сервисы. Делегаты, `Type`,
`PropertyInfo` и `IServiceProvider` в JSON не попадают.

## 1. Snapshot

```csharp
var snapshot = GameSnapshotFactory.Capture(session);
// или extension: var snapshot = session.Snapshot();
var json = GameSnapshotSerializer.ToJson(snapshot);
var loaded = GameSnapshotSerializer.FromJson(json);
```

В `GameSnapshot` входят:

* `formatVersion`, `gameId`, `gameDefinitionHash`;
* описание `GameDefinition` (типы объектов, свойства, team-ы, capability);
* `currentScopeId` и дерево scope с **описателями** регистраций;
* `tick`, `sequence`, статус игры и matchmaking;
* состояние RNG (`algorithm`, `seed`, `state`);
* объекты и их свойства;
* уничтоженные id;
* привязка игроков к team-ам;
* известные idempotency keys и очередь `CommandEnvelope`.

`GameDefinitionHash` учитывает не только имена, но и default values свойств,
initial objects, набор capability по типам и `BehaviorFingerprint`. Для DSL это
SHA-256 исходника `.game`, поэтому изменение тела команды или правила меняет
hash и не проходит strict-миграцию молча.

Очередь хранится как описатели команд. При восстановлении команда снова
превращается в `ICommand` через `IoC.Resolve<ICommand>(CommandKey, args)` в
scope игры. Поэтому после рестарта не нужно сериализовать фабрики и делегаты.
Scope-дерево в snapshot хранит id/родителя/ключи регистраций; у каждой записи
`registrations[]` есть `kind`: `"root"` для root scope и `"capability"` для
игровых scope. Target scope пересоздаётся Builder-ом из `GameDefinition`, а
snapshot-описание используется для проверки совместимости и диагностики.

`Vector2` пишется с маркером `"$type": "Vector2"`, примитивы — как обычные
JSON-значения. Ссылка на `IGameItem` в аргументах команды сохраняется как
`GameItemRef` с id и при восстановлении снова разрешается через мир игры.
Для файлов есть `SaveToFile`/`LoadFromFile` и async-версии.

RNG — `GameRandom` с алгоритмом `xorshift64*`. Состояние восстанавливается
вместе со snapshot, поэтому `Random()`/`RandomInt(...)` в DSL продолжают ту же
последовательность после рестарта.

## 2. Delta

```csharp
var before = GameSnapshotFactory.Capture(session);
// ... тики ...
var after = GameSnapshotFactory.Capture(session);

var delta = GameSnapshotDeltaFactory.Create(before, after);
var reconstructed = GameSnapshotDeltaFactory.Apply(delta, before);
```

Delta содержит:

* `BaseSequence`/`TargetSequence`, `BaseTick`/`TargetTick`;
* статус, matchmaking, mode, победителя;
* добавленные/удалённые/изменённые объекты;
* `DestroyedObjectIds`, `PlayerTeams`;
* состояние RNG;
* `CurrentScopeId`/`Scopes`;
* целевые `KnownIdempotencyKeys`;
* **полную** очередь `PendingCommands` на момент `TargetSequence`.

`Apply` проверяет `GameId`, `BaseDefinitionHash` и `BaseSequence`, поэтому дельту
нельзя применить к другому snapshot или к устаревшей базе. Полная очередь
(а не только новые команды) нужна, чтобы команды, выполненные между базой и
целью, не остались в восстановленной очереди.

## 3. Cold migration

```csharp
var snapshot = GameSnapshotSerializer.LoadFromFile("game.snapshot.json");

// target собран Builder-ом из того же DSL/определения
var target = new GameBuilder(...)
    .WithCompiledGame(compiledGame)
    .Build();

// Build() достаточно: SnapshotRestorer сам выполнит инициализацию,
// чтобы восстановить capability-регистрации до запуска очереди.
GameMigrator.Cold(snapshot, target);
```

По умолчанию требуется точное совпадение `GameDefinitionHash`, как в ТЗ.
Если определение изменилось только аддитивно (добавлены свойства объектов),
это нужно разрешить явно:

```csharp
GameMigrator.ColdAdditive(snapshot, target);
```

При аддитивном восстановлении отсутствующие свойства заполняются default-
значениями из target-определения. Удаление типов/свойств и неизвестные
capability в очереди отклоняются.

`SnapshotRestorer` восстанавливает `World.Sequence` и очередь, продолжает
нумерацию с этого sequence и возвращает известные idempotency keys. Поэтому
повторная клиентская команда после миграции не применяется дважды.

## 4. Hot migration

```csharp
var replica = new HotMigrationReplica(runningSession);
var snapshot = GameSnapshotSerializer.LoadFromFile("game.snapshot.json");
replica.ApplySnapshot(snapshot);

// сервер A периодически присылает дельты
var status = replica.ApplyDelta(delta);
if (status == DeltaApplyStatus.Duplicate)
{
    // повторная доставка: состояние не меняется
}
```

`HotMigrationReplica`:

* применяет snapshot к уже запущенной сессии без повторной инициализации;
* отслеживает `LastSequence`;
* возвращает `Duplicate` при повторной доставке уже применённой дельты;
* бросает `HotMigrationGapException`, если `BaseSequence` не равен текущему
  sequence или дельта устарела; вызывающий код должен запросить полный snapshot.

После cutover старый лидер должен вызвать `Pause()`/`Stop()`; остановленная
сессия отклоняет новые команды с `EnqueueStatus.RejectedNotRunning`.

Hot migration требует точного совпадения `GameDefinitionHash`; для изменённого
определения используйте cold migration.

## 5. Host-операции

`GameHost` реализует FR-17 поверх сессии:

```csharp
var host = new GameHost(game);

host.Pause();
var snapshot = host.Snapshot();
host.Stop(); // автоматически сохраняет snapshot, если он ещё не снят

// явный режим: новая игра
host.StartNew(() => new GameBuilder(...).WithCompiledGame(compiled).Build());

// явный режим: восстановление
host.StartFromSnapshot(snapshot, () => new GameBuilder(...).WithCompiledGame(compiled).Build());
// либо host.StartFromLastSnapshot(factory);

host.Resume();
```

Фабрика для `StartNew`/`StartFromSnapshot` должна возвращать `Build()`, а не
`BuildAndStart()`: `GameHost` сам выполняет инициализацию в нужном порядке.
`Pause` запрещает приём команд и тики; `Resume` возвращает `Running`.

## 6. Ограничения текущей версии

* Регистрации scope сохраняются как описатели ключей (`registrations[]` с полями
  ключа и `kind`); сами фабрики пересоздаются Builder-ом из
  `GameDefinition`/DSL.
* `registrations[].kind` различает уровень регистрации: `"root"` — ключи
  root scope, `"capability"` — ключи игровых (game) scope. Раньше значение было
  всегда `"capability"` (находка №20, закрыта).
* `spawn`/`destroy`/`return` в DSL реализованы, а не «зарезервированы и
  отклоняются»: `spawn` создаёт объект и публикует `ObjectCreated`, `destroy`
  помечает объект уничтоженным (`ObjectDestroyed`), `return` завершает
  DSL-команду. Полное описание — в [dsl.md](dsl.md), раздел 7.3; валидатор
  отклоняет только `spawn` неизвестного типа. Утверждение предыдущей версии
  этого документа было устаревшим.
* Нет hot-reload DSL во время игры: для новой версии определения используйте
  cold migration (strict или additive).
