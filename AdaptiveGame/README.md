# AdaptiveGame

Новый проект по дисциплине ООАиП. Это **не игра**, а адаптивный игровой движок:
правила конкретной игры приходят из внешнего файла, а код движка не переписывается
под каждый новый набор объектов, команд и перемещений.

Старый `SpaceArena` заархивирован:

```text
C:\stud\5 sem\OOAIP\_archive\SpaceArena_20261106.zip
```

## Документы

* [docs/TZ.md](docs/TZ.md) — основное техническое задание.
* [docs/dsl.md](docs/dsl.md) — язык описания игры, грамматика и примеры.
* [docs/implementation-plan.md](docs/implementation-plan.md) — план Builder → MacroCommand
  и каталог всех команд.
* [docs/ioc.md](docs/ioc.md) — API IoC преподавателя и схема интеграции.
* [docs/serialization.md](docs/serialization.md) — snapshot, delta, cold/hot
  migration и ограничения восстановления.
* [docs/repo-reuse.md](docs/repo-reuse.md) — что можно взять из `repo_last_semester`,
  а что придётся переделать.
* [docs/abstractions.md](docs/abstractions.md) — карта абстракций и Mermaid-схемы.
* [docs/abstractions.canvas](docs/abstractions.canvas) — то же в Obsidian Canvas.
* [docs/ai-agents.md](docs/ai-agents.md) — AI-агенты разработки, схемы работы и
  оценка расхода токенов.
* [docs/git-strategy.md](docs/git-strategy.md) — история коммитов и система
  веток для клонированного репозитория.
* [docs/solid-review.md](docs/solid-review.md) — SOLID-ревью, риски и
  приоритетный план исправлений, статус после рефакторинга.
* [docs/refactoring-plan.md](docs/refactoring-plan.md) — план рефакторинга и
  статус выполнения шагов.
* [docs/traceability.md](docs/traceability.md) — трассировка требований ТЗ на
  тесты, числа и пробелы покрытия.
* [docs/analyzers.md](docs/analyzers.md) — SOLID-анализатор GE0001–GE0004:
  правила, severity (`error` — нарушение ломает сборку) и примеры срабатывания.
* [docs/onboarding.md](docs/onboarding.md) — онбординг: как поднять решение,
  структура репозитория и типовые задачи.
* [docs/pull-requests.md](docs/pull-requests.md) — правила подготовки и ревью
  pull request'ов.
* [docs/LAB-REPORT.md](docs/LAB-REPORT.md) — итоговый отчёт по лабораторной:
  прогоны, метрики, схема зависимостей и ограничения.
* [docs/reviewer-report.md](docs/reviewer-report.md) — отчёт независимого
  ревьюера: что проверено «на прочность» мутациями, какие слабые места найдены и
  что осталось незакрытым. Полезно прочитать до защиты.
* [../AGENTS.md](../AGENTS.md) — общие правила workspace для всех агентов.

## Главная идея

```text
game.game  ──►  DSL-компилятор  ──►  GameDefinition
                                      │
                                      ├─ объекты и команды
                                      ├─ правила и стратегии
                                      └─ регистрации в scope
                                                │
IoC.Resolve<ICommand>("Movement", obj) ◄────────┘
```

Один и тот же вызов `IoC.Resolve<ICommand>("Movement", obj)` должен работать и для
корабля, и для танка, и для шахматного коня. Конкретная реализация выбирается из
текущего scope, а не из `if (obj is Ship)`.

## Текущий статус

Реализован первый рабочий вертикальный срез движка:

* solution `AdaptiveGame/GameEngine.sln` и 17 проектов: 14 в `src/` и 3 в
  `tests/`;
* `GameEngine.Abstractions`: `ICommand`, `IGameItem`, `GameItem`, `GameWorld`,
  `PropertyKey`, `IScope`, порт `IRawScope`, `CommandEnvelope`, `GameDefinition`,
  порты объектов;
* `GameEngine.IoC`: фасад над `core.dll`/`scopes.dll`, `Scope` (композиция
  собственного словаря регистраций, без наследования `Dictionary`), `GameScopes`,
  `InSeparateScopeCommand`;
* `GameEngine.Adapters`: `DispatchProxy`-адаптеры, `AdapterPropertyDispatcher` и
  `AdapterMethodDispatcher` (кэш `MethodInfo`), auto/custom property strategies,
  ключи `FullName.Property`, наследование контрактов;
