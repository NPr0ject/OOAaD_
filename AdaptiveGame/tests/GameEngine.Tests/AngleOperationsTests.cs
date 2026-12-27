using GameEngine.Abstractions;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// ТЗ №1, задача 7: cos/sin от Angle без явного приведения к double.
/// </summary>
public sealed class AngleOperationsTests
{
    [Fact]
    public void Cos_of_quarter_turn_is_zero()
    {
        // 1/4 оборота = 90°: cos = 0.
        Assert.Equal(0, new Angle(1, 4).Cos(), 9);
    }

    [Fact]
    public void Sin_of_quarter_turn_is_one()
    {
        Assert.Equal(1, new Angle(1, 4).Sin(), 9);
    }

    [Fact]
    public void Cos_of_zero_is_one()
    {
        Assert.Equal(1, new Angle(0, 1).Cos(), 9);
    }

    [Fact]
    public void Half_turn_cos_is_minus_one()
    {
        Assert.Equal(-1, new Angle(1, 2).Cos(), 9);
    }

    [Fact]
    public void Extension_call_requires_no_cast()
    {
        // Форма вызова из ТЗ: угол напрямую в тригонометрию, без (double).
        Angle angle = new(1, 4);
        var value = angle.Cos();

        Assert.Equal(0, value, 9);
    }
}
