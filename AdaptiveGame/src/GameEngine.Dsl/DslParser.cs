using GameEngine.Abstractions;

namespace GameEngine.Dsl;

/// <summary>Recursive descent parser for DSL v0.</summary>
public sealed class DslParser
{
    private sealed record DeclarationRule(string Keyword, Action<DslParser> Parse);

    // Таблица объявлений верхнего уровня: вместо цепочки if/else-if — dispatch по ключевому слову.
    private static readonly IReadOnlyList<DeclarationRule> TopLevelRules =
        new[]
        {
            new DeclarationRule("game", p => p.ParseGameName()),
            new DeclarationRule("team", p => p.ParseTeam()),
            new DeclarationRule("interface", p => p._interfaces.Add(p.ParseInterface())),
            new DeclarationRule("object", p => p._objects.Add(p.ParseObject())),
            new DeclarationRule("command", p => p._commands.Add(p.ParseCommandDefinition())),
            new DeclarationRule("capability", p => p._capabilities.Add(p.ParseCapability())),
            new DeclarationRule("initial", p => p._initialObjects.Add(p.ParseInitialObject())),
        };

    private sealed record StatementRule(string Keyword, Func<DslParser, int, DslStatement> Parse);

    // Таблица statement'ов командного языка DSL.
    private static readonly IReadOnlyList<StatementRule> StatementRules =
        new[]
        {
            new StatementRule("check", (p, line) => new DslCheckStatement(p.ParseExpression(), line)),
            new StatementRule("if", (p, line) => p.ParseIfStatement(line)),
            new StatementRule("return", (_, line) => new DslReturnStatement(line)),
            new StatementRule("let", (p, line) => p.ParseLetStatement(line)),
            new StatementRule("var", (p, line) => p.ParseLetStatement(line)),
            new StatementRule("spawn", (p, line) => p.ParseSpawnStatement(line)),
            new StatementRule("destroy", (p, line) => new DslDestroyStatement(p.ParseExpression(), line)),
        };

    // Таблица primary-выражений: dispatch по виду токена вместо switch.
    private static readonly IReadOnlyDictionary<DslTokenKind, Func<DslParser, DslToken, DslExpression>> PrimaryExpressions =
        new Dictionary<DslTokenKind, Func<DslParser, DslToken, DslExpression>>
        {
            [DslTokenKind.Number] = ReadLiteral,
            [DslTokenKind.String] = ReadLiteral,
            [DslTokenKind.LParen] = (parser, token) => parser.ParseParenthesized(token),
            [DslTokenKind.Identifier] = (parser, _) => parser.ParseIdentifierExpression()
        };

    private static DslExpression ReadLiteral(DslParser parser, DslToken token)
    {
        parser.Advance();
        return new DslLiteral(token.Value, token.Line);
    }

    // Литеральные константы языка: имя → значение.
    private static readonly IReadOnlyDictionary<string, bool?> LiteralKeywords =
        new Dictionary<string, bool?>
        {
            ["true"] = true,
            ["false"] = false
        };

    private readonly IReadOnlyList<DslToken> _tokens;
    private int _index;

    private string? _gameName;
    private readonly List<string> _teams = new();
    private readonly List<DslInterface> _interfaces = new();
    private readonly List<DslObject> _objects = new();
    private readonly List<DslCommandDefinition> _commands = new();
    private readonly List<DslCapability> _capabilities = new();
    private readonly List<DslInitialObject> _initialObjects = new();

    public DslParser(IReadOnlyList<DslToken> tokens)
    {
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
    }

    public DslGame Parse()
    {
        ParseTopLevel();
        return Build();
    }

    private void ParseTopLevel()
    {
        while (!Check(DslTokenKind.EndOfFile))
        {
            SkipSemicolons();
            ParseTopLevelDeclaration();
        }
    }

    private void ParseTopLevelDeclaration()
    {
        foreach (var rule in TopLevelRules.Where(rule => MatchWord(rule.Keyword)))
        {
            rule.Parse(this);
            return;
        }

        throw Error(Current, $"Unexpected top-level declaration '{Current.Text}'.");
    }

    private DslGame Build()
    {
        Require.That(!string.IsNullOrWhiteSpace(_gameName),
            () => new DslParseException("Game declaration 'game \"Name\"' is required."));

        return new DslGame(_gameName!, _teams, _interfaces, _objects, _commands, _capabilities, _initialObjects);
    }

    private void ParseGameName()
    {
        var name = Expect(DslTokenKind.String, "Expected game name string.");
        _gameName = (string)name.Value!;
    }

    private void ParseTeam() => _teams.Add(ExpectIdentifier("Expected team name.").Text);

