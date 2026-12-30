# Карта соответствия заданиям лабораторных (задачи 1–20 + выстрел + коллизии)

Два слоя кода:
* `GameServer/` (+ `GameServer.Tests/`, 84 теста) — **лабораторные прошлого семестра**: реализации задач 1–20 ТЗ №1, №2, №3;
* `AdaptiveGame/` (+ 396 тестов) — адаптивный движок по новому ТЗ.

## ТЗ №1: задачи 1–20

| № | Задача | Статус | Где |
|---|---|---|---|
| 1 | .gitignore | ✅ | корень, исключает bin/obj |
| 2 | CI: сборка, тесты, покрытие ≥90%, отчёт в PR | ✅ | `.github/workflows/ci.yml` (GameServer.sln, ReportGenerator, порог 90%) |
| 3 | `ICommand` | ✅ | `GameServer/Interfaces/ICommand.cs` |
| 4 | Вектор n-мерный: сложение, Equals/`==`/GetHashCode, ArgumentException при разных размерностях | ✅ | `GameServer/Models/Vector.cs` + `VectorTests` (все 9 критериев приёмки: (1,-1,2)+(-1,1,-2)=(0,0,0); (1,2,3)+(1,2)→throw; (1,2)+(1,2,3)→throw; равенство Equals/`==`; неравенство Equals/`!=`; хэш) |
| 5 | `MoveCommand` | ✅ | `GameServer/Commands/MoveCommand.cs` + `MoveCommandTests` (12,5)+(-4,1)→(8,6); throws если нет Location/Velocity/невозможно изменить |
| 6 | `RegisterIoCDependencyMoveCommand` → `Commands.Move` | ✅ | `GameServer/Commands/RegisterIoCDependencyMoveCommand.cs` + тест «зависимость разрешается» |
| 7 | `Angle` k/n: сложение, Equals/`==`/`!=`, хэш | ✅ | `GameServer/Models/Angle.cs` + `AngleTests` ((5,8)+(7,8)=(12,8)…; (15,8)==(23,8) — сокращение дробей; хэш) |
| 7+ | Cos/Sin от Angle без явного приведения к double | ✅ | `Angle.Cos()`/`Angle.Sin()` — вызов как `angle.Cos()`, без `Math.Cos((double)angle)` |
| 8 | `RotateCommand`: 45°+45°=90°, throws если нет угла/скорости/нельзя изменить | ✅ | `RotateCommandTests` (3 негативных кейса + 90°) |
| 9 | `RegisterIoCDependencyRotateCommand` → `Commands.Rotate` | ✅ | + тест |
| 10 | `MacroCommand` без циклов (рекурсия), исключение прерывает | ✅ | `MacroCommand.cs` (рекурсивный `ExecuteCommands`) + тесты |
| 11 | `Commands.Macro` | ✅ | `RegisterIoCDependencyMacroCommand` + тест |
| 12 | `CreateMacroCommandStrategy` (`Specs.<операция>`), без циклов | ✅ | `GameServer/Strategies/CreateMacroCommandStrategy.cs` (рекурсия) + тесты позитив/негатив |
| 13 | `Macro.Move`, `Macro.Rotate` | ✅ | `RegisterIoCDependencyMacroMoveRotate` + тест |
| 14 | `SendCommand(ICommand, ICommandReceiver)`, throws при null receiver | ✅ | `SendCommand.cs` + тесты |
| 15 | `Commands.Send` | ✅ | `RegisterIoCDependencySendCommand` + тест |
| 16 | `ICommandInjectable` | ✅ | `GameServer/Interfaces/ICommandInjectable.cs` |
| 17 | `CommandInjectableCommand`: Inject → Execute, throw без инъекции | ✅ | + тесты |
| 18 | `Commands.CommandInjectable` (3 Resolve-типа) | ✅ | `RegisterDependencyCommandInjectableCommand` + тест на 3 варианта Resolve |
| 19 | `Actions.Start` (order → StartActionCommand) | ✅ | `RegisterIoCDependencyActionsStart` + `StartActionCommand` (ставит CommandInjectable в очередь) + тест |
| 20 | `Actions.Stop` — остановка за константное время | ✅ | `RegisterIoCDependencyActionsStop` + `StopActionCommand` (Inject(EmptyCommand) — O(1)) + тест |

Все 84 теста `GameServer.Tests` зелёные: `dotnet test GameServer.Tests` → 84 passed.

