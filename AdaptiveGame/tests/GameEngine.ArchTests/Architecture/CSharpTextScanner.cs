using System.Text;

namespace GameEngine.ArchTests.Architecture;

/// <summary>
/// Утилита статического анализа C#-текста. Комментарии и строковые литералы
/// заменяются пробелами, поэтому поиск по «коду» их не видит, а смещения и
/// номера строк остаются исходными (переводы строк сохраняются).
/// Ограничение: содержимое интерполяционных дыр разбирается как код, содержимое
/// сырых интерполяционных строк считается литералом — этого достаточно для
/// архитектурных проверок.
/// </summary>
internal static class CSharpTextScanner
{
    private enum Mode
    {
        Code,
        Hole,
        LineComment,
        BlockComment,
        String,
        VerbatimString,
        InterpolatedString,
        InterpolatedVerbatimString,
        Char,
        RawString
    }

    /// <summary>Возвращает текст той же длины, где нет комментариев и литералов.</summary>
    internal static string BlankCommentsAndLiterals(string text)
    {
        var buffer = new StringBuilder(text.Length);
        var modes = new Stack<Mode>();
        modes.Push(Mode.Code);
        var index = 0;
        var rawQuotes = 0;

        while (index < text.Length)
        {
            var current = text[index];
            var next = index + 1 < text.Length ? text[index + 1] : '\0';
            var third = index + 2 < text.Length ? text[index + 2] : '\0';
            var mode = modes.Peek();

            if (mode == Mode.Code || mode == Mode.Hole)
            {
                if (mode == Mode.Hole && current == '}')
                {
                    Blank(buffer, text, index, 1);
                    modes.Pop();
                    index++;
                    continue;
                }

                if (current == '/' && next == '/')
                {
                    modes.Push(Mode.LineComment);
                    Blank(buffer, text, index, 2);
                    index += 2;
                    continue;
                }

                if (current == '/' && next == '*')
                {
                    modes.Push(Mode.BlockComment);
                    Blank(buffer, text, index, 2);
                    index += 2;
                    continue;
                }

                // $@"..." и @$"..." — интерполяционная verbatim-строка.
                if ((current == '$' && next == '@' && third == '"')
                    || (current == '@' && next == '$' && third == '"'))
                {
                    modes.Push(Mode.InterpolatedVerbatimString);
                    Blank(buffer, text, index, 3);
                    index += 3;
                    continue;
                }

                if (current == '@' && next == '"')
                {
                    modes.Push(Mode.VerbatimString);
                    Blank(buffer, text, index, 2);
                    index += 2;
                    continue;
                }

                // $"""...""" — интерполяционная сырая строка: содержимое целиком
                // считается литералом (дыры не разбираются).
                if (current == '$' && next == '"' && CountRun(text, index + 1, '"') >= 3)
                {
                    rawQuotes = CountRun(text, index + 1, '"');
                    modes.Push(Mode.RawString);
                    Blank(buffer, text, index, 1 + rawQuotes);
                    index += 1 + rawQuotes;
                    continue;
                }

                if (current == '$' && next == '"')
                {
                    modes.Push(Mode.InterpolatedString);
                    Blank(buffer, text, index, 2);
                    index += 2;
                    continue;
                }

                if (current == '"')
                {
                    var run = CountRun(text, index, '"');
                    if (run >= 3)
                    {
                        rawQuotes = run;
                        modes.Push(Mode.RawString);
                    }
                    else
                    {
                        modes.Push(Mode.String);
                    }

                    Blank(buffer, text, index, run);
                    index += run;
                    continue;
                }

                if (current == '\'')
                {
                    modes.Push(Mode.Char);
                    Blank(buffer, text, index, 1);
                    index++;
                    continue;
                }

                if (mode == Mode.Hole && current == '{')
                {
                    modes.Push(Mode.Hole);
                }

                buffer.Append(current);
                index++;
                continue;
            }

            switch (mode)
            {
                case Mode.LineComment:
                    Blank(buffer, text, index, 1);
                    if (current == '\n')
                    {
                        modes.Pop();
                    }

                    index++;
                    break;

                case Mode.BlockComment:
                    if (current == '*' && next == '/')
                    {
                        Blank(buffer, text, index, 2);
                        modes.Pop();
                        index += 2;
                        break;
                    }

                    Blank(buffer, text, index, 1);
                    index++;
                    break;

                case Mode.String:
                    if (current == '\\')
                    {
                        Blank(buffer, text, index, 2);
                        index += 2;
                        break;
                    }

                    Blank(buffer, text, index, 1);
                    if (current == '"')
                    {
                        modes.Pop();
                    }

                    index++;
                    break;

                case Mode.Char:
                    if (current == '\\')
                    {
                        Blank(buffer, text, index, 2);
                        index += 2;
                        break;
                    }

                    Blank(buffer, text, index, 1);
                    if (current == '\'')
                    {
                        modes.Pop();
                    }

                    index++;
                    break;

                case Mode.VerbatimString:
                    if (current == '"' && next == '"')
                    {
                        Blank(buffer, text, index, 2);
                        index += 2;
                        break;
                    }

                    Blank(buffer, text, index, 1);
                    if (current == '"')
                    {
                        modes.Pop();
                    }

                    index++;
                    break;

                case Mode.InterpolatedString:
                    if (current == '\\')
                    {
                        Blank(buffer, text, index, 2);
                        index += 2;
                        break;
                    }

                    if (current == '{' && next == '{')
                    {
                        Blank(buffer, text, index, 2);
                        index += 2;
                        break;
                    }

                    Blank(buffer, text, index, 1);
                    if (current == '{')
                    {
                        modes.Push(Mode.Hole);
                    }
                    else if (current == '"')
                    {
                        modes.Pop();
                    }

                    index++;
                    break;

                case Mode.InterpolatedVerbatimString:
                    if (current == '"' && next == '"')
                    {
                        Blank(buffer, text, index, 2);
                        index += 2;
                        break;
                    }

                    if (current == '{' && next == '{')
                    {
                        Blank(buffer, text, index, 2);
                        index += 2;
                        break;
                    }

                    Blank(buffer, text, index, 1);
                    if (current == '{')
                    {
                        modes.Push(Mode.Hole);
                    }
                    else if (current == '"')
                    {
                        modes.Pop();
                    }

                    index++;
                    break;

                case Mode.RawString:
                    var run = CountRun(text, index, '"');
                    if (run >= rawQuotes)
                    {
                        Blank(buffer, text, index, run);
                        modes.Pop();
                        index += run;
                        break;
                    }

                    Blank(buffer, text, index, 1);
                    index++;
                    break;

                default:
                    buffer.Append(current);
                    index++;
                    break;
            }
        }

        return buffer.ToString();
    }

    private static int CountRun(string text, int start, char value)
    {
        var index = start;
        while (index < text.Length && text[index] == value)
        {
            index++;
        }

        return index - start;
    }

    private static void Blank(StringBuilder buffer, string text, int start, int count)
    {
        var end = Math.Min(start + count, text.Length);
        var index = start;
        while (index < end)
        {
            var current = text[index];
            buffer.Append(current is '\n' or '\r' ? current : ' ');
            index++;
        }
    }
}
