namespace GameEngine.Abstractions;

/// <summary>
/// Детерминированный генератор для игровых правил. Состояние входит в snapshot,
/// поэтому после миграции последовательность случайных чисел продолжается.
/// </summary>
public sealed class GameRandom
{
    public const string AlgorithmName = "xorshift64*";

    private ulong _state;

    public GameRandom(long seed = 0)
    {
        Seed = seed;
        _state = seed == 0
            ? 0x9E3779B97F4A7C15UL
            : unchecked((ulong)seed);
    }

    public long Seed { get; }

    public ulong State => _state;

    public ulong NextUInt64()
    {
        var state = _state;
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        _state = state;
        return state * 2685821657736338717UL;
    }

    public double NextDouble() =>
        (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);

    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxExclusive),
                "maxExclusive must be greater than minInclusive.");
        }

        var range = (ulong)((long)maxExclusive - minInclusive);
        return (int)(minInclusive + (long)(NextUInt64() % range));
    }

    public void RestoreState(ulong state)
    {
        if (state == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "RNG state cannot be zero.");
        }

        _state = state;
    }
}
