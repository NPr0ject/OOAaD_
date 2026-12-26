namespace GameEngine.Serialization;

/// <summary>
/// Настройки восстановления. По умолчанию cold migration требует точного
/// совпадения <c>GameDefinitionHash</c>, как в ТЗ. Additive-режим — явное
/// расширение для совместимых изменений определения.
/// </summary>
public sealed record MigrationOptions(bool AllowAdditiveDefinitionChanges = false)
{
    public static MigrationOptions Strict { get; } = new();

    public static MigrationOptions AllowAdditive { get; } = new(true);
}
