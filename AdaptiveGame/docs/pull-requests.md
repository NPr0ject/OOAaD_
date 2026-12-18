# Публикация на GitHub: ветки, этапы, pull request'ы

Документ описывает, **как именно** работа по движку попадает в репозиторий
`https://github.com/NPr0ject/OOAaD_` (клон прошлого семестра) и как из неё
получается история из десяти pull request'ов.

## 1. Что куда кладём

Клон прошлого семестра содержит старую игру:

```text
OOAaD_/                      (ветка main — архив, не меняется)
├── GameServer/              старая игра: остаётся как референс
├── GameServer.Tests/
├── .github/
└── AdaptiveGame/            ← сюда приезжает новый движок (10 этапов)
```

Старое дерево и ветка `main` не изменяются: `GameServer/` остаётся архивом, по
нему можно показывать «как было». Новый движок самодостаточен: всё, что ему
нужно, лежит внутри `AdaptiveGame/` (включая `AGENTS.md`, `.editorconfig`,
`tools/` и документацию).

## 2. Модель веток

```text
main (архив прошлого семестра, не трогаем)
└── adaptive/develop                 интеграционная ветка (начинается от main)
    ├── stage/00-foundation          контракты, требования, документация
    ├── stage/01-ioc-scopes          IoC преподавателя: scopes, thread-local
    ├── stage/02-adapters            DispatchProxy-адаптеры и стратегии свойств
    ├── stage/03-commands            общие команды + библиотека политик SpaceArena
    ├── stage/04-dsl                 lexer/parser/validator/runtime для .game
    ├── stage/05-runtime             Builder, очередь, тики, правила, метрики
    ├── stage/06-serialization       snapshot/delta, холодная и горячая миграция
    ├── stage/07-apps                Demo и HTTP-хост, примеры игр
    ├── stage/08-acceptance          приёмочные и архитектурные тесты
    └── stage/09-final               SOLID-анализатор, tools, CI, финальные доки
```

Правила:

* ветки `stage/NN-*` **кумулятивные**: в `stage/03` уже лежат этапы 00–02;
* каждая вершина `stage/NN-*` собирается (`dotnet build`) и проходит тесты;
* `main` не изменяется ни одним этапом;
* `adaptive/develop` наливаётся **только** через pull request'ы, по порядку.

## 3. Десять pull request'ов

Порядок слияния обязателен: каждый следующий этап содержит предыдущие, поэтому
PR-ы сливаются строго по возрастанию номера. Каждый PR идёт в
`adaptive/develop` из соответствующей `stage/NN-*`.

| # | Источник → цель | Заголовок PR | Что смотреть ревьюеру |
|---|---|---|---|
| 1 | `stage/00-foundation` → `adaptive/develop` | `AdaptiveGame: контракты движка и требования (этап 0)` | `docs/TZ.md`, `GameEngine.Abstractions` — нет ли утечки конкретной игры в контракты |
| 2 | `stage/01-ioc-scopes` → `adaptive/develop` | `AdaptiveGame: IoC-фасад над контейнером преподавателя (этап 1)` | `GameEngine.IoC`: scope-цепочка, `ThreadLocal`, `InSeparateScopeCommand`; отсутствие своего контейнера |
| 3 | `stage/02-adapters` → `adaptive/develop` | `AdaptiveGame: генерация адаптеров и стратегии свойств (этап 2)` | `GameEngine.Adapters`: `DispatchProxy`, auto/custom стратегии, ключ `<Контракт>.<Свойство>` |
| 4 | `stage/03-commands` → `adaptive/develop` | `AdaptiveGame: общие команды и библиотека политик SpaceArena (этап 3)` | в `GameEngine.Commands` нет слов `Ship`/`Meteor`/`FuelTruck`; игровая лексика — в `GameEngine.Policies.SpaceArena` |
| 5 | `stage/04-dsl` → `adaptive/develop` | `AdaptiveGame: DSL описания игры (этап 4)` | `check`, `if`, `spawn`, `destroy`, `return`, откат, позиции ошибок |
| 6 | `stage/05-runtime` → `adaptive/develop` | `AdaptiveGame: Builder, очередь, тики и правила (этап 5)` | `InitializeGameCommand : MacroCommand`, ограниченная очередь, идемпотентность, порядок «команда → правила → tick» |
| 7 | `stage/06-serialization` → `adaptive/develop` | `AdaptiveGame: snapshot, delta и миграция (этап 6)` | в JSON нет делегатов и живых сервисов; hash `GameDefinition`; gap/duplicate дельт |
| 8 | `stage/07-apps` → `adaptive/develop` | `AdaptiveGame: Demo и HTTP-хост (этап 7)` | две игры в разных scope на одном ключе `Movement`; `games/*.game` |
| 9 | `stage/08-acceptance` → `adaptive/develop` | `AdaptiveGame: приёмочные и архитектурные тесты (этап 8)` | AC-01…AC-11, конкурентность, миграция, тесты архитектуры |
| 10 | `stage/09-final` → `adaptive/develop` | `AdaptiveGame: SOLID-анализатор, tools, CI и документация (этап 9)` | правила GE0001…GE0004, `tools/verify.ps1`, CI-workflow, `docs/LAB-REPORT.md`, `docs/reviewer-report.md` |

