# Техническое задание: адаптивный игровой движок

**Версия:** 1.1  
**Дата:** 2026-11-19  
**Статус:** реализация первого вертикального среза  
**Целевая платформа:** .NET 8, C#  
**Предмет:** ООАиП, проектирование адаптируемого кода

> **Внешняя зависимость:** IoC преподавателя получен (`core.dll`, `scopes.dll`).
> Движок использует его как есть через фасад `GameEngine.IoC`; свой контейнер не
> реализуется. Детали API и интеграции: `docs/ioc.md`.

---

## 1. Контекст

Предыдущая реализация `SpaceArena` была игрой с жёстко зашитыми правилами:
матч, корабли, снаряды, награды, подбор и UI. Для этой дисциплины важна не игра,
а **способность кода адаптироваться к новым условиям без переписывания ядра**.

Новый проект должен быть движком, который:

1. принимает описание игры из внешнего файла;
2. сам создаёт нужные адаптеры, команды и регистрации;
3. умеет исполнять разные игры в разных scope;
4. сохраняет и переносит состояние игры на другой сервер;
5. остаётся расширяемым через стратегии, наследование и полиморфизм.

Игра — это тестовый полигон. Один и тот же движок должен уметь запустить бой
кораблей, бой танков и шахматную партию, не меняя код движка.

---

## 2. Цели

| ID | Цель |
|---|---|
| G-01 | Описать игру внешним DSL-файлом и загрузить её без перекомпиляции |
| G-02 | Генерировать адаптеры по интерфейсам, а не писать их вручную |
| G-03 | Поддерживать автоматические и пользовательские стратегии свойств |
| G-04 | Реализовать IoC со scope, parent-scope и thread-local текущим scope |
| G-05 | Дать одинаковый вызов `IoC.Resolve<ICommand>("Movement", obj)` для разных игр |
| G-06 | Сериализовать состояние и переносить игру между серверами |
| G-07 | Покрыть ключевые сценарии тестами, включая конкуренцию и миграцию |

---

## 3. Не входит в объём

Следующее не является целью нового ТЗ и не должно влиять на архитектуру ядра:

* аккаунты, авторизация, профили, рейтинги, награды, достижения;
* матчмейкинг, лобби, очередь, подбор игроков;
* красивый UI, Canvas, анимации, звук;
* баланс конкретной игры;
* runtime-агенты, боты и автономные игроки внутри движка;
* нейросети и обучение;
* реальный сетевой протокол с шифрованием и production-инфраструктурой.

Допускается простой CLI или отладочный HTTP/Web-интерфейс, но только как
демонстрация движка, а не как продукт.

---

## 4. Термины

| Термин | Значение |
|---|---|
| `GameItem` | Игровой объект с идентификатором, типом и набором свойств |
| `Adapter` | Объект, реализующий интерфейс и читающий/пишущий свойства `GameItem` |
| `Property strategy` | Правило чтения/записи конкретного свойства адаптера |
| `Auto strategy` | Стратегия по умолчанию: reflection по одноимённому свойству `GameItem` |
| `ICommand` | Команда с методом `Execute()` |
| `Scope` | Контейнер регистраций с ссылкой на родителя |
| `Root scope` | Общий потокобезопасный scope с командами и стратегиями движка |
| `Game scope` | Scope одной игры; содержит объекты, правила и переопределения |
| `GameDefinition` | Результат разбора DSL-файла |
| `Snapshot` | Полное сериализуемое состояние игры |
| `Delta` | Изменение состояния с монотонным номером |
| `Migration` | Перенос игры на другой сервер (холодный или горячий) |

---

## 5. Функциональные требования

### FR-01. Загрузка описания игры

**Приоритет:** Must.

Движок принимает файл описания игры (`*.game`, формат — DSL из раздела 7).
Загрузка выполняется без перекомпиляции и без правки C#-кода.

Требования:

* парсер сообщает номер строки/позицию и понятный текст ошибки;
* после разбора создаётся `GameDefinition`;
* запуск: `game run --file <path>`;
* допускается повторная загрузка другого файла в том же процессе.

**Приёмка:** два разных файла (корабли и танки) загружаются одним и тем же
бинарником и запускаются в разных scope.

### FR-02. Описание команд и состава

**Приоритет:** Must.

DSL должен позволять описать:

