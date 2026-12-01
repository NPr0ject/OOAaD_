namespace GameEngine.Abstractions;

/// <summary>
/// Ключ свойства адаптера: полное имя контракта + имя свойства.
/// Именно полное имя, а не имя сгенерированного proxy-класса.
/// </summary>
public readonly record struct PropertyKey(string ContractFullName, string PropertyName)
{
    public static PropertyKey For(Type contractType, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(contractType);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);

        var fullName = contractType.FullName
            ?? throw new ArgumentException(
                $"Contract type '{contractType}' has no full name.",
                nameof(contractType));

        return new PropertyKey(fullName, propertyName);
    }

    public static PropertyKey For<T>(string propertyName) =>
        For(typeof(T), propertyName);

    public override string ToString() => $"{ContractFullName}.{PropertyName}";
}
