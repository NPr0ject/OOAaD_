# Система веток и история коммитов

Документ описывает, как работа по движку `AdaptiveGame` раскладывается на
ветки и коммиты в репозитории прошлого семестра
(`origin = https://github.com/NPr0ject/OOAaD_`), и почему выбран именно такой
порядок. Пошаговая инструкция по публикации и pull request'ам —
в [pull-requests.md](pull-requests.md).

## 1. Модель веток

```text
main (архив прошлого семестра, не изменяется)
└── adaptive/develop                 интеграционная ветка, наполняется PR-ами
    ├── stage/00-foundation          контракты и требования
    ├── stage/01-ioc-scopes          IoC преподавателя: scopes, thread-local
    ├── stage/02-adapters            DispatchProxy-адаптеры, стратегии свойств
    ├── stage/03-commands            общие команды + библиотека политик
    ├── stage/04-dsl                 lexer/parser/validator/runtime для .game
    ├── stage/05-runtime             Builder, очередь, тики, правила, метрики
    ├── stage/06-serialization       snapshot/delta, холодная и горячая миграция
    ├── stage/07-apps                Demo и HTTP-хост, примеры игр
    ├── stage/08-acceptance          приёмочные и архитектурные тесты
    └── stage/09-final               SOLID-анализатор, tools, CI, документация
```

Правила:

* `stage/NN-*` — **кумулятивные** ветки: `stage/03` содержит всё из `stage/00`,
  `stage/01`, `stage/02` и своё. Это делает diff каждого pull request'а
  маленьким и осмысленным.
* Вершина каждой ветки **собирается** (`dotnet build`) и проходит тесты: скрипт
  `tools/publish-history.ps1 -Verify` проверяет это для каждого этапа.
* `main` не изменяется ни одним этапом. `adaptive/develop` наполняется только
  через pull request'ы, в порядке номеров.
* Теги ставятся на значимые вершины: `v0.1-contracts`, `v0.2-ioc`, `v0.3-dsl`,
  `v0.5-runtime`, `v1.0-must`, `v1.1-solid`.

## 2. Почему такой порядок этапов

Порядок выбран так, чтобы **каждая вершина собиралась** — это проверяемое
свойство истории, а не украшение.

| Этап | Почему здесь | Что появляется впервые |
|---|---|---|
| 00 | требования и контракты фиксируются раньше реализации | `AGENTS.md`, `docs/TZ.md`, `.editorconfig`, `GameEngine.Abstractions` |
| 01 | без scope и thread-local нельзя проверить `Resolve<ICommand>("Movement", obj)` | `lib/core.dll`, `lib/scopes.dll`, `GameEngine.IoC` |
| 02 | адаптеры нужны, чтобы команды работали со свойствами, а не со словарями | `GameEngine.Adapters` |
| 03 | команды вводятся до runtime: macro-композицию можно проверить отдельно | `GameEngine.Commands`, `GameEngine.Policies.SpaceArena` |
| 04 | DSL даёт внешнее описание игры, но ещё не исполняет её | `GameEngine.Dsl` |
| 05 | Builder собирает `InitializeGameCommand`; здесь же появляется проект интеграции | `GameEngine.Runtime`, `GameEngine.Hosting` |
| 06 | сериализовать можно только стабильную модель состояния | `GameEngine.Serialization` |
| 07 | приложения идут после библиотек: они показывают движок в работе | `GameEngine.Demo`, `GameEngine.Http`, `games/*.game` |
| 08 | приёмочные тесты требуют всех проектов, включая Demo и Http | `GameEngine.Tests`, `GameEngine.ArchTests` |
| 09 | инструменты контроля SOLID и финальная документация | `GameEngine.Analyzers`, `GameEngine.Analyzers.Tests`, `tools/`, CI |

Важное следствие: тестовый проект целиком попадает на этап 08. Если бы тесты
добавлялись вперемешку с библиотеками, промежуточные этапы не собирались бы —
`GameEngine.Tests` ссылается на все проекты движка.

## 3. Коммиты

Сообщения оформлены в Conventional Commits; каждый коммит — одна
ответственность.

| # | Этап | Сообщение коммита |
|---|---|---|
| C01 | 00 | `chore(repo): add AdaptiveGame workspace and requirements` |
| C02 | 00 | `feat(abstractions): define world, item, command and definition contracts` |
| C03 | 01 | `chore(deps): add professor IoC assemblies` |
| C04 | 01 | `feat(ioc): adapt professor core/scopes with scopes and thread-local context` |
| C05 | 02 | `feat(adapters): generate DispatchProxy adapters with property strategies` |
| C06 | 03 | `feat(commands): add generic event-storming commands and macro composition` |
| C07 | 03 | `feat(policies): keep SpaceArena vocabulary in a separate policy library` |
| C08 | 04 | `feat(dsl): add lexer, parser, validator and runtime for .game files` |
| C09 | 05 | `feat(runtime): add builder, bounded queue, tick loop, rules and metrics` |
| C10 | 05 | `feat(hosting): integrate DSL with the runtime without a core dependency` |
| C11 | 06 | `feat(serialization): add snapshots, deltas and cold/hot migration` |
| C12 | 07 | `feat(demo): run starships, tanks and chess in isolated scopes` |
| C13 | 07 | `feat(http): expose a minimal Kestrel host over GameHost` |
| C14 | 08 | `test(acceptance): cover FR-01..FR-19, concurrency, migration and architecture` |
| C15 | 09 | `build(analyzers): enforce SOLID rules at compile time` |
| C16 | 09 | `chore(tools): add verification gate, CI workflow and publication scripts` |
| C17 | 09 | `docs: align requirements, SOLID review, refactoring plan and git strategy` |
| C18 | 09 | `test: final build, full test suite and SOLID review follow-up` |

## 4. Как история воспроизводится

Историю формирует скрипт [`../tools/publish-history.ps1`](../tools/publish-history.ps1).
Он копирует готовое дерево `AdaptiveGame` в отдельный git-worktree клона,
раскладывает его по этапам и на каждом этапе **пересобирает `GameEngine.sln`
из фактически присутствующих проектов**, чтобы вершина этапа собиралась.

```powershell
pwsh -File AdaptiveGame\tools\publish-history.ps1 -Verify   # разложить и проверить
pwsh -File AdaptiveGame\tools\publish-history.ps1 -Push     # отправить ветки в origin
```

Worktree создаётся отдельно от рабочей копии клона:

```powershell
git -C "C:\stud\5 sem\OOAIP\repo_last_semester" worktree add `
    "C:\stud\5 sem\OOAIP\_publish" -b adaptive/develop main
```

Так рабочая копия `repo_last_semester` и её `main` остаются нетронутыми.

## 5. Ограничения

* История в старом репозитории не переписывает `main`.
* `lib/core.dll` и `lib/scopes.dll` — внешняя зависимость преподавателя. Они
  коммитятся в репозиторий (`chore(deps): add professor IoC assemblies`), иначе
  проект не собирается из чистого клона.
* `bin/`, `obj/`, `TestResults/`, `.vs/`, `*.user`, `*.suo` не коммитятся.
* Если преподавателю нужен только движок, ту же схему можно применить к
  `AdaptiveGame/` как к корню отдельного репозитория: раскладка по этапам не
  зависит от того, где лежит дерево.
