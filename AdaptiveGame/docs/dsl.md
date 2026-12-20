# DSL описания игры (v0)

DSL — внешний язык, которым задаётся конкретная игра. Движок не должен знать,
что такое «корабль», «танк» или «конь»: он знает только объекты, свойства,
команды, проверки и scope-регистрации.

Документ фиксирует минимальный язык. Синтаксис можно расширять, но перечисленные
возможности обязательны.

---

## 1. Пример: корабли

```text
game "Starships"

team Team1
team Team2

interface IMovingObject {
    property Position: Vector2
    command Move(delta: Vector2)
}

object Starship implements IMovingObject {
    team: Team1
    property Position: Vector2 = (0, 0)
    property Angle: Number = 0
    property Fuel: Number = 100
}

command MoveForward(ship: Starship, delta: Vector2) {
    ship.Position = ship.Position + delta
}

command SpendFuel(ship: Starship, amount: Number) {
    ship.Fuel = ship.Fuel - amount
}

command Movement(ship: Starship, delta: Vector2 = (1, 0)) {
    check ship.Fuel > 0
    MoveForward(ship, delta)
    SpendFuel(ship, 1)
}

initial "ship-1": Starship

capability "Movement" = Movement
```

Смысл: `Movement` — это capability, которую движок запрашивает через
`IoC.Resolve<ICommand>("Movement", ship)`. Внутри неё может быть любая
последовательность команд.

---

## 2. Пример: танк

Другой файл, тот же движок:

```text
game "Tanks"

team Red
team Blue

interface IMovingObject {
    property Position: Vector2
    command Move(delta: Vector2)
}

object Tank implements IMovingObject {
    team: Red
    property Position: Vector2 = (4, 4)
    property TrackSpeed: Number = 2
    property Direction: Vector2 = (1, 0)
}

command TrackMove(tank: Tank, cells: Vector2) {
    tank.Position = tank.Position + tank.Direction * cells.x
}

command Movement(tank: Tank, cells: Vector2 = (1, 0)) {
    check tank.TrackSpeed > 0
    TrackMove(tank, cells)
}

initial "tank-1": Tank

capability "Movement" = Movement
```

Вызов в коде тот же:

```csharp
var command = IoC.Resolve<ICommand>("Movement", tank);
command.Execute();
```

---

## 3. Пример: шахматный конь

```text
game "Chess"

team White
team Black

object Knight {
    team: White
    property Position: Vector2 = (1, 0)
    property HasMoved: Boolean = false
}

command KnightMove(piece: Knight, target: Vector2 = (3, 1)) {
    check target.x == piece.Position.x + 2
    check target.y == piece.Position.y + 1
    piece.Position = target
    piece.HasMoved = true
}

initial "knight-1": Knight

capability "Movement" = KnightMove
```

Ключевое: `Move` не обязан быть «сдвигом на вектор скорости». Движок не содержит
проверок шахматных правил — они целиком в DSL.

---

## 4. Лексика

| Элемент | Пример |
|---|---|
| Идентификатор | `Starship`, `MoveForward`, `Team1` |
| Число | `42`, `-3`, `1.5` |
| Строка | `"Movement"` |
| Булево | `true`, `false` |
| Вектор | `(2, 1)` |
| Комментарий | `// до конца строки` |
| Разделитель | `;` или перевод строки |

Имена команд и capability чувствительны к регистру. Рекомендуется
`PascalCase` для типов и команд, `camelCase` для параметров.

---

## 5. Структура файла

```text
game <string>

team <identifier>*

interface <qualified-name> {
    property <identifier>: <qualified-name>
    command <identifier>(<params>)
}

object <qualified-name> [implements <qualified-name>[, ...]] {
    team: <identifier>
    property <identifier>: <qualified-name> = <expression>
}

command <identifier>(<params>) {
    <statement>*
}

initial <string|identifier>: <object-type>

capability <string> = <command-name>
capability <string> = <policy-key-string> on <object-type>
```

`<qualified-name>` — идентификатор, возможно составной: `Game.Ship`, `Domain.Enemy`.
Точка внутри имени типа не является доступом к члену; в выражениях
`ship.Position.x` по-прежнему означает свойство `x` у `Position`.

Порядок объявлений не важен, но ссылки должны разрешаться после полного разбора
файла. Параметр команды может иметь значение по умолчанию:
`delta: Vector2 = (1, 0)`.

`initial` создаёт начальный объект при `GameBuilder.WithCompiledGame(...)`.
Это позволяет запускать `.game`-файл без дополнительного C#-кода:

```powershell
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj -- run --file AdaptiveGame\games\starships.game
```

### 5.1. Загрузка файла

