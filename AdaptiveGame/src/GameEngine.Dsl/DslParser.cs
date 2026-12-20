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

    private sealed record MemberRule(string Keyword, Func<DslParser, DslParser> Continue);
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

            if (Check(DslTokenKind.EndOfFile))
            {
                break;
            }

            var rule = TopLevelRules.FirstOrDefault(r => MatchWord(r.Keyword));
            if (rule is null)
            {
                throw Error(Current, $"Unexpected top-level declaration '{Current.Text}'.");
            }

            rule.Parse(this);
        }
    }

    private DslGame Build()
    {
        if (string.IsNullOrWhiteSpace(_gameName))
        {
            throw new DslParseException("Game declaration 'game \"Name\"' is required.");
        }

        return new DslGame(_gameName, _teams, _interfaces, _objects, _commands, _capabilities, _initialObjects);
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

        while (!Check(DslTokenKind.RBrace) && !Check(DslTokenKind.EndOfFile))
        {
            SkipSemicolons();

            if (MatchWord("property"))
            {
                properties.Add(ParseProperty());
                continue;
            }

            if (MatchWord("command"))
            {
                commands.Add(ParseCommandSignature());
                continue;
            }

            throw Error(Current, "Expected 'property' or 'command' in interface.");
        }

        Expect(DslTokenKind.RBrace, "Expected '}' after interface body.");
        return new DslInterface(name, properties, commands, line);
    }

    private DslObject ParseObject()
    {
        var line = Current.Line;
        var name = ParseQualifiedName("Expected object name.");
        var implements = new List<string>();

        if (MatchWord("implements"))
        {
            do
            {
                implements.Add(ParseQualifiedName("Expected interface name after 'implements'."));
            }
            while (Match(DslTokenKind.Comma));
        }

        Expect(DslTokenKind.LBrace, "Expected '{' after object header.");

        string? team = null;
        var properties = new List<DslProperty>();

        while (!Check(DslTokenKind.RBrace) && !Check(DslTokenKind.EndOfFile))
        {
            SkipSemicolons();

            if (MatchWord("team"))
            {
                Expect(DslTokenKind.Colon, "Expected ':' after 'team'.");
                team = ExpectIdentifier("Expected team name.").Text;
                continue;
            }

            if (MatchWord("property"))
            {
                properties.Add(ParseProperty());
                continue;
            }

            throw Error(Current, "Expected 'team' or 'property' in object body.");
        }

        Expect(DslTokenKind.RBrace, "Expected '}' after object body.");
        return new DslObject(name, implements, team, properties, line);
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

    private IReadOnlyList<DslParameter> ParseParameters()
    {
        Expect(DslTokenKind.LParen, "Expected '(' before parameters.");
        var parameters = new List<DslParameter>();

        if (!Check(DslTokenKind.RParen))
        {
            do
            {
                var line = Current.Line;
                var name = ExpectIdentifier("Expected parameter name.").Text;
                Expect(DslTokenKind.Colon, "Expected ':' after parameter name.");
                var typeName = ParseQualifiedName("Expected parameter type.");
                DslExpression? defaultValue = null;
                if (Match(DslTokenKind.Assign))
                {
                    defaultValue = ParseExpression();
                }

                parameters.Add(new DslParameter(name, typeName, defaultValue, line));
            }
            while (Match(DslTokenKind.Comma));
        }

        Expect(DslTokenKind.RParen, "Expected ')' after parameters.");
        return parameters;
    }

    private DslProperty ParseProperty()
    {
        var line = Current.Line;
        var name = ExpectIdentifier("Expected property name.").Text;
        Expect(DslTokenKind.Colon, "Expected ':' after property name.");
        var typeName = ParseQualifiedName("Expected property type.");

        DslExpression? defaultValue = null;
        if (Match(DslTokenKind.Assign))
        {
            defaultValue = ParseExpression();
        }

        return new DslProperty(name, typeName, defaultValue, line);
    }

    private DslCapability ParseCapability()
    {
        var line = Current.Line;
        var key = (string)Expect(DslTokenKind.String, "Expected capability key string.").Value!;
        Expect(DslTokenKind.Assign, "Expected '=' after capability key.");
        if (Match(DslTokenKind.String))
        {
            var policy = (string)Previous.Value!;
            if (!MatchWord("on"))
            {
                throw Error(Current, "Expected 'on' and an object type after policy key.");
            }

            return new DslCapability(key, policy, line)
            {
                PolicyTarget = ParseQualifiedName("Expected policy target type.")
            };
        }

        var commandName = ExpectIdentifier("Expected command name after '='.").Text;
        return new DslCapability(key, commandName, line);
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
        if (Check(DslTokenKind.String))
        {
            return (string)Advance().Value!;
        }

        if (Check(DslTokenKind.Identifier))
        {
            return Advance().Text;
        }

        throw Error(Current, message);
    }

    private IReadOnlyList<DslStatement> ParseStatements()
    {
        var statements = new List<DslStatement>();

        while (!Check(DslTokenKind.RBrace) && !Check(DslTokenKind.EndOfFile))
        {
            SkipSemicolons();

            if (Check(DslTokenKind.RBrace) || Check(DslTokenKind.EndOfFile))
            {
                break;
            }

            statements.Add(ParseStatement());
        }

        return statements;
    }

    private DslStatement ParseStatement()
    {
        var line = Current.Line;

        var rule = StatementRules.FirstOrDefault(r => MatchWord(r.Keyword));
        if (rule is not null)
        {
            return rule.Parse(this, line);
        }

        var expression = ParseExpression();
        if (Match(DslTokenKind.Assign))
        {
            var value = ParseExpression();
            return new DslAssignmentStatement(expression, value, line);
        }

        if (expression is DslCallExpression call)
        {
            return new DslCallStatement(call.Name, call.Arguments, line);
        }

        throw Error(Current, "Expected assignment or command call.");
    }

    private DslIfStatement ParseIfStatement(int line)
    {
        var condition = ParseExpression();
        Expect(DslTokenKind.LBrace, "Expected '{' after if condition.");
        var then = ParseStatements();
        Expect(DslTokenKind.RBrace, "Expected '}' after if body.");

        IReadOnlyList<DslStatement> otherwise = Array.Empty<DslStatement>();
        if (MatchWord("else"))
        {
            Expect(DslTokenKind.LBrace, "Expected '{' after else.");
            otherwise = ParseStatements();
            Expect(DslTokenKind.RBrace, "Expected '}' after else body.");
        }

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
        if (Match(DslTokenKind.Bang) || Match(DslTokenKind.Minus) || Match(DslTokenKind.Plus))
        {
            var token = Previous;
            return new DslUnaryExpression(token.Text, ParseUnary(), token.Line);
        }

        return ParsePrimary();
    }

    private DslExpression ParsePrimary()
    {
        var token = Current;

        if (Match(DslTokenKind.Number) || Match(DslTokenKind.String))
        {
            return new DslLiteral(token.Value, token.Line);
        }

        if (Match(DslTokenKind.LParen))
        {
            var first = ParseExpression();
            if (Match(DslTokenKind.Comma))
            {
                var second = ParseExpression();
                Expect(DslTokenKind.RParen, "Expected ')' after vector literal.");
                return new DslVectorExpression(new[] { first, second }, token.Line);
            }

            Expect(DslTokenKind.RParen, "Expected ')' after expression.");
            return first;
        }

        if (Check(DslTokenKind.Identifier))
        {
            return ParseIdentifierExpression();
        }

        throw Error(Current, $"Unexpected token '{Current.Text}' in expression.");
    }

    private DslExpression ParseIdentifierExpression()
    {
        var token = Current;
        Advance();
        var name = token.Text;

        if (name is "true" or "false")
        {
            return new DslLiteral(name == "true", token.Line);
        }

        if (Check(DslTokenKind.LParen))
        {
            var arguments = ParseArguments();
            return new DslCallExpression(name, arguments, token.Line);
        }

        DslExpression expression = new DslIdentifier(name, token.Line);
        while (Match(DslTokenKind.Dot))
        {
            var member = ExpectIdentifier("Expected member name after '.'.").Text;
            expression = new DslMemberAccess(expression, member, token.Line);
        }

        return expression;
    }

    private IReadOnlyList<DslExpression> ParseArguments()
    {
        Expect(DslTokenKind.LParen, "Expected '(' before arguments.");
        var arguments = new List<DslExpression>();

        if (!Check(DslTokenKind.RParen))
        {
            do
            {
                arguments.Add(ParseExpression());
            }
            while (Match(DslTokenKind.Comma));
        }

        Expect(DslTokenKind.RParen, "Expected ')' after arguments.");
        return arguments;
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

    private bool Match(DslTokenKind kind)
    {
        if (!Check(kind))
        {
            return false;
        }

        Advance();
        return true;
    }

    private bool MatchWord(string word)
    {
        if (Current.Kind != DslTokenKind.Identifier ||
            !string.Equals(Current.Text, word, StringComparison.Ordinal))
        {
            return false;
        }

        Advance();
        return true;
    }

    private DslToken Advance()
    {
        if (Current.Kind != DslTokenKind.EndOfFile)
        {
            _index++;
        }

        return Previous;
    }

    private DslToken Expect(DslTokenKind kind, string message)
    {
        if (!Check(kind))
        {
            throw Error(Current, message);
        }

        return Advance();
    }

    private DslToken ExpectIdentifier(string message)
    {
        if (Current.Kind != DslTokenKind.Identifier)
        {
            throw Error(Current, message);
        }

        return Advance();
    }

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
