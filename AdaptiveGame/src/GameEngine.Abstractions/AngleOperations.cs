namespace GameEngine.Abstractions;

/// <summary>
/// Тригонометрия над точным углом k/n (ТЗ №1, задача 7): cos/sin вычисляются
/// от <see cref="Angle"/> без явного приведения к double в вызывающем коде —
/// приведение спрятано внутри расширений.
/// </summary>
public static class AngleOperations
{
    public static double Cos(this Angle angle) => Math.Cos(angle.ToRadians());

    public static double Sin(this Angle angle) => Math.Sin(angle.ToRadians());
}