* команды верхнего уровня;
* составные команды (macro/sequence);
* проверки-предусловия;
* вложенные команды;
* аргументы и локальные переменные;
* команды, зависящие от типа объекта.

Пример смысла:

```text
Move = isFuelOK + MoveForward + SpendFuel
```

При этом `Move` — не жёстко зашитый метод, а команда, собранная из других команд.

**Приёмка:** `Move` для корабля состоит из трёх шагов, а `KnightMove` для
шахматного коня — из другого набора шагов, без изменения класса `MoveCommand`.

### FR-03. Произвольное перемещение

**Приоритет:** Must.

Движок не должен считать, что перемещение — это всегда «евклидов сдвиг».
Файл игры может задать любую семантику:

* движение вперёд по направлению;
* движение конём;
* телепорт;
* перемещение по клеткам;
* перемещение с расходом топлива;
* перемещение, запрещённое за границей зоны.

Правило «не вылетать из зоны» должно задаваться отдельно от реализации движения:
например, как `check`/`rule`, а не как `if`, вшитый в `MoveCommand`.

**Приёмка:** в одном запуске корабль двигается по вектору, танк — по клеткам,
конь — буквой «Г».

### FR-04. Адаптеры по интерфейсу

**Приоритет:** Must.

Адаптеры не должны писаться вручную для каждой игры. Движок предоставляет
фабрику:

```csharp
IAdapterFactory.Create<TInterface>(IGameItem item)
```

Фабрика возвращает объект, реализующий `TInterface`, у которого:

* get-свойства читают значения через `IGameItemPropertyAccessor`;
* set-свойства пишут значения через тот же accessor;
* вызовы методов могут быть сгенерированы как команды или делегированы
  зарегистрированному обработчику.

Минимальный вариант реализации: `DispatchProxy` или динамическая сборка
`Reflection.Emit`. Source generator допускается как оптимизация, но не должен
быть обязательным для запуска DSL.

**Приёмка:** интерфейс `IMovingObject` из `repo_last_semester` используется
без ручного класса-адаптера.

### FR-05. Автоматические стратегии свойств

**Приоритет:** Must.

Если у `GameItem` есть публичное свойство с тем же именем, что у свойства
интерфейса, стратегия генерируется автоматически:

* чтение — `PropertyInfo.GetValue`;
* запись — `PropertyInfo.SetValue`;
* `PropertyInfo` кэшируется по паре `(runtime type, property name)`;
* наследование свойств учитывается: поиск идёт по базовым типам.

Если свойства нет, выбрасывается понятная ошибка с полным ключом.

### FR-06. Пользовательские стратегии

**Приоритет:** Must.

Если автоматического чтения/записи недостаточно, пользователь подключает
собственную `IPropertyStrategy`.

Требования:

* стратегия не должна требовать атрибута на свойстве интерфейса;
* метаданные задаются глобально: assembly-атрибут в отдельной библиотеке политик
  или внешний policy-файл;
* замена библиотеки политик заменяет набор стратегий без изменения интерфейса;
* стратегия может быть read-only или read-write;
* стратегия имеет доступ к полному ключу свойства.

**Приёмка:** `Velocity` у `IShip` вычисляется из `Angle + Speed`, а `Velocity` у
`ITank` — из `TrackSpeed + Direction`; интерфейсы не меняются.

### FR-07. Ключи зависимостей по полному имени

**Приоритет:** Must.

Ключ стратегии/зависимости:

```text
<ПолноеИмяКонтрактаАдаптера>.<ИмяСвойства>
```

Полное имя включает namespace.

Пример:

```text
GameEngine.Examples.IShip.Velocity
GameEngine.Examples.ITank.Velocity
```

Использовать имя сгенерированного класса нельзя: оно нестабильно. Ключ должен
строиться по **контракту**, для которого создаётся адаптер.

**Приёмка:** два разных контракта с одинаковым именем `Velocity` получают разные
стратегии и разные результаты.

### FR-08. Наследование и полиморфизм

**Приоритет:** Must.

Поддерживаются:

* наследование интерфейсов (`IShip : IMovingObject`);
* наследование классов `GameItem`;
* переопределение стратегии для более конкретного контракта;
* полиморфный вызов через базовый интерфейс;
* выбор стратегии по объявленному контракту, а не по случайному runtime-типу.

Если для `IShip.Position` стратегия не задана, используется стратегия
`IMovingObject.Position`; если задана — приоритет у более конкретного ключа.

### FR-09. IoC: Register/Resolve