Шаблон описания PR (для каждого — одинаковый каркас):

```markdown
## Что сделано
<2–4 пункта по этапу>

## Как проверено
- dotnet build AdaptiveGame/GameEngine.sln — 0 warnings, 0 errors
- dotnet test <проект> — <N>/<N> passed

## Требования ТЗ
FR-xx, NFR-yy (см. AdaptiveGame/docs/traceability.md)

## Ссылки
- AdaptiveGame/docs/refactoring-plan.md
- AdaptiveGame/docs/solid-review.md
```

## 4. Как это собирается и публикуется

Историю коммитов формирует скрипт
[`../tools/publish-history.ps1`](../tools/publish-history.ps1). Он копирует
готовое дерево `AdaptiveGame` в отдельный git-worktree клона и раскладывает его
по этапам; вершина каждого этапа пересобирается (`-Verify`).

```powershell
# 1. Проверить, что рабочее дерево зелёное
pwsh -File AdaptiveGame\tools\verify.ps1

# 2. Разложить историю и проверить вершину каждого этапа
pwsh -File AdaptiveGame\tools\publish-history.ps1 -Verify

# 3. Опубликовать ветки (нужен доступ к origin по SSH)
pwsh -File AdaptiveGame\tools\publish-history.ps1 -Push
```

После `-Push` в GitHub появятся `adaptive/develop` (пока на уровне `main`) и
десять веток `stage/*`. Дальше для каждой ветки GitHub предложит
«Compare & pull request» — сравнение именно с `adaptive/develop`.

Порядок слияния:

```powershell
# локальная проверка того, что слияния не конфликтуют (в worktree _publish)
git checkout adaptive/develop
git merge --no-ff stage/00-foundation -m "Merge pull request #1 from NPr0ject/stage/00-foundation"
git merge --no-ff stage/01-ioc-scopes  -m "Merge pull request #2 from NPr0ject/stage/01-ioc-scopes"
# … и так до stage/09-final
```

После слияния всех десяти PR-ов дерево `adaptive/develop` совпадает с
`stage/09-final`.

## 5. Что дальше (после PR-ов)

* **Тег релиза.** На `adaptive/develop` после десятого слияния:
  `git tag -a v1.1-solid -m "AdaptiveGame: полный движок и SOLID-контроль"` и
  `git push origin v1.1-solid`.
* **Отдельный репозиторий (опционально).** Если преподавателю нужен только
  движок, ту же раскладку можно применить к `AdaptiveGame/` как к корню нового
  репозитория: `publish-history.ps1` копирует дерево зеркально, поэтому
  достаточно запустить его с другим worktree и убрать префикс `AdaptiveGame/`.
* **Слияние в `main` (решение владельца репозитория).** По умолчанию `main`
  остаётся архивом прошлого семестра. Если нужно, чтобы на главной странице
  репозитория был виден новый движок, открывается одиннадцатый PR
  `adaptive/develop` → `main` с описанием «AdaptiveGame завершён; старая игра
  остаётся в `GameServer/` как референс». Это единственный PR, который трогает
  `main`, и его стоит делать последним.

## 6. Что в репозиторий не попадает

`bin/`, `obj/`, `TestResults/`, `.vs/`, `*.user`, `*.suo` — исключены в
`AdaptiveGame/.gitignore`. Внешние зависимости преподавателя
`lib/core.dll`, `lib/scopes.dll` **попадают** в репозиторий: без них движок не
собирается, а заменить их нечем.
