using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.Collisions;

/// <summary>
/// Команда проверки столкновений объекта с окружением через пространственную
/// сетку: по позиции разрешается <c>Collision.Nearby<cellHash></c> — список
/// соседних объектов, и для каждого из них выполняется зарегистрированная
/// команда проверки <c>Collision.Check</c>. Ключ ячейки вычисляется из позиции,
/// поэтому количество проверок не растёт квадратично по числу объектов.
/// </summary>
public sealed class CheckCollisionAreaCommand : ICommand
{
    private readonly IScope _scope;
    private readonly IDestroyedObjectSet _destroyed;
    private readonly IGameItem _item;
    private readonly Func<IGameItem, GeometryPoint> _positionOf;
    private readonly int _cellSize;

    public CheckCollisionAreaCommand(
        IScope scope,
        IDestroyedObjectSet destroyed,
        IGameItem item,
        Func<IGameItem, GeometryPoint> positionOf,
        int cellSize)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _destroyed = destroyed ?? throw new ArgumentNullException(nameof(destroyed));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _positionOf = positionOf ?? throw new ArgumentNullException(nameof(positionOf));
        Require.That(cellSize > 0,
            () => new ArgumentOutOfRangeException(nameof(cellSize), "Cell size must be positive."));

        _cellSize = cellSize;
    }

    public void Execute()
    {
        // Уничтоженный объект соседей не проверяет.
        _ = _destroyed.IsDestroyed(_item.Id) || Flow.Once(CheckNeighbors);
    }

    private void CheckNeighbors()
    {
        var position = _positionOf(_item);
        var key = NearbyKey(position);

        var neighbors = _scope.Resolve(key) as IEnumerable<IGameItem>
            ?? throw new InvalidOperationException(
                $"Dependency '{key}' did not resolve to a list of nearby objects.");

        foreach (var neighbor in neighbors.Where(neighbor =>
            !ReferenceEquals(neighbor, _item) &&
            !string.Equals(neighbor.Id, _item.Id, StringComparison.Ordinal) &&
            !_destroyed.IsDestroyed(neighbor.Id)))
        {
            var check = _scope.Resolve("Collision.Check", _item, neighbor) as ICommand
                ?? throw new InvalidOperationException(
                    "Dependency 'Collision.Check' did not resolve to ICommand.");
            check.Execute();
        }
    }

    /// <summary>
    /// Ключ области по сетке: координаты делятся на размер ячейки, ячейка
    /// идентифицирует окрестность объекта.
    /// </summary>
    public string NearbyKey(GeometryPoint position) =>
        $"Collision.Nearby.{CellIndex(position.X)}.{CellIndex(position.Y)}";

    private int CellIndex(double coordinate) => (int)Math.Floor(coordinate / _cellSize);
}
