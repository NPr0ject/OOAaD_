namespace GameEngine.Server;

/// <summary>Серверный рейтинг на момент входа. Для нового игрока возвращает null.</summary>
public interface IPlayerRatingReader
{
    int? GetRating(string accountId);
}

public interface IRatingWindowPolicy
{
    long MaxDifference(TimeSpan waited);
}

/// <summary>Окно ±100 при входе расширяется на 50 за каждые полные 30 секунд.</summary>
public sealed class ExpandingRatingWindowPolicy : IRatingWindowPolicy
{
    public long MaxDifference(TimeSpan waited) =>
        100 + 50 * (Math.Max(0, waited.Ticks) / TimeSpan.FromSeconds(30).Ticks);
}
