# IoC преподавателя: API и интеграция

**Источник:** `IoC.zip` → `core.dll`, `scopes.dll` (`.NET 8`).  
**Расположение в проекте:** `AdaptiveGame/lib/core.dll`, `AdaptiveGame/lib/scopes.dll`.

Свой контейнер не пишем. `GameEngine.IoC` — тонкий фасад над этими сборками.

---

## 1. Что есть в `core.dll`

```csharp
namespace App;

public interface ICommand
{
    void Execute();
}

public class Ioc
{
    public static T Resolve<T>(string dependency, params object[] args);
}
```

Ключевая особенность: `App.Ioc` — статический резолвер. Регистрация выполняется
через команду с ключом `"IoC.Register"`.

---

## 2. Что есть в `scopes.dll`

```csharp
namespace App.Scopes;

public sealed class InitCommand : App.ICommand;
public sealed class SetCurrentScopeCommand : App.ICommand;
public sealed class ClearCurrentScopeCommand : App.ICommand;
public sealed class RegisterDependencyCommand : App.ICommand;
public sealed class DependencyResolver;
```

`InitCommand` регистрирует инфраструктурные ключи:

| Ключ | Назначение |
|---|---|
| `IoC.Register` | регистрация зависимости |
| `IoC.Scope.Current` | текущий scope |
| `IoC.Scope.Current.Set` | установить текущий scope |
| `IoC.Scope.Current.Clear` | очистить текущий scope |
| `IoC.Scope.Create` | создать дочерний scope |
| `IoC.Scope.Create.Empty` | создать пустой scope |
| `IoC.Scope.Parent` | получить родительский scope |

Текущий scope хранится в `ThreadLocal`, поэтому у каждого потока свой текущий
scope. Это используется в `InSeparateScopeCommand`.

---

## 3. Как интегрировано

```csharp
new App.Scopes.InitCommand().Execute();

App.Ioc.Resolve<App.ICommand>(
    "IoC.Register",
    "Movement",
    (Func<object[], object>)(args => new MoveCommand(...))
).Execute();
```

Поверх этого:

* `GameIoC.Initialize()` — инициализирует `InitCommand` и переносит root
  регистрации в `Scope`-адаптер;
* `GameIoC.Resolve<T>(key, args)` — ищет регистрацию по цепочке scope под
  read-lock, а саму фабрику вызывает **вне** лока: фабрика, обратившаяся к
  контейнеру, не упирается в рекурсию лока. В `App.Ioc` резолв уходит только
  как путь совместимости, если текущий scope установлен в контейнер напрямую и
  движку неизвестен;
* `GameIoC.Register/RegisterInScope` — регистрация через `IoC.Register` под
  write-lock. Вызов `Register` из тела фабрики во время `Resolve` запрещён и
  даёт `InvalidOperationException` с понятным текстом;
* отсутствие ключа определяется по цепочке регистраций (текст исключения
  контейнера не разбирается) и даёт `InvalidOperationException` с именем ключа,
  даже если IoC преподавателя сообщает только о root parent;
* `GameScopes.Current/CurrentSet/New/Enter` — работа со scope;
* `GameScopes.ThreadScopeMap` — диагностическая карта `thread id → scope id`;
* `Scope` хранит регистрации в собственном словаре (композиция вместо
  наследования `Dictionary`) и отдаёт его через порт `IRawScope.Raw`, поэтому
  `App.Scopes.DependencyResolver` по-прежнему видит parent lookup, а чужие
  реализации `IScope` не требуют приведения к `Scope`;
* `InSeparateScopeCommand` выполняет команду в нужном scope и восстанавливает
  предыдущий scope в `finally`.

---

## 4. Важный нюанс с ThreadLocal

`App.Scopes` хранит текущий scope в `ThreadLocal`. На новом потоке
`IoC.Scope.Current` возвращает внутренний root-словарь преподавателя, а не наш
`Scope`-адаптер. `GameScopes.Current` распознаёт этот случай и явно ставит наш
root для текущего потока. `GameIoC.Resolve` и `GameIoC.Register` делают то же
самое перед работой, поэтому root-регистрации доступны на любом потоке без
ручного `CurrentSet`. Это сохраняет поведение thread-local и не ломает
регистрации.

---

## 5. Почему не используем `App.ICommand` в движке

`GameEngine.Abstractions.ICommand` — свой контракт с той же сигнатурой. Это
позволяет:

* не тащить `core.dll` в слой абстракций;
* тестировать команды без IoC;
* при этом резолвить команды через `App.Ioc`, потому что `Resolve<T>` просто
  приводит результат к `T`.

Инфраструктурные команды самого IoC (`IoC.Register`, `IoC.Scope.Current.Set`)
резолвятся как `App.ICommand` внутри `GameEngine.IoC`.