**Приоритет:** Must.

Реализацию контейнера предоставляет преподаватель; ниже — требования к
поведению, которое движок ожидает от его IoC.

```csharp
IoC.Register("Movement", args => new ShipMoveCommand(...));
var command = IoC.Resolve<ICommand>("Movement", obj);
```

Требования:

* ключ — строка;
* значение — объект или фабрика `Func<object[], object>`;
* `Resolve` ищет регистрацию в текущем scope, затем в родительских;
* если не найдено — `InvalidOperationException` с ключом;
* `Resolve<T>` проверяет тип и даёт понятную ошибку.

### FR-10. Скоупы

**Приоритет:** Must.

Scope — контейнер регистраций. У scope есть:

* `Id`;
* `Parent`;
* словарь регистраций;
* признак `IsRoot`.

Правила:

* root scope создаётся при старте приложения;
* root scope потокобезопасен и предназначен для общих команд/стратегий;
* game scope создаётся на игру, содержит объекты, правила и переопределения;
* game scope не обязан быть потокобезопасным;
* поиск идёт от текущего scope вверх по цепочке родителей;
* одинаковый ключ в дочернем scope перекрывает родительский.

**Приёмка:** в scope игры A `"Movement"` возвращает `ShipMoveCommand`, в scope
игры B — `TankMoveCommand`, при этом вызов в коде одинаковый.

### FR-11. Текущий scope и thread-local

**Приоритет:** Must.

Текущий scope хранится в `ThreadLocal<IScope>`:

```csharp
Scopes.Current       // текущий scope потока
Scopes.CurrentSet    // установить scope
Scopes.New(parent)   // создать дочерний scope
```

Требования:

* у каждого потока свой текущий scope;
* root scope доступен из любого потока;
* game scope не должен использоваться несколькими потоками одновременно без
  внешней синхронизации;
* для диагностики допускается `ConcurrentDictionary<int, IScope>` с привязкой
  thread id → scope, но источником истины остаётся `ThreadLocal<IScope>`;
* при переключении игры на другой поток scope должен устанавливаться явно.

### FR-12. Команда-матрёшка для scope

**Приоритет:** Must.

Реализовать `InSeparateScopeCommand`:

```csharp
public sealed class InSeparateScopeCommand : ICommand
{
    private readonly IScope _scope;
    private readonly ICommand _command;

    public void Execute()
    {
        var oldScope = IoC.Resolve<IScope>("Scopes.Current");
        IoC.Resolve<ICommand>("Scopes.CurrentSet", _scope).Execute();
        try
        {
            _command.Execute();
        }
        finally
        {
            IoC.Resolve<ICommand>("Scopes.CurrentSet", oldScope).Execute();
        }
    }
}
```

Требования:

* восстановление старого scope даже при исключении;
* вложенные `InSeparateScopeCommand` работают корректно;
* после выполнения текущий scope потока не меняется.

**Приёмка:** тест запускает команду в чужом scope и проверяет, что после неё
текущий scope вернулся к исходному.

### FR-13. Исполнение игры

**Приоритет:** Must.

Движок исполняет игру тиками:

1. выбрать текущую игру/scope;
2. извлечь команды из очереди в детерминированном порядке;
3. выполнить команды;
4. применить правила;
5. увеличить tick;
6. сохранить событие/дельту;
7. опубликовать наблюдателям.

Требования:

* команды в очереди имеют монотонный `Sequence`;
* ошибка команды не должна молча ломать состояние;
* порядок команд детерминирован;
* одна игра не должна менять state другой игры;
* очередь ограничена (`MaxQueueSize`); при переполнении команда отклоняется с
  понятной ошибкой, а не теряется молча;
* у команды есть `IdempotencyKey`/`CommandHash`, который можно вернуть клиенту;
  повторная команда с тем же ключом не должна применяться дважды;
* выполнение тика не должно блокироваться на неограниченных ожиданиях —
  проектировать без deadlock/livelock-сценариев.

Контракт ошибки правила: **ошибка правила не откатывает уже применённую
команду** — команда остаётся применённой, `tick` не увеличивается, публикуется
`RuleFailed`. Транзакционный режим включается явно через
`GameBuilder.WithTransactionalRules()` (`GameSession.IsTransactionalRules`) и
реализуется декоратором `WorldTransactionCommand`, который снимает снимок мира
(статус, победитель, tick, sequence, объекты и их свойства, destroyed, player
teams, состояние RNG) и очередей (pending, известные ключи идемпотентности,
последний sequence) и откатывает всё при исключении. Метрики, опубликованные
события и внешние side effects не откатываются. Поведение по умолчанию
зафиксировано тестом-якорем
`RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick`.