    private DslInterface ParseInterface()
    {
        var line = Current.Line;
        var name = ParseQualifiedName("Expected interface name.");
        Expect(DslTokenKind.LBrace, "Expected '{' after interface name.");

        var properties = new List<DslProperty>();
        var commands = new List<DslCommandSignature>();

        ParseMembers(properties, "command", () => commands.Add(ParseCommandSignature()),
            "Expected 'property' or 'command' in interface.");

        Expect(DslTokenKind.RBrace, "Expected '}' after interface body.");
        return new DslInterface(name, properties, commands, line);
    }

    private DslObject ParseObject()
    {
        var line = Current.Line;
        var name = ParseQualifiedName("Expected object name.");
        var implements = new List<string>();

        _ = MatchWord("implements") && ParseImplements(implements);

        Expect(DslTokenKind.LBrace, "Expected '{' after object header.");

        string? team = null;
        var properties = new List<DslProperty>();

        ParseMembers(properties, "team", () =>
        {
            Expect(DslTokenKind.Colon, "Expected ':' after 'team'.");
            team = ExpectIdentifier("Expected team name.").Text;
        }, "Expected 'team' or 'property' in object body.");

        Expect(DslTokenKind.RBrace, "Expected '}' after object body.");
        return new DslObject(name, implements, team, properties, line);
    }

    private bool ParseImplements(List<string> implements)
    {
        do
        {
            implements.Add(ParseQualifiedName("Expected interface name after 'implements'."));
        }
        while (Match(DslTokenKind.Comma));

        return true;
    }

    private void ParseMembers(List<DslProperty> properties, string keyword, Action parseMember, string error)
    {
        while (!Check(DslTokenKind.RBrace) && !Check(DslTokenKind.EndOfFile))
        {
            SkipSemicolons();
            switch (Current.Text)
            {
                case "property" when MatchWord("property"):
                    properties.Add(ParseProperty());
                    continue;
                case var member when member == keyword && MatchWord(keyword):
                    parseMember();
                    continue;
            }

            throw Error(Current, error);
        }
    }

    private DslCommandDefinition ParseCommandDefinition()
    {
        var line = Current.Line;
        var name = ExpectIdentifier("Expected command name.").Text;
        var parameters = ParseParameters();
        Expect(DslTokenKind.LBrace, "Expected '{' after command signature.");
        var body = ParseStatements();
        Expect(DslTokenKind.RBrace, "Expected '}' after command body.");
        return new DslCommandDefinition(name, parameters, body, line);
    }

    private DslCommandSignature ParseCommandSignature()
    {
        var line = Current.Line;
        var name = ExpectIdentifier("Expected command name.").Text;
        var parameters = ParseParameters();
        return new DslCommandSignature(name, parameters, line);
    }

    private IReadOnlyList<DslParameter> ParseParameters() =>
        ParseList("parameters", () => ParseDeclaration("parameter",
            static (name, type, value, line) => new DslParameter(name, type, value, line)));

    private DslProperty ParseProperty() =>
        ParseDeclaration("property", static (name, type, value, line) => new DslProperty(name, type, value, line));

    private T ParseDeclaration<T>(string kind, Func<string, string, DslExpression?, int, T> create)
    {
        var line = Current.Line;
        var name = ExpectIdentifier($"Expected {kind} name.").Text;
        Expect(DslTokenKind.Colon, $"Expected ':' after {kind} name.");
        var typeName = ParseQualifiedName($"Expected {kind} type.");

        // Значение по умолчанию разбирается только после «=».
        DslExpression? defaultValue = null;
        bool ParseDefaultValue()
        {
            defaultValue = ParseExpression();
            return true;
        }

        _ = Match(DslTokenKind.Assign) && ParseDefaultValue();

        return create(name, typeName, defaultValue, line);
    }

    private DslCapability ParseCapability()
    {
        var line = Current.Line;
        var key = (string)Expect(DslTokenKind.String, "Expected capability key string.").Value!;
        Expect(DslTokenKind.Assign, "Expected '=' after capability key.");

        if (Match(DslTokenKind.String))
        {
            // Имя политики читаем до MatchWord("on"): тот сдвигает Previous.
            var policy = (string)Previous.Value!;
            ExpectPolicyBinding();
            return new DslCapability(key, policy, line)
            {
                PolicyTarget = ParseQualifiedName("Expected policy target type.")
            };
        }

        var commandName = ExpectIdentifier("Expected command name after '='.").Text;
        return new DslCapability(key, commandName, line);
    }

    private void ExpectPolicyBinding()
    {
        Require.That(MatchWord("on"), () => Error(
            Current, "Expected 'on' and an object type after policy key."));
    }

    private DslInitialObject ParseInitialObject()
    {
        var line = Current.Line;
        var id = ExpectIdOrString("Expected initial object id.");
        Expect(DslTokenKind.Colon, "Expected ':' after initial object id.");
        var typeName = ParseQualifiedName("Expected initial object type.");
        return new DslInitialObject(id, typeName, line);
    }