```csharp
var compiler = new DslCompiler();
var ships = compiler.CompileFile("games/starships.game");
var tanks = compiler.CompileFile("games/tanks.game");

var shipGame = new GameBuilder("starships", adapters, events)
    .WithCompiledGame(ships)
    .BuildAndStart();

var tankGame = new GameBuilder("tanks", adapters, events)
    .WithCompiledGame(tanks)
    .BuildAndStart();
```

Один `DslCompiler` можно использовать повторно: каждый вызов возвращает
независимый `CompiledGame`, а игры получают разные scope. Ошибки парсера/валидатора
содержат строку и позицию.

---

## 6. Типы

| Тип | Назначение |
|---|---|
| `Number` | `double`/`int` в зависимости от операции |
| `Boolean` | условия |
| `String` | имена, сообщения |
| `Vector2` | позиция/направление |
| `<ObjectType>` | ссылка на объект игры; допускается dotted-имя `Game.Ship` |
| `<Interface>` | полиморфная ссылка; допускается dotted-имя |

Типы проверяются валидатором на этапе компиляции: известность object/interface,
существование команды и свойства при присваивании. Полная статическая типизация
всех выражений — следующий шаг; ошибки времени выполнения приходят как
`CommandRejectedException` с указанием строки.

---

## 7. Команды

### 7.1. Объявление

```text
command MoveForward(ship: Starship, delta: Vector2) {
    ship.Position = ship.Position + delta
}
```

Команда компилируется в `ICommand`-фабрику. Параметры команды — это аргументы
`IoC.Resolve<ICommand>("...", args)`.

### 7.2. Композиция

```text
command Movement(ship: Starship, delta: Vector2 = (1, 0)) {
    check ship.Fuel > 0
    MoveForward(ship, delta)
    SpendFuel(ship, 1)
}
```

Внутри команды можно:

* вызывать другие команды;
* проверять условия через `check`;
* изменять свойства объектов;
* объявлять локальные переменные через `let name = <expression>`;
* использовать `if`/`else`;
* создавать объекты через `spawn`, уничтожать через `destroy` и завершать
  команду через `return`;
* использовать параметры со значениями по умолчанию (`delta: Vector2 = (1, 0)`).

```text
command Movement(ship: Starship, delta: Vector2 = (1, 0)) {
    let step = delta * 2
    check ship.Fuel > 0
    MoveForward(ship, step)
    SpendFuel(ship, 1)
}
```

### 7.3. `spawn`, `destroy`, `return`

`spawn` создаёт объект объявленного типа со значениями свойств по умолчанию:

```text
command SpawnEnemy(player: Game.Player) {
    spawn "enemy-2": Game.Enemy
}
```

* id задаётся строкой или идентификатором;
* тип должен быть объявлен в этом же файле;
* объект добавляется в `IGameWorld` и получает capability своего типа;
* повторный `spawn` с существующим id отклоняется;
* публикуется событие `ObjectCreated`.

`destroy` принимает ссылку на объект или его id:

```text
command KillEnemy(player: Game.Player) {
    destroy "enemy-2"
}
```

Объект помечается destroyed (`IGameWorld.MarkDestroyed`) и публикуется
`ObjectDestroyed`; история destroyed сохраняется в snapshot.

`return` завершает текущую DSL-команду и пропускает оставшиеся statements:

```text
command SpawnAndStop(player: Game.Player) {
    spawn "enemy-2": Game.Enemy
    return
    player.Position = (9, 9)
}
```

Если после `spawn`/`destroy` команда падает на `check` или другой ошибке,
откатываются не только свойства, но и созданные/уничтоженные объекты.

### 7.4. `check`

```text
check ship.Fuel > 0
```

Если условие ложно:

* команда завершается ошибкой `CommandRejectedException`;
* движок откатывает свойства, созданные и уничтоженные объекты к состоянию
  до запуска DSL-команды;
* ошибка содержит имя команды, объект и условие.

Откат выполняется и для вложенных DSL-команд, поэтому макрокомпозиция не
оставляет частичных изменений при провале `check`. Технически снимок и откат
реализованы **внутри** `DslCommand` (свойства, созданные и уничтоженные
объекты). Общий транзакционный декоратор `WorldTransactionCommand`
(`GameEngine.Runtime`) доступен как **opt-in** для команд и правил: он снимает
снимок мира (статус, победитель, tick, sequence, объекты и их свойства,
destroyed, player teams, состояние RNG) и очередей (pending, известные ключи
идемпотентности, последний sequence) и откатывает всё при исключении; включается
через `GameBuilder.WithTransactionalRules()`. Метрики, опубликованные события и
внешние side effects не откатываются. На этот декоратор DSL пока не переведён —
`DslCommand` сохраняет собственный откат.