### FR-14. Сериализация состояния

**Приоритет:** Must.

Сериализуется **состояние**, а не живые сервисы и делегаты.

В snapshot входят:

* версия формата;
* id и хеш `GameDefinition`;
* tick и последний `Sequence`;
* состояние RNG;
* дерево scope и текущий scope;
* объекты и их свойства;
* очередь команд в виде `CommandEnvelope`;
* команды/стратегии как **описатели**, а не CLR-объекты;
* результаты/победитель, если игра завершена.

Не сериализуются:

* `Func<>`, `Action<>`, делегаты;
* `Type` без assembly-qualified имени;
* `PropertyInfo`, `IServiceProvider`;
* transient-состояние UI.

Формат: JSON через `System.Text.Json`, с версионированием и конвертерами для
`Vector2`, полиморфных объектов и команд. Допускается бинарный формат позже.

**Приёмка:** snapshot → JSON → snapshot даёт то же поведение и тот же финальный
tick при одинаковых входных командах.

### FR-15. Холодная миграция

**Приоритет:** Must.

Сценарий:

1. сервер A ставит игру на паузу;
2. дожидается выполнения текущей команды;
3. сохраняет snapshot;
4. передаёт snapshot серверу B;
5. сервер B загружает `GameDefinition`, восстанавливает scope, объекты и очередь;
6. клиенты переподключаются;
7. игра продолжается с того же tick.

Требования:

* snapshot содержит `GameDefinitionHash`; при несовпадении — отказ;
* после восстановления `Sequence` продолжается, а не начинается с нуля;
* команды, уже выполненные до миграции, не выполняются повторно.

### FR-16. Горячая миграция

**Приоритет:** Should (желательно Must к защите).

Сценарий:

1. сервер A — активный лидер;
2. сервер B получает snapshot и подписывается на дельты;
3. B догоняет состояние по `Sequence`;
4. A останавливает приём новых команд (freeze);
5. B подтверждает последний `Sequence`;
6. происходит cutover;
7. клиенты продолжают работу.

Требования:

* дельты монотонны и идемпотентны;
* обнаружение разрыва `Sequence` и запрос полного snapshot;
* повторная доставка дельты не меняет состояние дважды;
* после cutover старый лидер не принимает команды.

### FR-17. Остановка и перезапуск

**Приоритет:** Must.

Движок поддерживает операции:

* `Pause`;
* `Snapshot`;
* `Stop`;
* `Start`;
* `Resume`.

После `Stop` состояние не теряется, если был сохранён snapshot. После `Start`
игра либо начинается заново, либо восстанавливается из snapshot — режим задаётся
явно.

### FR-18. Наблюдаемость и нагрузка

**Приоритет:** Should.

Минимальные метрики:

* количество активных игр/scope;
* размер очередей;
* тики/сек;
* количество команд;
* thread id → scope;
* ошибки выполнения команд.

Нагрузочный тест: N игр параллельно, M команд на игру, проверка отсутствия
потери состояния и гонок. Допускается сравнение throughput при нескольких
процессах/прокси, но это не блокирует MVP.

### FR-19. Тесты

**Приоритет:** Must.

Обязательные группы:

1. IoC: register/resolve, parent lookup, override, missing key, type mismatch.
2. Scopes: current, set, nested, restore after exception, thread isolation.
3. `InSeparateScopeCommand`: возврат scope, вложенность.
4. Adapters: генерация по интерфейсу, auto get/set, custom strategy, full-name keys.
5. Inheritance: базовый/производный интерфейс, override стратегии.
6. DSL: парсинг, ошибки, команды, `Move` и `KnightMove`.
7. Runtime: две игры в разных scope, одинаковый ключ `Movement`.
8. Serialization: roundtrip, версия, hash mismatch.
9. Migration: cold, hot, duplicate delta, gap.
10. Concurrency: параллельные игры, thread-local scope.

---

## 6. Нефункциональные требования

