using GameEngine.Abstractions;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Вычислимость / дробные углы»: Angle — точная дробь k/n, без
/// double-представления. Равные направления равны, сложение точное.
/// </summary>
public sealed class AngleTests
{
    [Fact]
    public void Equal_headings_are_equal_after_reduction()
    {
        Assert.Equal(new Angle(1, 2), new Angle(2, 4));
        Assert.Equal(new Angle(1, 2).GetHashCode(), new Angle(2, 4).GetHashCode());
        Assert.Equal(new Angle(-1, 4), new Angle(3, -12));
    }

    [Fact]
    public void Denominator_cannot_be_zero()
    {
        Assert.Throws<ArgumentException>(() => new Angle(1, 0));
    }

    [Fact]
    public void Sum_is_exact_for_known_fractions()
    {
        // 1/4 + 1/8 = 3/8
        Assert.Equal(new Angle(3, 8), new Angle(1, 4) + new Angle(1, 8));
        // 1/2 + 1/2 = 1/1
        Assert.Equal(new Angle(1, 1), new Angle(1, 2) + new Angle(1, 2));
        // 1/3 + 1/4 = 7/12
        Assert.Equal(new Angle(7, 12), new Angle(1, 3) + new Angle(1, 4));
    }

    [Fact]
    public void Negative_denominator_normalizes()
    {
        var angle = new Angle(1, -2);
        Assert.Equal(-1, angle.Numerator);
        Assert.Equal(2, angle.Denominator);
        Assert.Equal(new Angle(-1, 2), angle);
    }

    [Fact]
    public void ToRadians_matches_expected_turn()
    {
        Assert.Equal(Math.PI, new Angle(1, 2).ToRadians(), 12);
        Assert.Equal(0, new Angle(0, 5).ToRadians(), 12);
        Assert.Equal(2 * Math.PI, new Angle(4, 4).ToRadians(), 12);
    }

    [Fact]
    public void IsZero_detects_zero_turn()
    {
        Assert.True(new Angle(0, 3).IsZero);
        Assert.False(new Angle(1, 3).IsZero);
    }
}
