# Правила workspace

## AdaptiveGame

Новый движок живёт в `AdaptiveGame/`. Это не игра, а адаптивный движок:
конкретные правила должны приходить из DSL и policy-библиотек, а не быть
зашитыми в ядро.

Перед работой прочитай:

* `AdaptiveGame/docs/TZ.md` — требования и границы;
* `AdaptiveGame/docs/dsl.md` — язык описания игры;
* `AdaptiveGame/docs/abstractions.md` — карта абстракций;
* `AdaptiveGame/docs/ai-agents.md` — как делить работу между AI-агентами.

## Жёсткие ограничения

* Не писать свой IoC-контейнер вместо IoC преподавателя. Пока его нет — не
  изобретать API, а работать над независимыми частями.
* Не тащить конкретную игру (`Ship`, `Tank`, шахматы) в ядро движка.
* Не добавлять runtime-агентов внутрь игры. AI-агенты — только инструмент
  разработки.
* `SpaceArena/` и `repo_last_semester/` — архив/референс. Не менять их без
  явного запроса.
* Не сериализовать делегаты и живые сервисы. Сериализуются данные и
  command-описания.
* Один агент — одна зона ответственности. Не редактировать чужие файлы без
  явного согласования.

## Проверки

Для .NET-проектов использовать:

```powershell
dotnet build AdaptiveGame\GameEngine.sln
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj
dotnet test AdaptiveGame\tests\GameEngine.ArchTests\GameEngine.ArchTests.csproj
dotnet test AdaptiveGame\tests\GameEngine.Analyzers.Tests\GameEngine.Analyzers.Tests.csproj
```

Единый шлюз (сборка, все тесты, demo, HTTP smoke):

```powershell
pwsh -File AdaptiveGame\tools\verify.ps1
```

Если тесты не запускались, это нужно явно указать в ответе.

## Автоматический контроль SOLID

Соблюдение принципов проверяется без человека, на трёх уровнях:

* **компилятор** — `src\GameEngine.Analyzers`, правила `GE0001`…`GE0004`
  (конкретный игровой тип в ядре, `using GameEngine.Dsl` в ядре, цикл `for`,
  статический `GameIoC` в командах). Подключается ко всем проектам `src/**`
  через `src\Directory.Build.props` как зависимость времени сборки;
  в `.editorconfig` правила `GE0001`…`GE0004` переведены в severity `error`,
  поэтому нарушение ломает сборку; `tools\verify.ps1` падает, если в выводе
  сборки есть предупреждения или диагностики `GE****` (есть ключ
  `-AllowWarnings`), а CI-шаг «SOLID gate» ищет `GE\d{4}` и падает;
* **архитектурные тесты** — `tests\GameEngine.ArchTests`: чистота ядра от
  игровой лексики, направление зависимостей между проектами, отсутствие
  делегатов в snapshot-модели, лимиты размеров интерфейсов (ISP), запрет `for`,
  отсутствие собственного IoC-контейнера;
* **шлюз** — `tools\verify.ps1`, а также CI-workflow
  `tools\github-workflows\adaptive-game-ci.yml`.

Правила для нового кода: не использовать цикл `for` (только LINQ/`foreach`/`while`);
не добавлять игровую лексику в `src\GameEngine.{Abstractions,Commands,Runtime,Adapters,IoC,Dsl,Serialization}`;
не ссылаться из ядра на `GameEngine.Dsl`; в командах не обращаться к статическому `GameIoC`.

## Публикация

Система веток, история коммитов и pull request'ы — `AdaptiveGame\docs\git-strategy.md`
и `AdaptiveGame\docs\pull-requests.md`. Раскладка готового дерева по этапам:

```powershell
pwsh -File AdaptiveGame\tools\publish-history.ps1 -Verify
```

`main` в клоне прошлого семестра — архив, его не изменяем.