| ID | Требование |
|---|---|
| NFR-01 | SOLID: ядро не зависит от конкретной игры |
| NFR-02 | OCP: новая игра/команда/стратегия добавляется без правки ядра |
| NFR-03 | DIP: зависимости через интерфейсы, DI в composition root |
| NFR-04 | Никаких `if (obj is Ship)` в движке |
| NFR-05 | Детерминированный порядок команд |
| NFR-06 | Понятные ошибки с ключом, scope и типом |
| NFR-07 | Потокобезопасность root scope; game scope — один поток/актор |
| NFR-08 | Сериализация не тащит UI и инфраструктуру в ядро |
| NFR-09 | Покрытие ключевых сценариев тестами |
| NFR-10 | Документация DSL и миграции |

---

## 7. DSL: назначение и минимальный контракт

DSL должен быть достаточно выразительным, чтобы описать:

* игру, команды и объекты;
* команды как композицию других команд;
* проверки;
* правила перемещения;
* регистрацию `"Movement"` в scope игры.

Полная грамматика — в [dsl.md](dsl.md). Обязательный минимум:

```text
game "Starships"

team Team1
team Team2

interface IMovingObject {
    Position: Vector2
    command Move(delta: Vector2)
}

object Starship implements IMovingObject {
    team: Team1
    Position: (0, 0)
    Angle: 0
    Fuel: 100
}

command MoveForward(ship: Starship, delta: Vector2) {
    ship.Position = ship.Position + delta
}

command SpendFuel(ship: Starship, amount: Number) {
    ship.Fuel = ship.Fuel - amount
}

command Movement(ship: Starship, delta: Vector2) {
    check ship.Fuel > 0
    MoveForward(ship, delta)
    SpendFuel(ship, 1)
}

command KnightMove(piece: Starship, target: Vector2) {
    Movement(piece, target + (2, 1))
}
```

Ключевое требование: `Movement` — это **имя capability**, а не жёстко зашитый
класс. Для танка в другом файле можно зарегистрировать другое тело `Movement`.

---

## 8. Архитектура

### 8.1. Проекты

| Проект | Ответственность |
|---|---|
| `GameEngine.Abstractions` | `IGameItem`, `ICommand`, `IScope`/`IRawScope`, `IAdapterFactory`, `IPropertyStrategy`, ключи, `CommandEnvelope`, `GameWorld` и узкие ISP-виды |
| `GameEngine.IoC` | адаптер над IoC преподавателя: scope, `ThreadLocal`, `Register/Resolve`, `InSeparateScopeCommand` |
| `GameEngine.Adapters` | генерация адаптеров, `AdapterPropertyDispatcher`/`AdapterMethodDispatcher`, auto/custom стратегии, reflection-кэш |
| `GameEngine.Commands` | только обобщённые команды ядра, `MacroCommand`, macro-композиции `Move`/`Shoot`/`Turn`, `SpawnObjectCommand`/`DestroyObjectCommand` |
| `GameEngine.Policies.SpaceArena` | игровая лексика SpaceArena: `SpawnShipCommand`, `SpawnMeteorCommand`, `CallFuelTruckCommand`, `DestroyShipCommand`, матчмейкинг |
| `GameEngine.Dsl` | lexer, parser, AST, validator, компиляция в `GameDefinition` |
| `GameEngine.Runtime` | `GameBuilder`, `GameSession`, тики, очередь команд, правила, дельты, `CanonicalJson`, метрики, opt-in `WorldTransactionCommand` |
| `GameEngine.Hosting` | extension `WithCompiledGame` — интеграция Runtime и Dsl |
| `GameEngine.Serialization` | snapshot/delta, JSON-конвертеры, миграция |
| `GameEngine.Demo` | CLI-пример и `.game` файлы |
| `GameEngine.Http` | минимальный Kestrel-хост над `GameHost`/`GameSession` |
| `GameEngine.Analyzers` | SOLID-анализатор GE0001–GE0004, analyzer-зависимость времени сборки |
| `GameEngine.Tests` | unit/integration/concurrency/migration тесты |
| `GameEngine.ArchTests` | архитектурные тесты (границы проектов, ISP-разделения) |
| `GameEngine.Analyzers.Tests` | тесты правил GE0001–GE0004 |

Зависимости:

```text
Dsl ──► Abstractions
Adapters ──► Abstractions
IoC ──► Abstractions
Commands ──► Abstractions
Policies.SpaceArena ──► Abstractions, Commands
Runtime ──► Abstractions, IoC, Adapters, Commands
Hosting ──► Runtime, Dsl
Serialization ──► Abstractions, Runtime
Demo ──► всё
Http ──► Adapters, Dsl, Runtime, Serialization, Hosting
```

