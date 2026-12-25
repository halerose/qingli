using System.Text.Json;
using System.Text.RegularExpressions;

internal static class LocalizationTests
{
    public static void Run(Action<string, bool> check)
    {
        string root = FindRepositoryRoot();
        string catalogPath = Path.Combine(root, "Utilities", "Strings.zh-Hans.json");
        Dictionary<string, string> catalog;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(catalogPath));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                check("Chinese localization catalog is a JSON object", false);
                return;
            }

            var exactKeys = new HashSet<string>(StringComparer.Ordinal);
            var foldedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exactDuplicates = new List<string>();
            var caseOnlyDuplicates = new List<string>();
            catalog = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!exactKeys.Add(property.Name)) exactDuplicates.Add(property.Name);
                else if (!foldedKeys.Add(property.Name)) caseOnlyDuplicates.Add(property.Name);

                if (property.Value.ValueKind == JsonValueKind.String)
                    catalog[property.Name] = property.Value.GetString() ?? "";
                else
                    catalog[property.Name] = "";
            }

            check("Chinese localization catalog is valid JSON", true);
            check(exactDuplicates.Count == 0
                ? "Chinese localization catalog has no duplicate keys"
                : "Chinese localization catalog has no duplicate keys: " + string.Join(", ", exactDuplicates),
                exactDuplicates.Count == 0);
            check(caseOnlyDuplicates.Count == 0
                ? "Chinese localization catalog has no keys that differ only by case"
                : "Chinese localization catalog has no keys that differ only by case: " + string.Join(", ", caseOnlyDuplicates),
                caseOnlyDuplicates.Count == 0);
        }
        catch (Exception ex)
        {
            check("Chinese localization catalog is valid JSON: " + ex.Message, false);
            check("Chinese localization catalog has no duplicate keys", false);
            check("Chinese localization catalog has no keys that differ only by case", false);
            check("Every source localization key has a non-empty Chinese translation", false);
            return;
        }

        var scan = SourceLocalizationScanner.Scan(root);
        var missing = scan.Keys
            .Where(key => !catalog.TryGetValue(key, out var translation) || string.IsNullOrWhiteSpace(translation))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
        var details = new List<string>();
        if (missing.Length > 0) details.Add("missing or empty: " + string.Join(" | ", missing));
        if (scan.Unsupported.Count > 0) details.Add("unsupported call: " + string.Join(" | ", scan.Unsupported));
        check($"All {scan.Dynamic.Count} data-driven localization calls use reviewed source expressions", scan.Unsupported.Count == 0);
        check(details.Count == 0
            ? $"All {scan.Keys.Count} source localization keys have non-empty Chinese translations"
            : "Every source localization key has a non-empty Chinese translation (" + string.Join("; ", details) + ")",
            details.Count == 0);
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PurgeWin.csproj"))
                    && File.Exists(Path.Combine(directory.FullName, "Utilities", "Strings.zh-Hans.json")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository root for localization checks.");
    }

    private sealed record ScanResult(List<string> Keys, List<string> Dynamic, List<string> Unsupported);

    private static class SourceLocalizationScanner
    {
        public static ScanResult Scan(string root)
        {
            var result = new ScanResult([], [], []);
            foreach (string file in EnumerateApplicationSources(root))
            {
                string source = File.ReadAllText(file);
                ScanFile(source, Path.GetRelativePath(root, file), result);
            }
            return result;
        }

        private static IEnumerable<string> EnumerateApplicationSources(string root)
        {
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Tests", "bin", "obj", "artifacts", ".git"
            };
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                foreach (string child in Directory.EnumerateDirectories(directory))
                    if (!excluded.Contains(Path.GetFileName(child))) pending.Push(child);
                foreach (string file in Directory.EnumerateFiles(directory, "*.cs"))
                    yield return file;
            }
        }

        private static void ScanFile(string source, string relativePath, ScanResult result)
        {
            for (int i = 0; i < source.Length;)
            {
                if (TrySkipComment(source, ref i)) continue;
                if (TryReadString(source, i, out _, out int stringEnd))
                {
                    i = stringEnd;
                    continue;
                }
                if (source[i] == '\'')
                {
                    i = SkipCharacterLiteral(source, i);
                    continue;
                }

                if (!IsIdentifierStart(source[i])) { i++; continue; }
                int identifierStart = i++;
                while (i < source.Length && IsIdentifierPart(source[i])) i++;
                if (!source.AsSpan(identifierStart, i - identifierStart).SequenceEqual("Loc")) continue;

                int cursor = SkipWhitespace(source, i);
                if (cursor >= source.Length || source[cursor++] != '.') continue;
                cursor = SkipWhitespace(source, cursor);
                int methodStart = cursor;
                while (cursor < source.Length && IsIdentifierPart(source[cursor])) cursor++;
                string method = source[methodStart..cursor];
                if (method is not ("T" or "Format")) continue;
                cursor = SkipWhitespace(source, cursor);
                if (cursor >= source.Length || source[cursor] != '(') continue;

                if (!TryReadArguments(source, cursor, out var arguments, out int callEnd))
                {
                    result.Unsupported.Add($"{relativePath}: could not parse Loc.{method} call");
                    i = cursor + 1;
                    continue;
                }

                if (arguments.Count == 2)
                {
                    var englishArgument = arguments[1];
                    int englishIndex = SkipWhitespace(source, englishArgument.Start);
                    if (TryReadString(source, englishIndex, out var literal, out int end)
                        && SkipWhitespace(source, end) == englishArgument.End)
                    {
                        if (method == "Format" && !literal.Interpolated)
                            result.Unsupported.Add($"{relativePath}: Loc.Format English key is not interpolated");
                        else
                            result.Keys.Add(literal.Value);
                    }
                    else
                    {
                        string expression = Regex.Replace(source[englishArgument.Start..englishArgument.End], @"\s+", " ").Trim();
                        if (method == "T" && IsReviewedDynamicExpression(expression))
                            result.Dynamic.Add($"{relativePath}: {expression}");
                        else
                            result.Unsupported.Add($"{relativePath}: Loc.{method} English argument is not a single string literal: {expression}");
                    }
                }
                i = callEnd;
            }
        }

        private sealed record StringLiteral(string Value, bool Interpolated);

        private static bool TryReadString(string source, int start, out StringLiteral literal, out int end)
        {
            literal = new StringLiteral("", false);
            end = start;
            int cursor = start;
            bool interpolated = false, verbatim = false;
            if (cursor < source.Length && source[cursor] == '$')
            {
                interpolated = true;
                cursor++;
                if (cursor < source.Length && source[cursor] == '@') { verbatim = true; cursor++; }
            }
            else if (cursor < source.Length && source[cursor] == '@')
            {
                verbatim = true;
                cursor++;
                if (cursor < source.Length && source[cursor] == '$') { interpolated = true; cursor++; }
            }
            if (cursor >= source.Length || source[cursor] != '"') return false;
            cursor++;

            var value = new System.Text.StringBuilder();
            int holeIndex = 0;
            while (cursor < source.Length)
            {
                char current = source[cursor];
                if (current == '"')
                {
                    if (verbatim && cursor + 1 < source.Length && source[cursor + 1] == '"')
                    {
                        value.Append('"');
                        cursor += 2;
                        continue;
                    }
                    end = cursor + 1;
                    literal = new StringLiteral(value.ToString(), interpolated);
                    return true;
                }

                if (!verbatim && current == '\\')
                {
                    if (cursor + 1 >= source.Length) return false;
                    if (interpolated)
                    {
                        value.Append(source, cursor, 2);
                    }
                    else
                    {
                        value.Append(DecodeEscape(source, ref cursor));
                        continue;
                    }
                    cursor += 2;
                    continue;
                }

                if (interpolated && current == '{')
                {
                    if (cursor + 1 < source.Length && source[cursor + 1] == '{')
                    {
                        value.Append("{{");
                        cursor += 2;
                        continue;
                    }
                    if (!TryFindInterpolationEnd(source, cursor + 1, out int close)) return false;
                    value.Append(FormatHole(source[(cursor + 1)..close], holeIndex++));
                    cursor = close + 1;
                    continue;
                }
                if (interpolated && current == '}' && cursor + 1 < source.Length && source[cursor + 1] == '}')
                {
                    value.Append("}}");
                    cursor += 2;
                    continue;
                }

                value.Append(current);
                cursor++;
            }
            return false;
        }

        private static string FormatHole(string expression, int index)
        {
            int nested = 0, conditionals = 0, formatStart = -1, alignmentStart = -1;
            for (int i = 0; i < expression.Length; i++)
            {
                char current = expression[i];
                if (current == '"' || current == '\'')
                {
                    char quote = current;
                    i++;
                    while (i < expression.Length)
                    {
                        if (expression[i] == '\\') { i++; }
                        else if (expression[i] == quote) break;
                        i++;
                    }
                    continue;
                }
                if (current is '(' or '[' or '{') { nested++; continue; }
                if (current is ')' or ']' or '}') { nested--; continue; }
                if (nested != 0) continue;
                if (current == '?' && (i + 1 >= expression.Length || expression[i + 1] is not ('?' or '.'))) conditionals++;
                else if (current == ':' && (i == 0 || expression[i - 1] != '?'))
                {
                    if (conditionals > 0) conditionals--;
                    else if (formatStart < 0) formatStart = i;
                }
                else if (current == ',' && alignmentStart < 0 && formatStart < 0) alignmentStart = i;
            }

            string alignment = alignmentStart >= 0
                ? "," + expression[(alignmentStart + 1)..(formatStart >= 0 ? formatStart : expression.Length)].Trim()
                : "";
            string format = formatStart >= 0 ? ":" + expression[(formatStart + 1)..] : "";
            return "{" + index + alignment + format + "}";
        }

        private static string DecodeEscape(string source, ref int cursor)
        {
            int start = cursor++;
            char escaped = source[cursor++];
            string simple = escaped switch
            {
                '\\' => "\\", '"' => "\"", '\'' => "'", '0' => "\0", 'a' => "\a", 'b' => "\b",
                'f' => "\f", 'n' => "\n", 'r' => "\r", 't' => "\t", 'v' => "\v", _ => ""
            };
            if (simple.Length > 0) return simple;
            if (escaped is 'u' or 'U' or 'x')
            {
                int digits = escaped == 'u' ? 4 : escaped == 'U' ? 8 : 4;
                int available = Math.Min(digits, source.Length - cursor);
                if (escaped == 'x')
                {
                    available = 0;
                    while (available < 4 && cursor + available < source.Length && Uri.IsHexDigit(source[cursor + available])) available++;
                    if (available == 0) throw new FormatException("Invalid C# hexadecimal string escape.");
                }
                string hex = source.Substring(cursor, available);
                cursor += available;
                int codePoint = Convert.ToInt32(hex, 16);
                return char.ConvertFromUtf32(codePoint);
            }
            throw new FormatException($"Unsupported C# string escape at source offset {start}.");
        }

        private static bool TryFindInterpolationEnd(string source, int start, out int close)
        {
            int depth = 1;
            for (int cursor = start; cursor < source.Length;)
            {
                if (TrySkipComment(source, ref cursor)) continue;
                if (TryReadString(source, cursor, out _, out int stringEnd)) { cursor = stringEnd; continue; }
                if (source[cursor] == '\'') { cursor = SkipCharacterLiteral(source, cursor); continue; }
                if (source[cursor] == '{') depth++;
                else if (source[cursor] == '}' && --depth == 0) { close = cursor; return true; }
                cursor++;
            }
            close = source.Length;
            return false;
        }

        private static bool TryReadArguments(string source, int open, out List<(int Start, int End)> arguments, out int callEnd)
        {
            arguments = [];
            callEnd = open + 1;
            int argumentStart = open + 1, parentheses = 0, brackets = 0, braces = 0;
            for (int cursor = open + 1; cursor < source.Length;)
            {
                if (TrySkipComment(source, ref cursor)) continue;
                if (TryReadString(source, cursor, out _, out int stringEnd)) { cursor = stringEnd; continue; }
                if (source[cursor] == '\'') { cursor = SkipCharacterLiteral(source, cursor); continue; }

                char current = source[cursor];
                if (current == '(') parentheses++;
                else if (current == ')')
                {
                    if (parentheses == 0 && brackets == 0 && braces == 0)
                    {
                        int end = SkipWhitespaceBackward(source, cursor - 1, argumentStart);
                        if (end > argumentStart || arguments.Count > 0)
                            arguments.Add((argumentStart, end));
                        callEnd = cursor + 1;
                        return true;
                    }
                    parentheses--;
                }
                else if (current == '[') brackets++;
                else if (current == ']') brackets--;
                else if (current == '{') braces++;
                else if (current == '}') braces--;
                else if (current == ',' && parentheses == 0 && brackets == 0 && braces == 0)
                {
                    arguments.Add((argumentStart, SkipWhitespaceBackward(source, cursor - 1, argumentStart)));
                    argumentStart = cursor + 1;
                }
                cursor++;
            }
            return false;
        }

        private static bool TrySkipComment(string source, ref int cursor)
        {
            if (cursor + 1 >= source.Length || source[cursor] != '/') return false;
            if (source[cursor + 1] == '/')
            {
                cursor += 2;
                while (cursor < source.Length && source[cursor] is not ('\r' or '\n')) cursor++;
                return true;
            }
            if (source[cursor + 1] == '*')
            {
                cursor += 2;
                while (cursor + 1 < source.Length && !(source[cursor] == '*' && source[cursor + 1] == '/')) cursor++;
                cursor = Math.Min(source.Length, cursor + 2);
                return true;
            }
            return false;
        }

        private static int SkipCharacterLiteral(string source, int start)
        {
            int cursor = start + 1;
            while (cursor < source.Length)
            {
                if (source[cursor] == '\\') cursor += Math.Min(2, source.Length - cursor);
                else if (source[cursor++] == '\'') break;
            }
            return cursor;
        }

        private static int SkipWhitespace(string source, int cursor)
        {
            while (cursor < source.Length && char.IsWhiteSpace(source[cursor])) cursor++;
            return cursor;
        }

        private static int SkipWhitespaceBackward(string source, int cursor, int lowerBound)
        {
            while (cursor >= lowerBound && char.IsWhiteSpace(source[cursor])) cursor--;
            return cursor + 1;
        }

        private static bool IsIdentifierStart(char value) => char.IsLetter(value) || value == '_';
        private static bool IsIdentifierPart(char value) => char.IsLetterOrDigit(value) || value == '_';

        private static bool IsReviewedDynamicExpression(string expression) => expression is
            "a.OneEn" or "a.ManyEn" or "english" or
            "ExplanationEn ?? _explanationFr" or
            "FolderDisplayEn ?? _folderFr" or
            "SpecialLabelEn ?? _specialLabelFr" or
            "SpecialExplanationEn ?? _specialExplanationFr" or
            "ActionHintEn ?? ActionHint" or
            "DescriptionEn ?? Description" or
            "string.IsNullOrWhiteSpace(DisplayNameEn) ? DisplayNameFr : DisplayNameEn" or
            "string.IsNullOrWhiteSpace(ExplanationEn) ? ExplanationFr : ExplanationEn" or
            "string.IsNullOrWhiteSpace(ManualStepsEn) ? ManualStepsFr : ManualStepsEn" or
            "string.IsNullOrWhiteSpace(ManualImpactEn) ? ManualImpactFr : ManualImpactEn" or
            "TitleEn" or "DescriptionEn" or "LastResultEn";
    }
}