### 7.5. Композиция как MacroCommand

Команда из нескольких команд компилируется в `MacroCommand` или аналог:

```text
Movement = Sequence[
    Check(Fuel > 0),
    MoveForward,
    SpendFuel(1)
]
```

Это соответствует идее `MacroCommand` из `repo_last_semester`.

---

## 8. Выражения

Поддерживаются:

* арифметика: `+`, `-`, `*`, `/`;
* сравнения: `==`, `!=`, `<`, `<=`, `>`, `>=`;
* логика: `&&`, `||`, `!`;
* доступ к свойствам: `ship.Fuel`, `tank.Position.x`;
* вызовы функций: `Distance(a, b)`, `Cell(x, y)`;
* `Random()` и `RandomInt(min, max)` — детерминированный RNG мира;
* векторные литералы: `(2, 1)`;
* скобки.

Состояние RNG входит в snapshot, поэтому случайные решения воспроизводятся
после рестарта и миграции.

Пример:

```text
check Distance(ship.Position, target) <= 3
```

Встроенные функции минимальны. Сложные вычисления выносятся в команды или
пользовательские стратегии.

---

## 9. Capability и scope

`capability` — это именованная точка входа, которую движок запрашивает через IoC.

```text
capability "Movement" = Movement
```

Компилятор собирает фабрику, которую GameBuilder регистрирует в scope игры при старте.

```text
"Movement" → CommandFactory(Movement)
```

Правила:

* ключ capability — строка;
* идентификатор справа от `=` обозначает внутреннюю команду DSL;
* в одном game scope ключ уникален;
* root scope может содержать реализацию по умолчанию;
* game scope перекрывает root scope;
* вызов `IoC.Resolve<ICommand>("Movement", obj)` не зависит от текста команды.

### Действие из библиотеки политик

Строка в кавычках справа от `=` выбирает политику из разрешённого набора.
После `on` указывается конкретный тип объекта. Пример из
[`movement-heading.game`](../games/movement-heading.game)

```text
object Unit {
    property Position: Vector2 = (0, 0)
    property Angle: Angle = turns(1, 4)
    property Speed: Number = 4
}
initial "red": Unit
capability "Movement" = "heading.v1" on Unit
```

`turns(k, n)` задаёт начальное значение свойства Angle в долях оборота.
Числитель целый, знаменатель целый положительный. Это литерал для
инициализации свойства. В выражениях тела команды такой функции нет.

Demo и HTTP передают в DslCompiler таблицу MovementPolicies.Bindings, а в
AdapterFactoryBuilder — сборку стратегий SpaceArena. Без явно переданной
таблицы компилятор отклоняет внешние ключи. Имена CLR-типов из файла
не загружаются. Версия политики входит в строковый ключ.

| Ключ | Контракт | Входные свойства помимо Position |
|---|---|---|
| `heading.v1` | IShip | Angle, Speed |
| `tracks.v1` | ITank | Direction, TrackSpeed |

У этой формы capability один аргумент `objectId`. Фабрика проверяет исходные
значения свойств при компиляции и создаёт при исполнении адаптер указанного
контракта для MoveForwardCommand. Действие доступно через ключ в scope.
Вложенные вызовы внутри команд DSL по-прежнему разрешают только команды DSL.

### Пример двух scope

```text
scope game:starships
  "Movement" → StarshipMovement

scope game:tanks
  "Movement" → TankMovement
```

---

## 10. Объекты и адаптеры

DSL-объект:

```text
object Starship implements IMovingObject {
    property Position: Vector2 = (0, 0)
    property Fuel: Number = 100
}
```

Компилятор создаёт:

* `IGameItem` с типом `Starship` и словарём свойств;
* описание интерфейса `IMovingObject`;
* регистрацию адаптера/стратегий.

В C# это позволяет писать:

```csharp
var ship = adapterFactory.Create<IMovingObject>(item);
var position = ship.Position;
```

Без ручного класса `StarshipAdapter`.

Имена типов могут быть составными (`Game.Ship`, `Domain.Enemy`) и должны быть
объявлены в том же файле. C#-интерфейсы и policy-классы по-прежнему подключаются
на уровне Adapters/Builder; DSL ссылается на них через capability-команды.

---

## 11. Стратегии свойств

### 11.1. Автоматически

Если у `GameItem` есть свойство `Position`, а у интерфейса — `Position`, адаптер
читает/пишет его напрямую.

### 11.2. Пользовательская стратегия

В policy-библиотеке:

```csharp
[assembly: PropertyStrategy(
    typeof(IMovingObject),
    "Velocity",
    typeof(VelocityFromAngleAndSpeed))]

public sealed class VelocityFromAngleAndSpeed : IPropertyStrategy
{
    public object? Read(IGameItem item, PropertyKey key)
    {
        var angle = item.Get<double>("Angle");
        var speed = item.Get<double>("Speed");
        return Vector2.FromAngleDegrees(angle) * speed;
    }
}
```

Ключ:

```text
GameEngine.Examples.IMovingObject.Velocity
```

Стратегия не вешается на свойство интерфейса. Замена policy-библиотеки меняет
набор стратегий без правки интерфейса.

---

## 12. Ошибки DSL

Перед созданием фабрик компилятор проверяет граф вызовов команд, включая
обе ветви условия и внутренние команды без публичного ключа. Неизвестные
команды и циклы запрещены. Повторный вызов общей подпрограммы допустим.
При прямой передаче параметра конкретного объектного типа первым аргументом
проверяется совместимость с ожидаемым объектом или интерфейсом. Каждая ветвь
условия отслеживает переприсваивания независимо. После условия проверка
использует исходный тип, если имя параметра сохранилось в обеих ветвях.

Пример сообщения CompileFile и CompileFileAsync

```text
sample.game: DSL validation error at line 4: Sample (Unit): Outer -> Inner -> Missing. Unknown command 'Missing'.
```

Для исходной строки Compile не знает путь. Отсутствие публичного ключа
у внутренней команды не означает запрет.

### Область лиги

Из каталога AdaptiveGame запустите два матча на одном наборе правил.

```powershell
dotnet run --project src/GameEngine.Demo -c Release -- run --league=games/league/defaults.league --file games/league/local.game --file games/league/inherited.game --move=red --move=blue
```

Файл лиги содержит имя игры, интерфейсы, команды и публичные алиасы.
Состав сторон, типы объектов и начальные экземпляры задаёт матч.
MatchLeague сохраняет описание LeagueRules в дочерней области root.
Каждая игра получает отдельную дочернюю область лиги. Фабрики создаются
с контекстом этой игры при сборке, поэтому не захватывают мир соседа.

Локальная команда с собственным именем может занять ключ лиги
для одного типа при сохранении имён параметров. В примере для типа A
матч local делает два шага, матч inherited — один. Для B оба делают один.
Переопределение алиаса не переписывает прямые внутренние вызовы по имени.

Внешний код задаёт ограничения через `new LeagueRules(source, denied: ["Movement"])`.
Сравнение имён регистрозависимо. Запрещённый алиас исключается вместе
с его реализацией. Явная попытка вернуть этот алиас или вызвать запрещённую
команду через цепочку помощников отклоняется до запуска. Это запрет по имени,
он не распознаёт эквивалентную формулу, написанную заново.
Для нового ключа или расширения области действия на новый тип требуется
`allowExtensions: true`. В очередь на исполнение допускаются только
публичные возможности игры, проверка происходит при извлечении сообщения.
Без `--league` Demo продолжает работать с самостоятельными файлами.

### События атомарного шага

MatchLeague включает `GameBuilder.WithAtomicSteps()`. Этот режим использует
существующий откат мира и очереди. События, отправленные командой и правилами
через их контекст, откладываются до успешного завершения шага. Затем они
публикуются в исходном порядке перед TickCompleted. На повторной попытке
создаётся новый буфер. При отказе видны ActionRejected или RuleFailed.

Гарантия относится к одному владельцу сессии и вызову Tick. Прямой вызов
Execute, запись в стороннее хранилище и сбой получателя после фиксации
не откатываются. Для общего режима WithTransactionalRules без WithAtomicSteps
сохраняется немедленная публикация.

Парсер обязан выдавать:

```text
game.game:14:5: unknown command 'SpendFuel'
game.game:20:1: capability 'Movement' is already registered in this scope
game.game:7:12: property 'Fuel' is not declared on object 'Starship'
```

Ошибки не должны приводить к частично загруженной игре. Загрузка либо успешна,
либо отменена целиком.

---

## 13. Ограничения v0

* Нет пользовательских функций, кроме команд.
* Нет циклов (кроме команд, которые могут быть вызваны несколько раз).
* Нет сетевого DSL и асинхронных команд.
* Нет hot-reload DSL во время игры.
* Один файл — одна игра; импорт других файлов — расширение на будущее.

---

## 14. Расширения на будущее

* `include "common.game"` для общих интерфейсов/команд.
* `rule`-блоки с приоритетами.
* `on tick`, `on collision`, `on destroyed` обработчики.
* Импорт policy-файлов JSON.
* Визуальный редактор/схема.
* Генерация C#-классов из DSL для статической типизации.