`Abstractions` не зависит от остальных проектов. `Runtime` больше **не**
ссылается на `Dsl` — эта связка живёт в `Hosting`. `GameEngine.Analyzers`
подключается к проектам `src` как `ProjectReference` с
`OutputItemType="Analyzer"` и `ReferenceOutputAssembly="false"`
(`src/Directory.Build.props`).

### 8.2. Builder и macro-инициализация

Builder не заменяет команды, а собирает `InitializeGameCommand` — `MacroCommand`
из регистраций capability, создания начальных объектов, `StartGameCommand` и
`ShowStartCommand`. Игровые действия тоже являются macro:

```text
Move  = CheckFuel + MoveForward + SpendFuel
Shoot = CheckAmmo + SpawnProjectile + SpendAmmo
Turn  = CheckAngularVelocity + Rotate
```

Поэтому добавление новой игры не требует `if (obj is Ship)` в ядре: Builder
описывает типы объектов и их capability, а `IoC.Resolve<ICommand>("Movement", obj)`
одинаково вызывается для любого объекта. Полный каталог команд:
`docs/implementation-plan.md`.

### 8.3. Основные интерфейсы

```csharp
public interface IGameItem
{
    string Id { get; }
    string Type { get; }
    IReadOnlyDictionary<string, object?> Properties { get; }
}

/// <summary>Необязательный порт для объектов, которые умеют менять property bag.</summary>
public interface IMutableGameItem : IGameItem
{
    object? GetProperty(string propertyName);
    void SetProperty(string propertyName, object? value);
    bool HasProperty(string propertyName);
}

public interface ICommand
{
    void Execute();
}

/// <summary>Узкий порт резолва команд; адаптер над scope передаётся из composition root.</summary>
public interface ICommandResolver
{
    ICommand Resolve(string key, params object[] args);
}

public interface IScope
{
    string Id { get; }
    IScope? Parent { get; }
    bool IsRoot { get; }
    IReadOnlyCollection<string> RegistrationKeys { get; }
    object Resolve(string key, params object[] args);
    void Register(string key, Func<object[], object> factory);
}

public interface IAdapterFactory
{
    T Create<T>(IGameItem item) where T : class;
}

public interface IPropertyStrategy
{
    /// <summary>Read-only стратегии возвращают false.</summary>
    bool CanWrite => true;
    object? Read(IGameItem item, PropertyKey key);
    void Write(IGameItem item, PropertyKey key, object? value);
}
```

### 8.4. IoC и scope

```text
Root scope (thread-safe)
  ├─ "Movement" → default/engine command factory
  ├─ "Scopes.Current"
  ├─ "Scopes.CurrentSet"
  └─ "Adapters.Factory"

Game scope A (thread-local)
  ├─ parent → Root
  ├─ "Movement" → ShipMoveCommand factory
  ├─ "Game.Objects"
  └─ "Game.Rules"

Game scope B (thread-local)
  ├─ parent → Root
  ├─ "Movement" → TankMoveCommand factory
  └─ ...
```

Один и тот же код:

```csharp
var cmd = IoC.Resolve<ICommand>("Movement", obj);
cmd.Execute();
```

В scope A получает корабль, в scope B — танк. Никаких проверок типа в вызывающем
коде нет.

### 8.5. Генерация адаптера

```text
IAdapterFactory.Create<IMovingObject>(item)
          │
          ▼
  dynamic proxy / Reflection.Emit
          │  get Position
          ▼
  IGameItemPropertyAccessor.Read(item, key)
          │
          ├─ custom strategy (policy library)
          └─ auto strategy (reflection)
```

Ключ строится по `typeof(IMovingObject).FullName + ".Position"`, а не по имени
сгенерированного класса.

### 8.6. Наследование

```text
IMovingObject
   ▲
   │
IShip          ITank
```

* адаптер `IShip` умеет всё, что умеет `IMovingObject`;
* стратегия `IShip.Position` перекрывает `IMovingObject.Position`;
* если стратегии для `IShip.Position` нет, используется стратегия базового
  контракта;
* `GameItem`-классы тоже могут наследоваться; auto-стратегия ищет свойство по
  цепочке базовых типов.

---

## 9. Сериализация и миграция: модель

### 9.1. Snapshot

