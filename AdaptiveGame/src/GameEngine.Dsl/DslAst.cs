namespace GameEngine.Dsl;

public sealed class DslGame
{
    public DslGame(
        string name,
        IReadOnlyList<string> teams,
        IReadOnlyList<DslInterface> interfaces,
        IReadOnlyList<DslObject> objects,
        IReadOnlyList<DslCommandDefinition> commands,
        IReadOnlyList<DslCapability> capabilities,
        IReadOnlyList<DslInitialObject> initialObjects)
    {
        Name = name;
        Teams = teams;
        Interfaces = interfaces;
        Objects = objects;
        Commands = commands;
        Capabilities = capabilities;
        InitialObjects = initialObjects;
    }

    public string Name { get; }

    public IReadOnlyList<string> Teams { get; }

    public IReadOnlyList<DslInterface> Interfaces { get; }

    public IReadOnlyList<DslObject> Objects { get; }

    public IReadOnlyList<DslCommandDefinition> Commands { get; }

    public IReadOnlyList<DslCapability> Capabilities { get; }

    public IReadOnlyList<DslInitialObject> InitialObjects { get; }
}

public sealed record DslParameter(
    string Name,
    string TypeName,
    DslExpression? DefaultValue,
    int Line);
public sealed record DslProperty(string Name, string TypeName, DslExpression? DefaultValue, int Line);
public sealed record DslCommandSignature(string Name, IReadOnlyList<DslParameter> Parameters, int Line);

public sealed record DslInterface(
    string Name,
    IReadOnlyList<DslProperty> Properties,
    IReadOnlyList<DslCommandSignature> Commands,
    int Line);

public sealed record DslObject(
    string Name,
    IReadOnlyList<string> Implements,
    string? Team,
    IReadOnlyList<DslProperty> Properties,
    int Line);

public sealed record DslCommandDefinition(
    string Name,
    IReadOnlyList<DslParameter> Parameters,
    IReadOnlyList<DslStatement> Body,
    int Line);

public sealed record DslCapability(string Key, string CommandName, int Line)
{
    public string? PolicyTarget { get; init; }
}

public sealed record DslInitialObject(string Id, string TypeName, int Line);

public abstract record DslStatement(int Line);

public sealed record DslCheckStatement(DslExpression Condition, int Line) : DslStatement(Line);

public sealed record DslAssignmentStatement(
    DslExpression Target,
    DslExpression Value,
    int Line) : DslStatement(Line);

public sealed record DslLetStatement(
    string Name,
    DslExpression Value,
    int Line) : DslStatement(Line);

public sealed record DslCallStatement(
    string Name,
    IReadOnlyList<DslExpression> Arguments,
    int Line) : DslStatement(Line);

public sealed record DslIfStatement(
    DslExpression Condition,
    IReadOnlyList<DslStatement> Then,
    IReadOnlyList<DslStatement> Else,
    int Line) : DslStatement(Line);

public sealed record DslSpawnStatement(
    string Id,
    string TypeName,
    int Line) : DslStatement(Line);

public sealed record DslDestroyStatement(
    DslExpression Target,
    int Line) : DslStatement(Line);

public sealed record DslReturnStatement(int Line) : DslStatement(Line);

public abstract record DslExpression(int Line);

public sealed record DslLiteral(object? Value, int Line) : DslExpression(Line);

public sealed record DslIdentifier(string Name, int Line) : DslExpression(Line);

public sealed record DslMemberAccess(DslExpression Target, string Member, int Line) : DslExpression(Line);

public sealed record DslCallExpression(
    string Name,
    IReadOnlyList<DslExpression> Arguments,
    int Line) : DslExpression(Line);

public sealed record DslVectorExpression(
    IReadOnlyList<DslExpression> Components,
    int Line) : DslExpression(Line);

public sealed record DslUnaryExpression(
    string Operator,
    DslExpression Operand,
    int Line) : DslExpression(Line);

public sealed record DslBinaryExpression(
    string Operator,
    DslExpression Left,
    DslExpression Right,
    int Line) : DslExpression(Line);
