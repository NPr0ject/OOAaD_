namespace GameEngine.Abstractions;

/// <summary>
/// Фабрика команды для capability. Получает контекст игры, объект и аргументы
/// вызова из очереди. Позволяет Builder-у собрать macro без if (obj is Ship)
/// в ядре.
/// </summary>
public delegate ICommand CapabilityCommandFactory(
    GameCommandContext context,
    IGameItem item,
    object[] arguments);

/// <summary>
/// Необязательное объявление параметров команды, которое несёт фабрика
/// capability (её <see cref="Delegate.Target"/>). Так DSL-компилятор передаёт в
/// ядро имена и порядок параметров: Runtime переносит их в
/// <see cref="CapabilityDefinition.ParameterNames"/>, поэтому аргументы команды
/// из очереди связываются по именам, а не по порядку ключей словаря.
/// Фабрики без этого контракта сохраняют позиционное связывание.
/// </summary>
public interface ICapabilityParameterDeclaration
{
    IReadOnlyList<string> ParameterNames { get; }
}

/// <summary>Проверяет именованные аргументы после целевого объекта без создания команды.</summary>
public interface ICapabilityArgumentValidator
{
    string? ValidateArguments(IReadOnlyDictionary<string, object?> arguments);
}