```json
{
  "formatVersion": 1,
  "gameId": "starships-01",
  "gameDefinitionHash": "sha256:...",
  "tick": 120,
  "sequence": 345,
  "rng": { "seed": 42, "state": 991 },
  "currentScopeId": "game-starships-01",
  "scopes": [
    {
      "id": "root",
      "parentId": null,
      "isRoot": true,
      "registrations": [
        { "key": "Scopes.Current", "kind": "command", "target": "Scopes.Current" }
      ]
    },
    {
      "id": "game-starships-01",
      "parentId": "root",
      "isRoot": false,
      "registrations": [
        { "key": "Movement", "kind": "command", "target": "Game.Starships.Movement" }
      ]
    }
  ],
  "objects": [
    {
      "id": "ship-1",
      "type": "Starship",
      "team": "Team1",
      "properties": {
        "Position": { "x": 10, "y": 20 },
        "Angle": 0,
        "Fuel": 95
      }
    }
  ],
  "queue": [
    {
      "sequence": 346,
      "scopeId": "game-starships-01",
      "command": "Movement",
      "args": { "objectId": "ship-1", "delta": { "x": 1, "y": 0 } }
    }
  ]
}
```

### 9.2. Команды в очереди

В очереди хранятся **описатели**:

```csharp
public sealed record CommandEnvelope(
    long Sequence,
    string ScopeId,
    string CommandKey,
    IReadOnlyDictionary<string, object?> Arguments);
```

При восстановлении `CommandEnvelope` превращается в `ICommand` через
`IoC.Resolve<ICommand>(CommandKey, args)` в нужном scope.

Это позволяет:

* не сериализовать делегаты;
* пережить перезапуск процесса;
* перенести игру на сервер с тем же `GameDefinition` и policy-библиотекой.

### 9.3. Горячая миграция

```text
Server A (leader)
  snapshot ──────────────► Server B (replica)
  delta(seq=346) ────────► apply
  delta(seq=347) ────────► apply
  freeze new commands
  ack(347)
  cutover ───────────────► B leader
```

Требования:

* каждая дельта идемпотентна по `Sequence`;
* при gap — запрос snapshot;
* после cutover A не принимает команды;
* клиенты используют `Sequence` для переподключения.

---

## 10. Что можно взять из `repo_last_semester`

Подробный разбор — в [repo-reuse.md](repo-reuse.md). Кратко:

| Элемент | Решение |
|---|---|
| `ICommand` | Взять контракт `void Execute()` |
| `MoveCommand`, `RotateCommand` | Взять как примеры, обобщить под DSL |
| `MacroCommand` | Взять идею композиции команд |
| `IMovingObject`, `IRotatingObject` | Взять как узкие порты |
| `Ioc` | Взять API `Register/Resolve`, переписать под scopes/thread-local |
| `Vector`, `Angle` | Не брать как есть: заменить на `Vector2`/double |
| `RegisterIoCDependency*` | Заменить компилятором DSL |
| `IocTests` | Расширить тестами scope/потоков |
| `VectorTests`, `AngleTests` | Взять как пример тестов value objects |

Старый `Ioc` — статический глобальный словарь без scope. Его нельзя использовать
как ядро нового движка, но его контракт и тесты полезны.

---

## 11. Приёмочные сценарии

### AC-01. Два мира, один ключ

```csharp
using (Scopes.Enter(shipScope))
{
    var command = IoC.Resolve<ICommand>("Movement", ship);
    command.Execute();
    // ship moved by ship rules
}

using (Scopes.Enter(tankScope))
{
    var command = IoC.Resolve<ICommand>("Movement", tank);
    command.Execute();
    // tank moved by tank rules
}
```

Один и тот же вызов `Resolve<ICommand>("Movement", obj)` даёт разные команды.

### AC-02. Шахматный конь

DSL-файл задаёт `KnightMove`, который двигает объект на `(2, 1)`.
Тест проверяет итоговую позицию. В коде движка нет `if (isKnight)`.

### AC-03. Одинаковые имена свойств

`IShip.Velocity` и `ITank.Velocity` имеют разные стратегии, потому что ключи
содержат полные имена контрактов. Тест проверяет разные результаты.

### AC-04. Адаптер без ручного класса

Тест создаёт `IAdapterFactory.Create<IMovingObject>(item)` и вызывает
`Move`/`Position`. В тестовом проекте нет класса `MovingObjectAdapter`.

