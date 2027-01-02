# Объектно-ориентированный анализ и проектирование

**Студенты группы МО-241:**

- Жуков Павел Алексеевич
- Иванов Марк Игоревич

## Состав репозитория

| Каталог | Что это |
| --- | --- |
| `AdaptiveGame/` | Адаптивный игровой движок: поведение игры описывается DSL-файлом (`games/*.game`) и policy-библиотеками, а не правкой ядра. 17 проектов: 14 в `src/` (`Abstractions`, `IoC`, `Adapters`, `Commands`, `Policies.*`, `Dsl`, `Runtime`, `Hosting`, `Serialization`, `Server`, `Http`, `Demo`, `Analyzers`) + 3 тестовых |
| `GameServer/`, `GameServer.Tests/` | Серверная часть прошлого семестра (IoC, команды, стратегии) — сохраняется как референс |

## Как собрать и проверить

```powershell
dotnet build AdaptiveGame\GameEngine.sln
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj
dotnet test AdaptiveGame\tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj
dotnet test AdaptiveGame\tests\GameEngine.Analyzers.Tests\GameEngine.Analyzers.Tests.csproj
```

Единый шлюз (сборка, все тесты, demo по всем `games/*.game`, HTTP smoke) —
PowerShell 7:

```powershell
pwsh -File AdaptiveGame\tools\verify.ps1 -Configuration Release
```

Замер ветвлений (`if`, `?:`, `switch`, включая `else if`) по `AdaptiveGame/src`
через Roslyn:

```powershell
pwsh -File AdaptiveGame\tools\count-branches.ps1
```

CI: `.github/workflows/ci.yml` (GameServer, покрытие ≥ 90%) и
`.github/workflows/adaptive-game-ci.yml` (движок: сборка, SOLID-гейт
GE0001–GE0004, тесты, demo smoke, замер ветвлений).

## Документация движка

- `AdaptiveGame/docs/TZ.md` — требования и границы;
- `AdaptiveGame/docs/dsl.md` — язык описания игры;
- `AdaptiveGame/docs/abstractions.md` — карта абстракций;
- `AdaptiveGame/docs/ioc.md`, `docs/serialization.md`, `docs/analyzers.md`;
- `AdaptiveGame/docs/solid-review.md`, `docs/refactoring-plan.md` — ревью и план рефакторинга;
- `AdaptiveGame/docs/traceability.md` — трассировка требований → код → тесты;
- `AdaptiveGame/docs/git-strategy.md`, `docs/pull-requests.md` — ветки и история PR;
- `AdaptiveGame/docs/onboarding.md`, `AGENTS.md` — как подключиться к работе.

## История работы

Задачи шли отдельными ветками `stage/**` (этапы движка) и `work/p*-*`
(функциональные задачи) через pull request'ы — см. закрытые PR репозитория.