    private string ExpectIdOrString(string message)
    {
        return Check(DslTokenKind.String)
            ? (string)Advance().Value!
            : ExpectIdentifier(message).Text;
    }

    private IReadOnlyList<DslStatement> ParseStatements()
    {
        var statements = new List<DslStatement>();
        SkipSemicolons();
        while (!Check(DslTokenKind.RBrace) && !Check(DslTokenKind.EndOfFile))
        {
            statements.Add(ParseStatement());
            SkipSemicolons();
        }

        return statements;
    }

    private DslStatement ParseStatement()
    {
        var line = Current.Line;

        foreach (var rule in StatementRules.Where(r => MatchWord(r.Keyword)))
        {
            return rule.Parse(this, line);
        }

        var expression = ParseExpression();

        // Присваивание разбирается после «=», вызов команды — после идентификатора с «(... )».
        DslStatement statement;
        bool ParseAssignment(out DslStatement parsed)
        {
            parsed = new DslAssignmentStatement(expression, ParseExpression(), line);
            return true;
        }

        bool ParseCallStatement(out DslStatement parsed)
        {
            var call = expression as DslCallExpression;
            Require.That(call is not null, () => Error(Current, "Expected assignment or command call."));
            parsed = new DslCallStatement(call!.Name, call.Arguments, line);
            return true;
        }

        _ = Match(DslTokenKind.Assign) && ParseAssignment(out statement)
            || ParseCallStatement(out statement);
        return statement;
    }

    private DslIfStatement ParseIfStatement(int line)
    {
        var condition = ParseExpression();
        Expect(DslTokenKind.LBrace, "Expected '{' after if condition.");
        var then = ParseStatements();
        Expect(DslTokenKind.RBrace, "Expected '}' after if body.");

        // Ветвь else разбирается только после ключевого слова.
        IReadOnlyList<DslStatement> otherwise = Array.Empty<DslStatement>();
        bool ParseElseBody()
        {
            Expect(DslTokenKind.LBrace, "Expected '{' after else.");
            otherwise = ParseStatements();
            Expect(DslTokenKind.RBrace, "Expected '}' after else body.");
            return true;
        }

        _ = MatchWord("else") && ParseElseBody();

        return new DslIfStatement(condition, then, otherwise, line);
    }

    private DslLetStatement ParseLetStatement(int line)
    {
        var name = ExpectIdentifier("Expected local variable name.").Text;
        Expect(DslTokenKind.Assign, "Expected '=' after local variable name.");
        return new DslLetStatement(name, ParseExpression(), line);
    }

    private DslSpawnStatement ParseSpawnStatement(int line)
    {
        var id = ExpectIdOrString("Expected spawned object id.");
        Expect(DslTokenKind.Colon, "Expected ':' after spawned object id.");
        var typeName = ParseQualifiedName("Expected spawned object type.");
        return new DslSpawnStatement(id, typeName, line);
    }

    private DslExpression ParseExpression() => ParseOr();

    private DslExpression ParseOr()
    {
        var expression = ParseAnd();
        while (Match(DslTokenKind.OrOr))
        {
            var line = Previous.Line;
            expression = new DslBinaryExpression("||", expression, ParseAnd(), line);
        }

        return expression;
    }

    private DslExpression ParseAnd()
    {
        var expression = ParseEquality();
        while (Match(DslTokenKind.AndAnd))
        {
            var line = Previous.Line;
            expression = new DslBinaryExpression("&&", expression, ParseEquality(), line);
        }

        return expression;
    }

    private DslExpression ParseEquality()
    {
        var expression = ParseComparison();
        while (Match(DslTokenKind.EqualEqual) || Match(DslTokenKind.NotEqual))
        {
            var token = Previous;
            expression = new DslBinaryExpression(token.Text, expression, ParseComparison(), token.Line);
        }

        return expression;
    }

    private DslExpression ParseComparison()
    {
        var expression = ParseAdditive();
        while (Match(DslTokenKind.Less) ||
               Match(DslTokenKind.LessEqual) ||
               Match(DslTokenKind.Greater) ||
               Match(DslTokenKind.GreaterEqual))
        {
            var token = Previous;
            expression = new DslBinaryExpression(token.Text, expression, ParseAdditive(), token.Line);
        }

        return expression;
    }

    private DslExpression ParseAdditive()
    {
        var expression = ParseMultiplicative();
        while (Match(DslTokenKind.Plus) || Match(DslTokenKind.Minus))
        {
            var token = Previous;
            expression = new DslBinaryExpression(token.Text, expression, ParseMultiplicative(), token.Line);
        }

        return expression;
    }