* `GameEngine.Commands`: только обобщённые команды ядра — `SpawnObjectCommand`,
  `DestroyObjectCommand`, `CreateObjectCommand`, `MoveCommand`, `ShootCommand`,
  `TurnCommand`, macro-композиции и команды жизненного цикла;
* `GameEngine.Policies.SpaceArena`: игровая лексика `SpaceArena` —
  `SpawnShipCommand`, `SpawnMeteorCommand`, `CallFuelTruckCommand`,
  `DestroyShipCommand` и матчмейкинг;
* `GameEngine.Runtime`: `GameBuilder`, `GameSession`, ограниченная `CommandQueue`
  с idempotency key и окном дедупликации `MaxSize * 4`, канонический `CanonicalJson`,
  `TickCommand`, `RuleEngine`/`IGameRule`, opt-in декоратор
  `WorldTransactionCommand`, метрики и реестр активных игр;
* `GameEngine.Dsl`: lexer/parser/validator/compiler и runtime-исполнение
  `check`, выражений, присваиваний, `if/else`, вложенных команд, `initial`
  объектов и `DslCompiler.CompileFile(...)`; ссылки на `GameEngine.Dsl` из
  `GameEngine.Runtime` больше нет;
* `GameEngine.Hosting`: extension `WithCompiledGame` — связка Runtime и Dsl;
* `GameEngine.Serialization`: JSON snapshot с RNG, delta, cold/hot migration,
  `HotMigrationReplica` с обнаружением gap/duplicate, `GameHost` для
  Pause/Snapshot/Stop/Start/Resume;
* `GameEngine.Demo`: загрузка `.game`-файлов, два scope с одинаковым ключом
  `"Movement"` для корабля и танка;
* `GameEngine.Http`: минимальный Kestrel-хост с `/api/state`, `/api/commands`,
  `/api/tick`, `/api/pause`, `/api/resume`, `/api/snapshot`, `/api/stop`;
* `GameEngine.Analyzers`: SOLID-анализатор GE0001–GE0004, подключённый к
  проектам `src/` как analyzer (`OutputItemType="Analyzer"`) из
  `src/Directory.Build.props` — зависимость времени сборки, не runtime;
* `GameEngine.Tests` — 340 тестов, `GameEngine.ArchTests` — 29 тестов,
  `GameEngine.Analyzers.Tests` — 27 тестов, итого 396; `dotnet build` даёт
  0 warnings и 0 errors.

Builder собирает `InitializeGameCommand` — macro из регистраций capability,
создания объектов, `StartGameCommand` и `ShowStartCommand`.

После каждой команды `GameSession` применяет `IGameRule` из `WithRule(...)`,
и только затем увеличивает tick. Правило получает `GameRuleContext` с миром,
scope, адаптерами, событиями и выполненной командой; исключение правила
публикует `RuleFailed` и не увеличивает tick.

Семантика ошибки правила по умолчанию: команда уже применена, отката нет. Это явно
зафиксировано тестом-якорем `RuleEngineTests.Rule_failure_is_reported_and_does_not_increment_tick`.
Транзакционный режим включается явно через `GameBuilder.WithTransactionalRules()`
(свойство `GameSession.IsTransactionalRules`) и реализуется декоратором
`WorldTransactionCommand`, который снимает снимок мира и очередей и откатывает его
при исключении. Метрики, опубликованные события и внешние side effects не
откатываются.

DSL подключается к Builder через `WithCompiledGame(...)` из
`GameEngine.Hosting`: пример есть в `DslTests`, формат описан в
[docs/dsl.md](docs/dsl.md). Snapshot API находится в `GameSnapshotFactory`,
`GameSnapshotSerializer`, `GameSnapshotDeltaFactory`, `HotMigrationReplica` и
`GameMigrator`.

## Запуск

```powershell
dotnet build AdaptiveGame\GameEngine.sln
dotnet test AdaptiveGame\tests\GameEngine.Tests\GameEngine.Tests.csproj
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj
```

Demo без аргументов строит две игры в разных scope, вызывает одинаковый
`GameIoC.Resolve<ICommand>("Movement", obj)` и показывает разные результаты для
корабля и танка.

Загрузка файла игры:

```powershell
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj -- run --file AdaptiveGame\games\starships.game
```

Можно передать несколько файлов в одном процессе — каждый получит свой scope:

```powershell
dotnet run --project AdaptiveGame\src\GameEngine.Demo\GameEngine.Demo.csproj -- run --file AdaptiveGame\games\starships.game --file AdaptiveGame\games\tanks.game
```

Тот же бинарник принимает `games/tanks.game` и `games/chess.game`; DSL-компилятор
не привязан к конкретной игре.

### Изоляция правил двух матчей

Два файла задают один ключ `Movement`, одинаковые идентификаторы объектов
и разные правила расхода топлива. Каждый аргумент `--move=red` ставит по
одному действию в очередь каждого матча с общим для обоих матчей ID шага.
Запуск из корня репозитория

```powershell
dotnet run --project AdaptiveGame/src/GameEngine.Demo -c Release -- run --file AdaptiveGame/games/movement-paid.game --file AdaptiveGame/games/movement-free.game --move=red --move=red
```

| Матч | После первого шага | После второго шага |
|---|---|---|
| paid | Позиция (1, 0), топливо 0 | Отказ ActionRejected, позиция (1, 0), тик 1 |
| free | Позиция (1, 0), топливо 1 | Позиция (2, 0), топливо 1, тик 2 |

У каждого матча свой журнал. Объект `blue` в обоих мирах остаётся в (5, 0).
`MatchIsolationTests` проверяет оба порядка загрузки файлов и повторную
отправку первого ID после второго шага. Повтор отклоняется в каждой очереди.

### Вычисляемая скорость

Запустите один шаг для двух объектов без сохранённого свойства Velocity.

```powershell
dotnet run --project AdaptiveGame/src/GameEngine.Demo -c Release -- run --file AdaptiveGame/games/movement-heading.game --file AdaptiveGame/games/movement-tracks.game --move=red
```

