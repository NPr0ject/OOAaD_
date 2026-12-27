using System.Globalization;
using System.Text;

namespace GameEngine.Dsl;

public enum DslTokenKind
{
    EndOfFile,
    Identifier,
    Number,
    String,
    LBrace,
    RBrace,
    LParen,
    RParen,
    Comma,
    Colon,
    Dot,
    Assign,
    Plus,
    Minus,
    Star,
    Slash,
    Bang,
    EqualEqual,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    AndAnd,
    OrOr,
    Semicolon
}

public readonly record struct DslToken(
    DslTokenKind Kind,
    string Text,
    object? Value,
    int Line,
    int Column);

/// <summary>Line-oriented lexer. Newlines are separators only and are not emitted.</summary>
public sealed class DslLexer
{
    private sealed record TokenRule(Func<char, bool> Starts, Func<DslLexer, int, int, DslToken> Read);

    private static readonly TokenRule[] TokenRules =
    {
        new(c => char.IsLetter(c) || c == '_', (lexer, line, column) => lexer.ReadIdentifier(line, column)),
        new(char.IsDigit, (lexer, line, column) => lexer.ReadNumber(line, column)),
        new(c => c == '"', (lexer, line, column) => lexer.ReadString(line, column))
    };

    private readonly string _source;
    private int _position;
    private int _line = 1;
    private int _column = 1;

    public DslLexer(string source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public IReadOnlyList<DslToken> Tokenize()
    {
        var tokens = new List<DslToken>();

        SkipTrivia();
        while (!IsAtEnd)
        {
            tokens.Add(ReadToken());
            SkipTrivia();
        }

        tokens.Add(new DslToken(DslTokenKind.EndOfFile, string.Empty, null, _line, _column));
        return tokens;
    }

    private DslToken ReadToken()
    {
        var current = Current;
        foreach (var rule in TokenRules.Where(rule => rule.Starts(current)))
        {
            return rule.Read(this, _line, _column);
        }

        return ReadSymbol(_line, _column);
    }

    private bool IsAtEnd => _position >= _source.Length;

    private char Current => IsAtEnd ? '\0' : _source[_position];

    private char Peek(int offset = 1) =>
        _position + offset >= _source.Length ? '\0' : _source[_position + offset];

    private char Advance()
    {
        var current = Current;
        _position++;
        if (current == '\n')
        {
            _line++;
            _column = 1;
        }
        else
        {
            _column++;
        }

        return current;
    }

    private bool Match(char expected)
    {
        if (Current != expected)
        {
            return false;
        }

        Advance();
        return true;
    }

    private void SkipTrivia()
    {
        while (!IsAtEnd)
        {
            switch (Current)
            {
                case '/' when Peek() == '/':
                    while (!IsAtEnd && Current != '\n')
                    {
                        Advance();
                    }

                    continue;
                case '/' when Peek() == '*':
                    Advance();
                    Advance();
                    while (!IsAtEnd && !(Current == '*' && Peek() == '/'))
                    {
                        Advance();
                    }

                    // Символы «*/» не содержат перевода строки, поэтому их можно
                    // пропустить сдвигом позиции без ломки счётчика строк.
                    _position += IsAtEnd ? 0 : 2;
                    continue;
                case char separator when char.IsWhiteSpace(separator):
                    Advance();
                    continue;
            }

            break;
        }
    }

    private DslToken ReadIdentifier(int line, int column)
    {
        var start = _position;
        while (!IsAtEnd && (char.IsLetterOrDigit(Current) || Current == '_'))
        {
            Advance();
        }

        var text = _source[start.._position];
        return new DslToken(DslTokenKind.Identifier, text, text, line, column);
    }

    private DslToken ReadNumber(int line, int column)
    {
        var start = _position;
        while (!IsAtEnd && char.IsDigit(Current))
        {
            Advance();
        }

        if (!IsAtEnd && Current == '.' && char.IsDigit(Peek()))
        {
            Advance();
            while (!IsAtEnd && char.IsDigit(Current))
            {
                Advance();
            }
        }

        var text = _source[start.._position];
        var value = double.Parse(text, CultureInfo.InvariantCulture);
        return new DslToken(DslTokenKind.Number, text, value, line, column);
    }

    private DslToken ReadString(int line, int column)
    {
        Advance(); // opening quote
        var builder = new StringBuilder();

        while (!IsAtEnd && Current != '"')
        {
            if (Current == '\\')
            {
                Advance();
                if (IsAtEnd)
                {
                    break;
                }

                var escaped = Advance();
                builder.Append(Escape(escaped));
                continue;
            }

            builder.Append(Advance());
        }

        if (IsAtEnd)
        {
            throw new DslParseException("Unterminated string literal.", line, column);
        }

        Advance(); // closing quote
        var value = builder.ToString();
        return new DslToken(DslTokenKind.String, value, value, line, column);
    }

    private static char Escape(char escaped) => escaped switch
    {
        'n' => '\n',
        'r' => '\r',
        't' => '\t',
        '"' => '"',
        '\\' => '\\',
        _ => escaped
    };

    private DslToken ReadSymbol(int line, int column)
    {
        var current = Advance();
        return current switch
        {
            '{' => Token(DslTokenKind.LBrace, "{", line, column),
            '}' => Token(DslTokenKind.RBrace, "}", line, column),
            '(' => Token(DslTokenKind.LParen, "(", line, column),
            ')' => Token(DslTokenKind.RParen, ")", line, column),
            ',' => Token(DslTokenKind.Comma, ",", line, column),
            ':' => Token(DslTokenKind.Colon, ":", line, column),
            '.' => Token(DslTokenKind.Dot, ".", line, column),
            ';' => Token(DslTokenKind.Semicolon, ";", line, column),
            '+' => Token(DslTokenKind.Plus, "+", line, column),
            '-' => Token(DslTokenKind.Minus, "-", line, column),
            '*' => Token(DslTokenKind.Star, "*", line, column),
            '/' => Token(DslTokenKind.Slash, "/", line, column),
            '=' when Match('=') => Token(DslTokenKind.EqualEqual, "==", line, column),
            '=' => Token(DslTokenKind.Assign, "=", line, column),
            '!' when Match('=') => Token(DslTokenKind.NotEqual, "!=", line, column),
            '!' => Token(DslTokenKind.Bang, "!", line, column),
            '<' when Match('=') => Token(DslTokenKind.LessEqual, "<=", line, column),
            '<' => Token(DslTokenKind.Less, "<", line, column),
            '>' when Match('=') => Token(DslTokenKind.GreaterEqual, ">=", line, column),
            '>' => Token(DslTokenKind.Greater, ">", line, column),
            '&' when Match('&') => Token(DslTokenKind.AndAnd, "&&", line, column),
            '|' when Match('|') => Token(DslTokenKind.OrOr, "||", line, column),
            _ => throw new DslParseException(
                $"Unexpected character '{current}'.", line, column)
        };
    }

    private static DslToken Token(DslTokenKind kind, string text, int line, int column) =>
        new(kind, text, null, line, column);
}