    private DslExpression ParseMultiplicative()
    {
        var expression = ParseUnary();
        while (Match(DslTokenKind.Star) || Match(DslTokenKind.Slash))
        {
            var token = Previous;
            expression = new DslBinaryExpression(token.Text, expression, ParseUnary(), token.Line);
        }

        return expression;
    }

    private DslExpression ParseUnary()
    {
        // Унарный оператор разбирается только если один из них совпал.
        DslExpression? unary = null;
        bool ParseUnaryOperator(out DslExpression? expression)
        {
            var token = Previous;
            expression = new DslUnaryExpression(token.Text, ParseUnary(), token.Line);
            return true;
        }

        _ = (Match(DslTokenKind.Bang) || Match(DslTokenKind.Minus) || Match(DslTokenKind.Plus)) &&
            ParseUnaryOperator(out unary);

        return unary ?? ParsePrimary();
    }

    private DslExpression ParsePrimary()
    {
        var token = Current;
        return PrimaryExpressions.ValueOr(token.Kind, () => Error(token, $"Unexpected token '{token.Text}' in expression."))(
            this, token);
    }

    private DslExpression ParseParenthesized(DslToken token)
    {
        Advance();
        var first = ParseExpression();

        // Векторный литерал разбирается только после запятой.
        DslExpression? vector = null;
        bool ParseVectorLiteral(out DslExpression? parsed)
        {
            var second = ParseExpression();
            Expect(DslTokenKind.RParen, "Expected ')' after vector literal.");
            parsed = new DslVectorExpression(new[] { first, second }, token.Line);
            return true;
        }

        // Закрывающая скобка одиночного выражения читается после него самого.
        bool ExpectSingleClosing()
        {
            Expect(DslTokenKind.RParen, "Expected ')' after expression.");
            return true;
        }

        _ = Match(DslTokenKind.Comma) && ParseVectorLiteral(out vector) || ExpectSingleClosing();
        return vector ?? first;
    }

    private DslExpression ParseIdentifierExpression()
    {
        var token = Current;
        Advance();
        var name = token.Text;

        // «true» и «false» — литералы; вызов отличаем по «(»; остальное — идентификатор.
        DslExpression expression = name switch
        {
            _ when LiteralKeywords.TryGetValue(name, out var literal) => new DslLiteral(literal!.Value, token.Line),
            _ when Check(DslTokenKind.LParen) => new DslCallExpression(name, ParseArguments(), token.Line),
            _ => new DslIdentifier(name, token.Line)
        };

        while (Match(DslTokenKind.Dot))
        {
            var member = ExpectIdentifier("Expected member name after '.'.").Text;
            expression = new DslMemberAccess(expression, member, token.Line);
        }

        return expression;
    }

    private IReadOnlyList<DslExpression> ParseArguments() => ParseList("arguments", ParseExpression);

    private IReadOnlyList<T> ParseList<T>(string kind, Func<T> parseElement)
    {
        Expect(DslTokenKind.LParen, $"Expected '(' before {kind}.");
        var items = new List<T>();
        _ = !Check(DslTokenKind.RParen) && ParseElements(items, parseElement);
        Expect(DslTokenKind.RParen, $"Expected ')' after {kind}.");
        return items;
    }

    private bool ParseElements<T>(List<T> items, Func<T> parseElement)
    {
        do
        {
            items.Add(parseElement());
        }
        while (Match(DslTokenKind.Comma));

        return true;
    }

    private void SkipSemicolons()
    {
        while (Match(DslTokenKind.Semicolon))
        {
        }
    }

    private DslToken Current => _tokens[_index];

    private DslToken Previous => _tokens[_index - 1];

    private bool Check(DslTokenKind kind) => Current.Kind == kind;

    private bool Match(DslTokenKind kind) => Check(kind) && TryAdvance();

    private bool TryAdvance()
    {
        Advance();
        return true;
    }

    private bool MatchWord(string word)
    {
        return string.Equals(Current.Text, word, StringComparison.Ordinal) &&
               Match(DslTokenKind.Identifier);
    }

    private DslToken Advance()
    {
        // В конце файла позиция не сдвигается: Current и Previous остаются на месте.
        _index += Convert.ToInt32(Current.Kind != DslTokenKind.EndOfFile);
        return Previous;
    }

    private DslToken Expect(DslTokenKind kind, string message)
    {
        Require.That(Check(kind), () => Error(Current, message));
        return Advance();
    }

    private DslToken ExpectIdentifier(string message) => Expect(DslTokenKind.Identifier, message);

    private string ParseQualifiedName(string message)
    {
        var name = ExpectIdentifier(message).Text;

        while (Match(DslTokenKind.Dot))
        {
            name += "." + ExpectIdentifier("Expected identifier after '.'.").Text;
        }

        return name;
    }

    private static DslParseException Error(DslToken token, string message) =>
        new(message, token.Line, token.Column);
}