## ТЗ №2: выстрел, репозиторий, игра, авторизация

| Элемент | Статус | Где |
|---|---|---|
| Команда выстрела (фотонная торпеда) — в стиле референса `FireCommand` | ✅ | `GameEngine.Policies.SpaceArena.FireCommand`: боезапас (ShootCommand) → спавн торпеды → скорость по направлению (Weapon.Setup-аналог) → добавление в мир → запуск движения (Actions.Start-аналог); + прежняя обёртка `ShootProjectileCommand` |
| Репозиторий игровых объектов | ✅ | `IGameObjectStore`/`GameWorld` (Find/Add/Remove/FindByType/Alive) |
| Торпеда движется в игре | ✅ | торпеда = `GameItem` с `Velocity`, движение через `MoveForwardCommand` (первый шаг выполняется сразу, далее — по тикам) |
| Класс игры — вычисление состояния | ✅ | `GameSession` (тик: dequeue → resolve → execute → rules → tick++), `GameWorld` |
| Авторизация | ✅ | `CheckAccessCommand` + `IUserAccessValidator` (первый шаг макрокоманды действия) |
| Попадание выводит из строя | ✅ | `CheckCollisionCommand` → `DestroyShipCommand` → `MarkDestroyedCommand` |
| Победа флотилии (все корабли соперника выведены) | ✅ | `CheckWinConditionCommand` → `EndGameCommand` (последняя живая команда побеждает) |

## ТЗ №3: коллизии как бинарная классификация, O(1)

| Элемент | Статус | Где |
|---|---|---|
| Определение коллизии двух объектов (форма произвольная) | ✅ | `CollisionChecker.FindIntersections` (лучи/рёбра, произвольные полигоны) — алгоритм 1-в-1 с `CollisionDataChecker` референса |
| Алгоритм подготовки данных + сохранение в файл + загрузка в память | ✅ | `CollisionDataGenerator` генерирует векторы; `CollisionDataFile` (и в `GameServer/Strategies` — бинарный, и в `GameEngine.Policies.Collisions` — текстовый формат референса «x y vx vy» по строкам) |
| O(1) коллизия независимо от формы | ✅ | precomputed-векторы: проверка пары = одно сравнение вектора по digest (не зависит от числа вершин) |
| Интеграция в движение корабля | ✅ | `CheckCollisionAreaCommand` вызывается из macro тика по сетке соседей |
| Дискретная модель: коллизия «между кадрами» | ✅ | векторы (x, y, vx, vy) учитывают скорость сближения; `CollisionMath` референса покрыт эквивалентной проверкой отрезка пути |

## ТЗ №4: авто-регистрация адаптеров

| Элемент | Статус | Где |
|---|---|---|
| Автоматическая регистрация зависимостей для команд вида `Ioc.Resolve<ICommand>("Команды.Move", obj)` | ✅ | компилятор DSL генерирует capability-фабрики + `AdapterFactoryBuilder` (стр. 13–25 конспекта) |
| Нестандартные свойства через явную стратегию `[Adapter(typeof(I), "Prop", Strategy)]` | ✅ | `[assembly: PropertyStrategyAttribute(typeof(IShip), "Velocity", typeof(ShipVelocityStrategy))]` — тот же механизм |

## Пользовательские истории (истории 1–4 ТЗ №1)

| История | Статус | Где |
|---|---|---|
| Начать равномерное поступательное движение | ✅ | `Actions.Start`/`StartActionCommand` (старый слой), `StartMovementCommand` (новый слой) |
| Прекратить поступательное движение | ✅ | `Actions.Stop` (O(1) через Inject(EmptyCommand)), `EndMovementCommand` |
| Начать вращение | ✅ | `Operations.rotate.Start` → `RotateCommand` |
| Прекратить вращение | ✅ | `Actions.Stop` с rotate-операцией |

## Куда что добавлено в этом коммите

* `GameServer/Strategies/CollisionDataFile.cs` — бинарное файловое хранилище
  векторов коллизий (запись/загрузка в память), закрывает пункт «сохранить
  данные в файл и загрузить в оперативную память» ТЗ №3.
* `AdaptiveGame/src/GameEngine.Abstractions/AngleOperations.cs` — расширения
  `Math.Cos(Angle)`/`Math.Sin(Angle)` без явного приведения к double.
* Тесты: `CollisionDataFileTests`, `AngleOperationsTests`.



