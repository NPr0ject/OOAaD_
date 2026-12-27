using GameEngine.Abstractions;

namespace GameEngine.Policies.Collisions;

/// <summary>
/// Команда проверки столкновения пары объектов по данным, сгенерированным
/// <see cref="CollisionDataGenerator"/>: ищет вектор (x, y, dx, dy), в котором
/// относительное положение объектов совпадает с точкой пересечения при заданной
/// скорости. По лекции это команда из макрокоманды тика: она ставится в очередь и
/// выполняется при обработке тика.
/// </summary>
public sealed class CheckCollisionCommand : ICommand
{
    private readonly IDestroyedObjectSet _destroyed;
    private readonly IGameEventSink _events;
    private readonly IGameItem _first;
    private readonly IGameItem _second;
    private readonly Func<IGameItem, GeometryPoint> _positionOf;
    private readonly IReadOnlyList<int[]> _vectors;
    private readonly Action<IGameItem, IGameItem>? _onCollision;

    public CheckCollisionCommand(
        IDestroyedObjectSet destroyed,
        IGameEventSink events,
        IGameItem first,
        IGameItem second,
        Func<IGameItem, GeometryPoint> positionOf,
        IReadOnlyList<int[]> vectors,
        Action<IGameItem, IGameItem>? onCollision = null)
    {
        _destroyed = destroyed ?? throw new ArgumentNullException(nameof(destroyed));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _first = first ?? throw new ArgumentNullException(nameof(first));
        _second = second ?? throw new ArgumentNullException(nameof(second));
        _positionOf = positionOf ?? throw new ArgumentNullException(nameof(positionOf));
        _vectors = vectors ?? throw new ArgumentNullException(nameof(vectors));
        _onCollision = onCollision;
    }

    public IGameItem First => _first;

    public IGameItem Second => _second;

    public void Execute()
    {
        // Уничтоженные объекты столкновения не проверяют.
        _ = _destroyed.IsDestroyed(_first.Id)
            || _destroyed.IsDestroyed(_second.Id)
            || Flow.Once(SearchHit);
    }

    private void SearchHit()
    {
        var relative = _positionOf(_first) - _positionOf(_second);
        var hit = _vectors.Any(vector =>
            Math.Abs(vector[0] - relative.X) < 0.5 &&
            Math.Abs(vector[1] - relative.Y) < 0.5);

        // Политику «что происходит при столкновении» задаёт вызывающая сторона:
        // ядро движения и правило столкновения не знают игровых сущностей (NFR-04).
        _ = !hit || Flow.Once(ReportCollision);
    }

    private void ReportCollision()
    {
        _onCollision?.Invoke(_first, _second);
        _events.Publish(new GameEvent(
            "CollisionDetected",
            $"Objects '{_first.Id}' and '{_second.Id}' collided.",
            new Dictionary<string, object?>
            {
                ["firstId"] = _first.Id,
                ["secondId"] = _second.Id
            }));
    }
}
