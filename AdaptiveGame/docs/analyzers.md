# Анализаторы архитектурных правил AdaptiveGame

Компиляторный плагин (Roslyn `DiagnosticAnalyzer`) ловит нарушения SOLID и
архитектурных правил предмета прямо в IDE и на `dotnet build`, не дожидаясь
arch-тестов.

Все четыре правила (`GE0001`…`GE0004`) настроены в `.editorconfig` как
**ошибки компиляции** (`severity = error`), поэтому нарушение ломает сборку, а
не проходит «совещательно». Дополнительно `tools\verify.ps1` падает, если в
выводе сборки есть предупреждения или диагностики `GE****` (обойти можно ключом
`-AllowWarnings`); CI-шаг «SOLID gate» ищет в выводе `GE\d{4}` и падает.

* Проект анализатора: `AdaptiveGame/src/GameEngine.Analyzers/GameEngine.Analyzers.csproj`
  (`netstandard2.0`, `Microsoft.CodeAnalysis.CSharp` 4.8.0, `IsRoslynComponent`).
* Тесты: `AdaptiveGame/tests/GameEngine.Analyzers.Tests/GameEngine.Analyzers.Tests.csproj`
  (запускают анализаторы на компиляции в памяти, без пакетов `Analyzer.Testing`).

## Таблица правил

| ID | Что ловит | Severity | Категория | Область действия |
|---|---|---|---|---|
| GE0001 | Конкретный игровой тип в ядре: `x is Ship`, `x as Ship`, `(Ship)x`, `typeof(Ship)`, `x.GetType() == typeof(Ship)`, patterns (`is Ship s`, `is not Ship`, `case Ship:`) | Error | GameEngine.SOLID | namespace начинается с `GameEngine.Abstractions`, `GameEngine.Commands`, `GameEngine.Runtime`, `GameEngine.Adapters`, `GameEngine.IoC`, `GameEngine.Dsl`, `GameEngine.Serialization` |
| GE0002 | `using GameEngine.Dsl...` (`using`, `using static`, alias) в проектах, которым запрещено зависеть от DSL | Error | GameEngine.SOLID | `GameEngine.Abstractions`, `GameEngine.Commands`, `GameEngine.Runtime`, `GameEngine.Adapters`, `GameEngine.IoC` |
| GE0003 | Инструкция `for` в коде движка (нужны LINQ/`foreach`; `while` разрешён) | Error | GameEngine.SOLID | весь `GameEngine.*`, кроме тестов |
| GE0004 | Статическое обращение к `GameEngine.IoC.GameIoC` из команд | Error | GameEngine.SOLID | `GameEngine.Commands.*` |

Список запрещённых имён типов GE0001 по умолчанию: `Ship`, `Starship`, `Tank`,
`Knight`, `Meteor`, `FuelTruck`, `Projectile`, `ChessPiece`.

Тестовые namespace'ы (сегмент `Tests`/`Test`) исключены из **всех** правил.

## Примеры

### GE0001

Плохо (`GameEngine.Runtime`):

```csharp
if (obj is Ship) { ... }
var tank = obj as Tank;
var knight = (Knight)obj;
if (obj.GetType() == typeof(Meteor)) { ... }
```

Хорошо:

```csharp
if (obj is IMovingObject moving) { ... }   // порт из GameEngine.Abstractions
var adapter = _adapterFactory.Create<IMovingObject>(obj);
```

В policy-библиотеке (`GameEngine.Policies.SpaceArena`) и в `GameEngine.Demo`
правило не действует: конкретная игра живёт именно там.

### GE0002

Плохо (`GameEngine.Runtime`):

```csharp
using GameEngine.Dsl;                       // GE0002
```

Хорошо — вынести интеграцию в отдельный hosting-проект:

```csharp
// GameEngine.Dsl.Hosting: ссылается и на Runtime, и на Dsl
namespace GameEngine.Dsl.Hosting;
```

### GE0003

Плохо:

```csharp
for (var index = 0; index < items.Count; index++) { total += items[index]; }
```

Хорошо:

```csharp
foreach (var item in items) { total += item; }
var total = items.Sum(item => item.Value);
```

### GE0004

Плохо (`GameEngine.Commands`):

```csharp
var command = GameIoC.Resolve<ICommand>("Movement", obj);   // GE0004
```

Хорошо — зависимость приходит через контекст команды:

```csharp
public IntentMoveForwardCommand(GameCommandContext context)
    => _resolver = context.Resolver;                        // ICommandResolver
```

## Отключение и настройка через `.editorconfig`

```ini
[*.cs]
# severity: none | silent | suggestion | warning | error
# фактические настройки проекта: нарушение должно ломать сборку
dotnet_diagnostic.GE0001.severity = error
dotnet_diagnostic.GE0002.severity = error
dotnet_diagnostic.GE0003.severity = error
dotnet_diagnostic.GE0004.severity = error

# GE0001: свой список запрещённых имён типов (переопределяет список по умолчанию)
gameengine_banned_game_types = Ship, Tank, ChessPiece
```

Локально правило снимается `#pragma warning disable GE0001`.

## Подключение анализатора к проекту

Обычная ссылка на проект анализатора (ядро не получает зависимость в рантайме):

```xml
<ItemGroup>
  <ProjectReference Include="..\GameEngine.Analyzers\GameEngine.Analyzers.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
</ItemGroup>
```

Если анализатор нужен всем проектам сразу, ту же ссылку можно положить в
`AdaptiveGame/Directory.Build.props`. Проект анализатора **не** добавлен в
`GameEngine.sln` — это делает ведущий агент.

## Сборка и тесты

```powershell
dotnet build AdaptiveGame\src\GameEngine.Analyzers\GameEngine.Analyzers.csproj
dotnet test  AdaptiveGame\tests\GameEngine.Analyzers.Tests\GameEngine.Analyzers.Tests.csproj
```

Тесты запускают анализаторы на компиляции в памяти:
`CSharpCompilation` → `compilation.WithAnalyzers(...).GetAnalyzerDiagnosticsAsync()`
и проверяют `Id` диагностики. На каждое правило есть срабатывающий и молчащий
сценарий.

## Ограничения

* GE0001/GE0002 — синтаксические правила: имена типов и namespace'ов
  сравниваются по тексту, поэтому работают даже на коде, который не компилируется
  (например, когда policy-библиотека не подключена).
* GE0002 не заменяет проверку ссылок на проект: `using` может быть скрыт за
  `global using` в другом файле или за типом из DSL, использованным без `using`
  (полное имя). Полная проверка `ProjectReference` остаётся в arch-тестах.
* Анализатор не поставляет `CodeFixProvider`: автоматическая замена `for` на
  LINQ/`foreach` неоднозначна и делается вручную.