### AC-05. Наследование

`IShip : IMovingObject`; стратегия для `IShip.Position` перекрывает базовую.
Полиморфный вызов через `IMovingObject` использует правильную стратегию.

### AC-06. Scope-матрешка

`InSeparateScopeCommand` выполняет команду в чужом scope, затем возвращает
исходный scope даже при исключении.

### AC-07. Thread-local

Два потока одновременно имеют разные текущие scope; команды не смешиваются.

### AC-08. Холодная миграция

Snapshot с сервера A загружается на B; после продолжения tick и sequence
совпадают с ожидаемыми.

### AC-09. Горячая миграция

B получает snapshot + дельты, догоняет A, происходит cutover; повторная дельта
не меняет state дважды.

### AC-10. Сериализация не тащит сервисы

В JSON нет `Func`, `Type`, `PropertyInfo`, `IServiceProvider`, UI-полей.

### AC-11. Очередь и дубликаты

При переполнении ограниченной очереди команда отклоняется с ошибкой. Повторная
команда с тем же `IdempotencyKey` не меняет состояние второй раз; клиент получает
хеш/ключ для диагностики.

---

## 12. Этапы

| Этап | Результат |
|---|---|
| M0 | Архив старого проекта, ТЗ, DSL-спека, анализ repo_last_semester |
| M1 | IoC со scope, `ThreadLocal`, `InSeparateScopeCommand`, тесты |
| M2 | Генерация адаптеров, auto/custom стратегии, полные ключи, тесты |
| M3 | DSL-парсер, компиляция команд, запуск `Move`/`KnightMove` |
| M4 | Runtime-цикл, две игры в разных scope, тесты |
| M5 | Snapshot/delta, холодная миграция |
| M6 | Горячая миграция, нагрузочный тест, демо |

---

## 13. Риски и открытые вопросы

| Риск | mitigation |
|---|---|
| DSL станет слишком сложным | начать с v0: declarations + commands + check + expressions |
| `DispatchProxy` не умеет часть сценариев | fallback на `Reflection.Emit`, тест на ограничения |
| Сериализация scope-регистраций | хранить описатели, а не делегаты |
| Hot migration | начать с cold, затем delta + cutover |
| Гонки в дочерних scope | один scope — один игровой поток/актор |
| Старый `Ioc` статический | новый `IoC` — фасад над scope-контейнером, не глобальный словарь |
| Полное имя для сгенерированного адаптера | ключ по контракту, не по runtime-типу прокси |
| Смешение game scope и root scope | явные `Scopes.Enter`/`InSeparateScopeCommand` |

Открытые вопросы для согласования:

1. Достаточно ли CLI, или нужен HTTP-интерфейс?
2. Нужен ли source generator или `DispatchProxy`/`Reflection.Emit`?
3. Нужна ли горячая миграция к защите или достаточно холодной + дизайна?
4. Нужен ли внешний JSON-policy-файл вдобавок к assembly-атрибутам?

---

## 14. Definition of Done

ТЗ считается реализованным, когда:

Отмечено 2026-11-28 по фактическому прогону: `dotnet build AdaptiveGame\GameEngine.sln`
— 0 warnings, 0 errors; 162 теста (106 + 29 + 27) зелёные; подробные
доказательства — в [traceability.md](traceability.md) §8.

* [x] DSL-файл загружается без перекомпиляции;
* [x] `IAdapterFactory.Create<T>` генерирует адаптер;
* [x] auto- и custom-стратегии работают;
* [x] ключи содержат полные имена контрактов;
* [x] `IoC.Resolve<ICommand>("Movement", obj)` одинаков в разных scope;
* [x] `InSeparateScopeCommand` восстанавливает scope;
* [x] два потока не смешивают текущие scope;
* [x] snapshot → JSON → snapshot сохраняет поведение;
* [x] холодная миграция восстанавливает игру;
* [x] горячая миграция либо реализована, либо явно вынесена в Should;
* [x] ограниченная очередь и идемпотентность команд работают;
* [x] тесты покрывают AC-01…AC-11;
* [x] README и docs описывают запуск и расширение.

---

## 15. Связанные документы

* [DSL v0](dsl.md)
* [Разбор repo_last_semester](repo-reuse.md)
* [Карта абстракций](abstractions.md)
* [Карта абстракций в Obsidian Canvas](abstractions.canvas)
* [AI-агенты разработки](ai-agents.md)
