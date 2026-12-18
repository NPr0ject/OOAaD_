namespace GameEngine.Abstractions;

/// <summary>
/// Глобальная метаданная стратегии свойства. Вешается на assembly, а не на
/// свойство интерфейса, чтобы policy-библиотеку можно было заменить целиком.
/// Достаточно <see cref="IReadPropertyStrategy"/>: read-only стратегия не обязана
/// реализовывать запись (ISP).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class PropertyStrategyAttribute : Attribute
{
    public PropertyStrategyAttribute(Type contractType, string propertyName, Type strategyType)
    {
        ArgumentNullException.ThrowIfNull(contractType);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(strategyType);

        if (!typeof(IReadPropertyStrategy).IsAssignableFrom(strategyType))
        {
            throw new ArgumentException(
                $"Strategy type '{strategyType}' must implement {typeof(IReadPropertyStrategy)}.",
                nameof(strategyType));
        }

        ContractType = contractType;
        PropertyName = propertyName;
        StrategyType = strategyType;
    }

    public Type ContractType { get; }

    public string PropertyName { get; }

    public Type StrategyType { get; }
}