Для `heading.v1` четверть оборота и скорость 4 дают позицию около (0, 4).
Малая ненулевая координата X получается при вычислении косинуса.
Для `tracks.v1` направление (2, 0) и скорость 3 дают (6, 0).
Каждый журнал содержит одно событие ObjectMoved. Оба случая используют
MoveForwardCommand с разными [контрактами адаптера](docs/dsl.md#действие-из-библиотеки-политик).

### Расширение движка добавлением кода

В [movement-maneuver.game](games/movement-maneuver.game) действие Movement
состоит из двух шагов вперёд, поворота на 90° и ещё одного шага.
Сравните со старым профилем на одном исполняемом файле.

```powershell
dotnet run --project AdaptiveGame/src/GameEngine.Demo -c Release -- run --file AdaptiveGame/games/movement-free.game --file AdaptiveGame/games/movement-maneuver.game --move=red
```

За один тик первый объект попадает в (1, 0), второй в (2, 1).
Отдельное действие ReverseMotion подключается только во втором файле через
политику reverse.v1. Тест ManeuverTests проверяет, что после разворота
скорость равна (0, −1), а координаты остаются (2, 1).

### Минимальный HTTP-хост

```powershell
dotnet run --project AdaptiveGame\src\GameEngine.Http\GameEngine.Http.csproj -- --file C:\stud\5 sem\OOAIP\AdaptiveGame\games\starships.game --urls http://127.0.0.1:5099
```

Основные endpoints: `GET /api/state`, `POST /api/commands`, `POST /api/tick`,
`POST /api/pause`, `POST /api/resume`, `GET /api/snapshot`, `POST /api/stop`.
`GameHttpRuntime` отделён от endpoint-маппинга и покрыт тестами без запуска
Kestrel.

### Стрельба и перезарядка в arena-fire.game

Из корня репозитория запустите сервер командой
`dotnet run --project AdaptiveGame/src/GameEngine.Http -c Release -- --server --file AdaptiveGame/games/arena-fire.game --urls http://127.0.0.1:5099`.
Отправляйте JSON через `POST /api/matches/arena-fire/commands`, например
`{"key":"Fire","objectId":"red","idempotencyKey":"first"}`.
По адресу из заголовка `Location` дождитесь результата каждого хода.

| Ключ запроса | Действие | Объект | Результат |
|---|---|---|---|
| first | Fire | red | Создан снаряд, остался один патрон. Следующий выстрел разрешён с тика 2 |
| early | Fire | red | Отказ на тике 1. Патрон сохранён |
| free | Pulse | blue | Бесплатный выстрел без свойства Ammo. Мир перешёл на тик 2 |
| last | Fire | red | Выстрел разрешён, патроны закончились |

В этом примере успешный ход продвигает часы игры на один тик. Ожидание
в реальном времени и отклонённая команда часы не продвигают. Действие
`ReverseCourse` позволяет игроку red изменить направление скорости между выстрелами.
Политики `shot.paid.v1` и `shot.free.v1` берут задержку из `ReloadTicks`
в описании типа. Срок готовности сохраняется у каждого объекта отдельно.
Снаряд появляется в позиции стрелка. Полёт, попадание и урон в этом профиле
пока не подключены.

### Серверный маршрут команд

Для локальной проверки запустите из корня репозитория два матча на одном сервере.
ID матча равен имени файла без расширения. Повтор ID прерывает запуск.
В режиме `--server` адреса из `--urls` и `Kestrel:Endpoints` должны быть
loopback-адресами. По умолчанию используется `http://localhost:5000`.
Для изменения адресов перезапустите сервер.

```powershell
dotnet run --project AdaptiveGame/src/GameEngine.Http -c Release -- --server --file AdaptiveGame/games/movement-heading.game --file AdaptiveGame/games/movement-tracks.game --urls http://127.0.0.1:5099
```

Во втором терминале отправьте одно действие с одинаковым ключом в оба матча.

```powershell
$root = 'http://127.0.0.1:5099'
$body = '{"key":"Movement","objectId":"red","idempotencyKey":"first"}'
foreach ($match in 'movement-heading','movement-tracks') {
    $url = "$root/api/matches/$match/commands"
    $receipt = Invoke-RestMethod -Uri $url -Method Post -ContentType application/json -Body $body
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 50
        $result = Invoke-RestMethod "$url/$($receipt.sequence)"
    } while ($result.status -eq 'Accepted' -and [DateTime]::UtcNow -lt $deadline)
    $result | ConvertTo-Json -Depth 5
}
```

HTTP 202 подтверждает постановку в очередь. Заголовок Location указывает на
результат по паре из ID матча и номера команды. Результат Applied содержит
тик 1, события ObjectMoved и TickCompleted и координаты около (0, 4) для
heading и (6, 0) для tracks. Повтор того же ключа в своём матче даёт HTTP 409
в пределах окна дедупликации. Отказ действия обозначен Rejected, ошибка
исполнения — Failed, завершение матча до исполнения — NotExecuted.

HTTP и сценарий обращаются к IMatchEndpoint. Только воркер GameServer
вызывает Tick. Маршруты одиночной демонстрации, включая /api/tick и
/api/restart, в этом режиме отсутствуют. MatchLifecycle закрывает приём
перед мягкой остановкой. Последние завершённые результаты хранятся в памяти
в пределах вместимости очереди каждого матча. Неизвестный или вытесненный
результат даёт HTTP 404. Ответ содержит снимок скалярных свойств целевого
объекта, углов и векторов. Режим предназначен для локальной проверки
без авторизации и долговременного хранения результатов.

### Именованные аргументы команды матча

При запуске с `--server --file AdaptiveGame/games/starships.game --file AdaptiveGame/games/tanks.game`
отправьте в `POST /api/matches/starships/commands` следующий JSON.

```json
{
  "key": "Movement",
  "objectId": "ship-1",
  "idempotencyKey": "move-1",
  "arguments": { "delta": { "x": 3, "y": 2 } }
}
```

Первый ход даёт позицию (3, 2) и остаток топлива 99. Для матча
`tanks` используйте `tank-1` и имя `cells` вместо `delta`.
С тем же вектором получится (7, 4). Без `arguments` работают прежние
запросы и значения по умолчанию, объявленные в DSL.

Целевой объект задаётся только полем `objectId`. Остальные параметры DSL
передаются по точным именам в любом порядке. Поддержаны конечные числа,
строки, логические значения и векторы с двумя числовыми координатами x и y.
Второй объект и углы как входные параметры пока не поддержаны.
Неизвестный параметр, пропуск обязательного значения или неверный тип
дают HTTP 400 до постановки в очередь. Исправленный запрос может использовать
тот же ключ. Проверки игрового состояния выполняются на воркере.

### Перезапуск матча внутри серверного процесса

После получения результата можно вызвать
`POST /api/matches/movement-heading/restart`. Успех возвращает HTTP 204,
неизвестный матч — 404. При непустой очереди, останове или неактивном матче
сервер возвращает 409. В этом случае принятые команды остаются у прежней сессии.

Сервер создаёт новую область IoC и фабрику адаптеров по исходному
скомпилированному профилю. Файл повторно не читается. При восстановлении
проверяется совместимость определения игры. Сохраняются состояние мира,
окно дедупликации и доступные результаты, включая номера отклонённых действий.
Например, после хода №1 и отказа №2 следующая команда с новым ключом получает
№3. Второй успешный ход профиля heading приводит в (0, 8) на тике 2.
История и последний выданный номер сохраняются в рамках процесса.
Перенос между процессами и восстановление после аварии здесь не предусмотрены.

### Локальный вход по аккаунту

Для отдельного запуска аккаунтов используйте режим `--accounts`.

```powershell
$db = Join-Path ([System.IO.Path]::GetTempPath()) 'adaptive-accounts.db'
dotnet run --project AdaptiveGame/src/GameEngine.Http -c Release -- --accounts --Accounts:DatabasePath $db --urls http://127.0.0.1:5099
```

`POST /api/accounts/register` и `POST /api/accounts/login` принимают JSON с
полями `email` и `password`. После входа передайте cookie в
`GET /api/accounts/me`. Ответ содержит ID аккаунта и адрес из SQLite.
Аккаунты сохраняются после перезапуска, после которого требуется новый вход.

CLI запускает локальную проверку с неподтверждённым адресом. Для сценария
с обязательным подтверждением составитель вызывает `AccountHttp.BuildAsync`
с реализацией `IAccountConfirmationMail` и отдельным файлом базы. Этот режим
отклоняет вход до подтверждения. Получатель передаёт `accountId` и `token`
из письма в `POST /api/accounts/confirm-email`, после чего входит обычным способом.
Интеграционный тест использует получателя в памяти. Ключи Identity действуют
только до перезапуска процесса. Если передача письма завершается ошибкой,
аккаунт остаётся неподтверждённым.

### Общий локальный сервер аккаунтов и матчей

```powershell
$db = Join-Path ([System.IO.Path]::GetTempPath()) 'adaptive-local-matches.db'
dotnet run --project AdaptiveGame/src/GameEngine.Http -c Release -- --accounts --server --file AdaptiveGame/games/movement-heading.game --Accounts:DatabasePath $db --urls http://127.0.0.1:5099
```

Для всех маршрутов `/api/matches` в общем режиме нужна cookie после входа.
Без неё отправка команды, получение результата и Restart возвращают HTTP 401.
Сохраняются ограничение loopback и описанный выше порядок подтверждения
адреса при подключении почтового порта. CLI по-прежнему работает без почты.
Отдельный `--server` сохраняет демонстрационный доступ без входа.

В общем режиме после входа отправьте `PUT /api/matchmaking/queue/me`
без тела. Ответ содержит номер заявки `ticket`. Сервер берёт ID игрока из
текущей сессии Identity. Повторный запрос возвращает тот же номер.
`DELETE /api/matchmaking/queue/me` отменяет свою заявку. При повторном входе
в очередь игрок получает новый номер.

После входа `GET /api/matchmaking/modes` возвращает `defaultMode` и список
`modes`. Для каждого файла сервер указывает имя режима `name` (имя файла без
расширения), профиль `profile` (название игры из DSL) и хэш определения
`rulesHash`. По умолчанию действует первый файл `--file`.

Например, при запуске с `--file AdaptiveGame/games/movement-heading.game`
и `--file AdaptiveGame/games/movement-tracks.game` выбрать второй режим можно
через `PUT /api/matchmaking/queue/me?mode=movement-tracks`. Неизвестное имя
даёт 400. Смена режима в очереди даёт 409, включая время ожидания согласия.
Сначала отмените заявку, затем подайте новую. Для подбора должны совпасть
и имя режима, и версия правил. Сервер сам определяет хэш и ID участника.

При подаче заявки сервер читает рейтинг по ID аккаунта через `IPlayerRatingReader`.
Пока источник не подключён или игрок новый, рейтинг равен 1000. Значение из
запроса клиента не используется. По умолчанию каждый игрок допускает разницу
до 100 очков включительно, каждые 30 секунд ожидания граница растёт на 50.
Пара создаётся, когда разница устраивает **обоих**. Например, для 1000 и 1150
нужно, чтобы оба прождали хотя бы 30 секунд. Повторный опрос приглашения
проверяет диапазон заново, повторно вставать в очередь не нужно.
Источник, политику и часы можно передать в `AccountHttp.BuildAsync` через
`MatchmakingOptions`. Начисление очков по итогам матча остаётся отдельной задачей.

Два вошедших игрока отправляют по одному `PUT /api/matchmaking/queue/me`.
Каждый запрашивает `GET /api/matchmaking/queue/me/invitation`. До подбора
ответ — 404. Приглашение содержит `lobbyId`, своё согласие `accepted` и общую
готовность `ready`. Для согласия отправьте
`PUT /api/matchmaking/queue/me/invitation/{lobbyId}` без тела. Чужой или
устаревший номер даёт 404. После двух согласий оба участника видят
`ready=true` и один `matchId` нового матча. Повторное согласие возвращает тот же
результат. Готовность видна до подачи своей новой заявки или завершения процесса.
Если запуск завершился ошибкой, сервер возвращает 503 и сохраняет первое
согласие. Второй участник может повторить запрос.

Приглашение содержит выбранный `mode`.
Для нового матча используйте `/api/matches/{matchId}/commands`, получение
результата и Restart так же, как в демонстрации. Доступ через HTTP есть
только у двух участников, остальные получают 404. При создании матча
сервер использует профиль выбранного режима, распределяет участников по объявленным
командам по порядку и запускает отдельную сессию. Если команда одна, оба
участника попадают в неё. Результаты и сами матчи хранятся в этом процессе.

В матче лобби участник управляет объектами своей команды. Сервер берёт ID
из авторизованной сессии и сверяет назначение игрока со свойством `Team`
объекта перед постановкой команды в очередь. Чужой объект даёт 404.
Такой запрос не занимает номер команды и ключ повтора. Например, в режиме
`movement-free` первый в очереди управляет `red`, второй управляет `blue`.
После Restart распределение сохраняется. Оба видят результаты команд.

Для одного режима серверная очередь поддерживает отдельный сценарий с
версией правил. При вызове `Join(accountId, rulesHash)` сервер передаёт
хэш определения игры. `TryPair(rulesHash)` резервирует две самые ранние
свободные заявки с таким же хэшем. Заявки без версии пропускаются.
Только второе согласие от другого участника через `Accept(accountId, lobbyId)`
возвращает готовую пару и снимает обе заявки. Если игрок покинул очередь
до готовности, второй сохраняет номер и должен согласиться заново.
Такой сценарий проверяют `MatchmakingQueueTests` и `AccountEndpointTests`.
Рейтинг и удаление завершённых матчей пока не реализованы.

Любой вошедший пользователь общего локального сервера имеет доступ ко всем
его демонстрационным матчам, включая Restart. Права на конкретный объект,
профиль, реальная доставка, повторная отправка, восстановление и смена пароля
остаются за пределами этого среза.

## Проверки

Полный прогон — скрипт `AdaptiveGame\tools\verify.ps1`:

```powershell
powershell -File AdaptiveGame\tools\verify.ps1
```

Он проверяет:

* сборку решения `AdaptiveGame\GameEngine.sln`; правила `GE0001`…`GE0004`
  переведены в `.editorconfig` в severity `error`, а шлюз дополнительно падает,
  если в выводе сборки есть предупреждения или диагностики `GE****`
  (обойти можно ключом `-AllowWarnings`);
* тестовые проекты `GameEngine.Tests`, `GameEngine.ArchTests` и
  `GameEngine.Analyzers.Tests`;
* запуск demo без аргументов;
* запуск demo по каждому файлу `games/*.game`, включая оба варианта движения;
* HTTP smoke: `/api/health`, `/api/state`, `POST /api/commands`, `POST /api/tick`,
  `GET /api/snapshot`, `POST /api/stop`.

Последний прогон (2026-11-29): сборка — 0 warnings и 0 errors; тесты — 122 + 29 +
27 = 178 пройдено, 0 пропущено; `verify.ps1` — «Все проверки пройдены: 9».




