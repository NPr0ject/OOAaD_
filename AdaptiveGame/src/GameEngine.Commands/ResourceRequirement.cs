using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>Одинаковые требования на этапе проверки и в момент списания.</summary>
internal sealed class ResourceRequirement<T>(string name, Func<T, int> read)
{
    public int ValidateAmount(int amount)
    {
        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), $"{name} amount must be positive.");
        }

        return amount;
    }

    public void EnsureAvailable(T adapter, IGameItem item, int amount)
    {
        if (read(adapter) < amount)
        {
            throw new CommandRejectedException(
                $"Object '{item.Id}' has {read(adapter)} {name.ToLowerInvariant()}, but {amount} is required.");
        }
    }
}

internal static class ResourceRequirements
{
    internal static readonly ResourceRequirement<IFueledObject> Fuel = new("Fuel", item => item.Fuel);
    internal static readonly ResourceRequirement<IArmedObject> Ammo = new("Ammo", item => item.Ammo);
}
