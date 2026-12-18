# Анализ `repo_last_semester`

Проверен репозиторий:

```text
C:\stud\5 sem\OOAIP\repo_last_semester
```

Это отдельное solution `GameServer` на .NET 8. Оно полезно как источник идей и
небольших контрактов, но не покрывает требования нового ТЗ.

---

## 1. Что там есть

| Файл/группа | Содержание |
|---|---|
| `GameServer/IoC/Ioc.cs` | статический `Ioc` с `Register/Resolve` и стратегиями `Func<object[], object>` |
| `GameServer/Interfaces/ICommand.cs` | `void Execute()` |
| `GameServer/Commands/MoveCommand.cs` | команда перемещения через `IMovingObject` |
| `GameServer/Commands/RotateCommand.cs` | команда поворота через `IRotatingObject` |
| `GameServer/Commands/MacroCommand.cs` | композиция команд |
| `GameServer/Commands/CommandInjectableCommand.cs` | инъекция команды |
| `GameServer/Commands/SendCommand.cs` | отправка команды через `ICommandReceiver` |
| `GameServer/Commands/RegisterIoCDependency*.cs` | регистрация команд в `Ioc` |
| `GameServer/Interfaces/IMovingObject.cs` | `void Move(Vector position)` |
| `GameServer/Interfaces/IRotatingObject.cs` | `Angle`, `AngularVelocity`, `SetAngle` |
| `GameServer/Models/Vector.cs` | целочисленный вектор произвольной размерности |
| `GameServer/Models/Angle.cs` | угол в виде дроби |
| `GameServer.Tests/*` | xUnit-тесты IoC, команд, моделей |

---

## 2. Что можно взять

### 2.1. `ICommand`

Контракт полностью подходит:

```csharp
public interface ICommand
{
    void Execute();
}
```

Его можно перенести почти без изменений в `GameEngine.Abstractions`.

### 2.2. `IMovingObject` и `IRotatingObject`

Это хорошие примеры узких портов:

```csharp
public interface IMovingObject
{
    void Move(Vector position);
}

public interface IRotatingObject
{
    Angle Angle { get; }
    Angle AngularVelocity { get; }
    void SetAngle(Angle angle);
}
```

В новом движке:

* `IMovingObject` останется примером интерфейса, под который генерируется адаптер;
* `Vector` лучше заменить на `Vector2` (`double X, Y`);
* `Angle` можно оставить как value object или заменить на `double Degrees`;
* для DSL команда должна быть не только `Move`, но и произвольная `Movement`.

### 2.3. `MoveCommand`, `RotateCommand`, `MacroCommand`

Полезны как примеры:

* команда знает только порт, а не конкретный объект;
* `MacroCommand` показывает композицию;
* `CommandInjectableCommand` показывает отложенную команду.

Их можно перенести/обобщить:

```csharp
public sealed class MoveObjectCommand : ICommand
{
    private readonly IMovingObject _target;
    private readonly Vector2 _delta;

    public void Execute() => _target.Move(_delta);
}
```

Но для DSL нужен **фабричный** слой: команда создаётся по имени capability и
аргументам, а не жёстко через `new MoveCommand(...)`.

### 2.4. `Ioc.Register/Resolve`

API полезен:

```csharp
Ioc.Register("Commands.Move", args => new MoveCommand(...));
var command = Ioc.Resolve("Commands.Move", args);
```

Что нужно сохранить:

* строковый ключ;
* объект или фабрика;
* `Resolve` с аргументами;
* понятная ошибка при отсутствии регистрации.

### 2.5. Тесты

`IocTests`, `MoveCommandTests`, `RotateCommandTests`, `VectorTests`, `AngleTests`
полезны как образец структуры тестов. Их нужно расширить:

* scope/thread-local;
* adapter generation;
* serialization/migration;
* DSL.

---

## 3. Что нельзя брать как есть

### 3.1. Статический `Ioc`

`GameServer/IoC/Ioc.cs` использует глобальные статические словари:

```csharp
private static readonly Dictionary<string, object> _dependencies = new();
private static readonly Dictionary<string, Func<object[], object>> _strategies = new();
```

Проблемы:

* нет scope;
* нет parent-scope;
* нет thread-local;
* тесты вынуждены вызывать `Ioc.Clear()`;
* две игры в одном процессе будут делить регистрации;
* нельзя корректно перенести состояние;
* нет потокобезопасности.

Решение: не писать свой контейнер. Использовать IoC преподавателя и сделать над
ним адаптер под `IScope`/`ThreadLocal`. Root scope потокобезопасен, game scope —
нет.

### 3.2. Ручные команды под каждый вид движения

`MoveCommand`, `RotateCommand` полезны как примеры, но в новом движке нельзя
добавлять по классу на каждую игру. Нужно:

* DSL-компилятор создаёт команды из описания;
* capability `"Movement"` регистрируется в game scope;
* вызов `Resolve<ICommand>("Movement", obj)` одинаков для всех игр.

### 3.3. `Vector` с `int[]`

Для кораблей/танков/шахмат нужны:

* `double` для позиции и скорости;
* `Vector2`;
* нормализация, расстояние, операции.

`Vector` из старого репозитория можно оставить как пример, но не как основной тип.

### 3.4. `Angle` как дробь

В старом коде `Angle` — дробь. Для нового движка проще `double Degrees` или
`Vector2 Direction`, чтобы DSL и сериализация были прозрачнее.

### 3.5. `RegisterIoCDependency*`

Эти классы регистрируют команды вручную. В новом движке их роль выполняет
DSL-компилятор:

```text
capability "Movement" = Movement
    ↓
gameScope.Register("Movement", commandFactory)
```

---

## 4. Что делать с архитектурой

Предлагаемая схема:

```text
GameEngine.Abstractions
  ICommand, IGameItem, IScope, IAdapterFactory, IPropertyStrategy

GameEngine.IoC
  Scope, ScopeContainer, ThreadLocal current, InSeparateScopeCommand

GameEngine.Adapters
  DynamicAdapterFactory, AutoPropertyStrategy, PolicyStrategyRegistry

GameEngine.Dsl
  Lexer, Parser, Ast, Compiler, GameDefinition

GameEngine.Runtime
  GameSession, TickLoop, CommandQueue, Rules

GameEngine.Serialization
  Snapshot, Delta, Json converters, Migration

GameEngine.Tests
  IoC, scopes, adapters, DSL, runtime, serialization, migration
```

Зависимости:

```text
Abstractions ← IoC
Abstractions ← Adapters
Abstractions ← Dsl
Abstractions ← Runtime
Abstractions ← Serialization
Runtime ← IoC, Adapters, Dsl
Serialization ← Runtime
```

---

## 5. Итог

Из `repo_last_semester` стоит взять:

* `ICommand`;
* идею `MoveCommand`/`RotateCommand`/`MacroCommand`;
* `IMovingObject`/`IRotatingObject` как примеры портов;
* `Register/Resolve` API;
* структуру тестов.

Нельзя взять:

* глобальный статический `Ioc` без scope;
* жёсткие команды под каждый вид движения;
* `int`-вектор как основной тип;
* ручные регистрации вместо DSL.

Итоговая оценка: **концептуально полезен, но требует переписывания**.
Ориентировочно 30–40% идей/контрактов переиспользуются, код ядра IoC и команд
пишется заново.
