using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Splitio.Services.Localhost
{
    internal sealed class LocalhostYamlParser
    {
        private readonly string[] _lines;
        private int _index;
        private int _rootIndent = -1;

        internal LocalhostYamlParser(string filePath)
        {
            _lines = File.ReadAllLines(filePath);
        }

        internal List<LocalhostYamlEntry> Parse()
        {
            var entries = new List<LocalhostYamlEntry>();
            ContentLine line;

            while (TryPeekContent(out line))
            {
                if (line.Content == "---")
                {
                    if (_rootIndent >= 0 || entries.Count > 0)
                    {
                        throw Error(line.Number, "multiple documents are not supported");
                    }

                    Consume(line);
                    continue;
                }

                if (line.Content == "...")
                {
                    Consume(line);
                    if (TryPeekContent(out line))
                    {
                        throw Error(line.Number, "content after the document end marker is not supported");
                    }

                    break;
                }

                if (_rootIndent < 0)
                {
                    _rootIndent = line.Indent;
                }

                if (line.Indent != _rootIndent)
                {
                    throw Error(line.Number, "expected a feature entry at the root indentation");
                }

                Consume(line);
                entries.Add(ParseEntry(line));
            }

            if (entries.Count == 0)
            {
                throw new FormatException("The localhost YAML file does not contain any feature definitions.");
            }

            return entries;
        }

        private LocalhostYamlEntry ParseEntry(ContentLine rootLine)
        {
            var featureName = ParseFeatureName(rootLine);
            var entry = new LocalhostYamlEntry { FeatureName = featureName };
            var propertyIndent = -1;
            var hasTreatment = false;
            var hasKeys = false;
            var hasConfig = false;
            ContentLine line;

            while (TryPeekContent(out line) && line.Indent > _rootIndent)
            {
                Consume(line);

                if (propertyIndent < 0)
                {
                    propertyIndent = line.Indent;
                }
                else if (line.Indent != propertyIndent)
                {
                    throw Error(line.Number, "unexpected property indentation");
                }

                var separator = FindKeyValueSeparator(line.Content);
                if (separator < 0)
                {
                    throw Error(line.Number, "expected a property name followed by ':'");
                }

                var propertyName = ParseScalar(line.Content.Substring(0, separator), line.Number, false);
                var value = line.Content.Substring(separator + 1).Trim();

                switch (propertyName)
                {
                    case "treatment":
                        if (hasTreatment)
                        {
                            throw Error(line.Number, "duplicate 'treatment' property");
                        }

                        entry.Treatment = ParseScalar(value, line.Number, false);
                        hasTreatment = true;
                        break;
                    case "keys":
                        if (hasKeys)
                        {
                            throw Error(line.Number, "duplicate 'keys' property");
                        }

                        entry.Keys = ParseKeys(value, line);
                        hasKeys = true;
                        break;
                    case "config":
                        if (hasConfig)
                        {
                            throw Error(line.Number, "duplicate 'config' property");
                        }

                        entry.Config = ParseConfig(value, line);
                        hasConfig = true;
                        break;
                    default:
                        throw Error(line.Number, $"unsupported property '{propertyName}'");
                }
            }

            if (!hasTreatment)
            {
                throw Error(rootLine.Number, $"feature '{featureName}' does not define a treatment");
            }

            return entry;
        }

        private string ParseFeatureName(ContentLine line)
        {
            if (line.Content.Length < 2 || line.Content[0] != '-' || !char.IsWhiteSpace(line.Content[1]))
            {
                throw Error(line.Number, "expected a root sequence entry such as '- feature_name:'");
            }

            var mapping = line.Content.Substring(1).Trim();
            var separator = FindKeyValueSeparator(mapping);
            if (separator < 0 || mapping.Substring(separator + 1).Trim().Length != 0)
            {
                throw Error(line.Number, "expected a feature name followed by ':' and nested properties");
            }

            return ParseScalar(mapping.Substring(0, separator), line.Number, false);
        }

        private List<string> ParseKeys(string value, ContentLine propertyLine)
        {
            if (value.Length == 0)
            {
                return ParseBlockKeys(propertyLine);
            }

            if (value[0] == '[')
            {
                return ParseFlowKeys(value, propertyLine.Number);
            }

            return new List<string> { ParseScalar(value, propertyLine.Number, false) };
        }

        private List<string> ParseBlockKeys(ContentLine propertyLine)
        {
            var keys = new List<string>();
            var keyIndent = -1;
            ContentLine line;

            while (TryPeekContent(out line) && (line.Indent > propertyLine.Indent || (line.Indent == propertyLine.Indent && IsSequenceEntry(line.Content))))
            {
                if (!IsSequenceEntry(line.Content))
                {
                    throw Error(line.Number, "expected a scalar key sequence entry");
                }

                if (keyIndent < 0)
                {
                    keyIndent = line.Indent;
                }
                else if (line.Indent != keyIndent)
                {
                    throw Error(line.Number, "unexpected key sequence indentation");
                }

                Consume(line);
                keys.Add(ParseScalar(line.Content.Substring(1), line.Number, false));
            }

            if (keys.Count == 0)
            {
                throw Error(propertyLine.Number, "'keys' must be a scalar, an inline list, or a block list");
            }

            return keys;
        }

        private List<string> ParseFlowKeys(string value, int lineNumber)
        {
            var keys = new List<string>();
            var item = new StringBuilder();
            var inSingleQuotes = false;
            var inDoubleQuotes = false;
            var escaped = false;
            var lastWasComma = false;

            for (var i = 1; i < value.Length; i++)
            {
                var current = value[i];

                if (inDoubleQuotes)
                {
                    item.Append(current);
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (current == '\\')
                    {
                        escaped = true;
                    }
                    else if (current == '"')
                    {
                        inDoubleQuotes = false;
                    }

                    continue;
                }

                if (inSingleQuotes)
                {
                    item.Append(current);
                    if (current == '\'')
                    {
                        if (i + 1 < value.Length && value[i + 1] == '\'')
                        {
                            item.Append(value[++i]);
                        }
                        else
                        {
                            inSingleQuotes = false;
                        }
                    }

                    continue;
                }

                if ((current == '"' || current == '\'') && CanStartQuotedScalar(value, i))
                {
                    item.Append(current);
                    inDoubleQuotes = current == '"';
                    inSingleQuotes = current == '\'';
                    lastWasComma = false;
                    continue;
                }

                if (current == '[' || current == '{' || current == '}')
                {
                    throw Error(lineNumber, "nested collections are not supported for 'keys'");
                }

                if (current == ',')
                {
                    keys.Add(ParseFlowKeyScalar(item.ToString(), lineNumber));
                    item.Clear();
                    lastWasComma = true;
                    continue;
                }

                if (current == ']')
                {
                    var finalItem = item.ToString();
                    if (finalItem.Trim().Length > 0)
                    {
                        keys.Add(ParseFlowKeyScalar(finalItem, lineNumber));
                    }
                    else if (lastWasComma)
                    {
                        lastWasComma = false;
                    }
                    else if (keys.Count > 0)
                    {
                        throw Error(lineNumber, "empty key in inline list");
                    }

                    if (value.Substring(i + 1).Trim().Length != 0)
                    {
                        throw Error(lineNumber, "unexpected content after the inline key list");
                    }

                    return keys;
                }

                item.Append(current);
                if (!char.IsWhiteSpace(current))
                {
                    lastWasComma = false;
                }
            }

            throw Error(lineNumber, "unterminated inline key list");
        }

        private string ParseFlowKeyScalar(string value, int lineNumber)
        {
            if (FindKeyValueSeparator(value) >= 0)
            {
                throw Error(lineNumber, "nested mappings are not supported for 'keys'");
            }

            return ParseScalar(value, lineNumber, false);
        }

        private string ParseConfig(string value, ContentLine propertyLine)
        {
            if (value.Length == 0)
            {
                return null;
            }

            char style;
            char chomping;
            if (TryParseBlockScalarHeader(value, out style, out chomping))
            {
                return ParseBlockScalar(propertyLine.Indent, style, chomping);
            }

            return ParseScalar(value, propertyLine.Number, true);
        }

        private string ParseBlockScalar(int parentIndent, char style, char chomping)
        {
            var lines = new List<BlockScalarLine>();
            var contentIndent = -1;

            while (_index < _lines.Length)
            {
                var raw = _lines[_index];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    lines.Add(new BlockScalarLine(string.Empty, false));
                    _index++;
                    continue;
                }

                var indent = CountLeadingSpaces(raw);
                if (indent <= parentIndent)
                {
                    break;
                }

                if (contentIndent < 0)
                {
                    contentIndent = indent;
                }
                else if (indent < contentIndent)
                {
                    break;
                }

                lines.Add(new BlockScalarLine(raw.Substring(contentIndent), indent > contentIndent));
                _index++;
            }

            var value = style == '|' ? BuildLiteral(lines) : BuildFolded(lines);
            return ApplyChomping(value, chomping);
        }

        private static string BuildLiteral(List<BlockScalarLine> lines)
        {
            var result = new StringBuilder();
            foreach (var line in lines)
            {
                result.Append(line.Text).Append('\n');
            }

            return result.ToString();
        }

        private static string BuildFolded(List<BlockScalarLine> lines)
        {
            var result = new StringBuilder();

            for (var i = 0; i < lines.Count; i++)
            {
                var current = lines[i];
                result.Append(current.Text);

                if (i == lines.Count - 1)
                {
                    result.Append('\n');
                    continue;
                }

                var next = lines[i + 1];
                var currentBlank = current.Text.Length == 0;
                var nextBlank = next.Text.Length == 0;

                if (!currentBlank && !nextBlank && !current.MoreIndented && !next.MoreIndented)
                {
                    result.Append(' ');
                }
                else if (currentBlank && !nextBlank && i > 0 && !lines[i - 1].MoreIndented)
                {
                    continue;
                }
                else
                {
                    result.Append('\n');
                }
            }

            return result.ToString();
        }

        private static string ApplyChomping(string value, char chomping)
        {
            if (chomping == '+')
            {
                return value;
            }

            var trimmed = value.TrimEnd('\n');
            if (chomping == '-' || trimmed.Length == 0)
            {
                return trimmed;
            }

            return trimmed + "\n";
        }

        private static bool TryParseBlockScalarHeader(string value, out char style, out char chomping)
        {
            style = '\0';
            chomping = '\0';

            if (value.Length < 1 || value.Length > 2 || (value[0] != '|' && value[0] != '>'))
            {
                return false;
            }

            if (value.Length == 2 && value[1] != '-' && value[1] != '+')
            {
                return false;
            }

            style = value[0];
            chomping = value.Length == 2 ? value[1] : '\0';
            return true;
        }

        private string ParseScalar(string text, int lineNumber, bool allowEmpty)
        {
            text = text.Trim();
            if (text.Length == 0)
            {
                if (allowEmpty)
                {
                    return string.Empty;
                }

                throw Error(lineNumber, "expected a non-empty scalar value");
            }

            if (text[0] == '&' || text[0] == '*')
            {
                throw Error(lineNumber, "YAML anchors and aliases are not supported");
            }

            if (text[0] == '!' || text[0] == '{' || text[0] == '[' || text[0] == '|' || text[0] == '>')
            {
                throw Error(lineNumber, "expected a scalar value");
            }

            if (text[0] == '"')
            {
                return ParseDoubleQuoted(text, lineNumber);
            }

            if (text[0] == '\'')
            {
                return ParseSingleQuoted(text, lineNumber);
            }

            return text;
        }

        private string ParseDoubleQuoted(string text, int lineNumber)
        {
            var result = new StringBuilder();

            for (var i = 1; i < text.Length; i++)
            {
                var current = text[i];
                if (current == '"')
                {
                    if (i != text.Length - 1)
                    {
                        throw Error(lineNumber, "unexpected content after the quoted scalar");
                    }

                    return result.ToString();
                }

                if (current != '\\')
                {
                    result.Append(current);
                    continue;
                }

                if (++i >= text.Length)
                {
                    throw Error(lineNumber, "unterminated escape sequence");
                }

                var escaped = text[i];
                switch (escaped)
                {
                    case '0': result.Append('\0'); break;
                    case 'a': result.Append('\a'); break;
                    case 'b': result.Append('\b'); break;
                    case 't': result.Append('\t'); break;
                    case 'n': result.Append('\n'); break;
                    case 'v': result.Append('\v'); break;
                    case 'f': result.Append('\f'); break;
                    case 'r': result.Append('\r'); break;
                    case 'e': result.Append('\u001B'); break;
                    case ' ': result.Append(' '); break;
                    case '"': result.Append('"'); break;
                    case '/': result.Append('/'); break;
                    case '\\': result.Append('\\'); break;
                    case 'N': result.Append('\u0085'); break;
                    case '_': result.Append('\u00A0'); break;
                    case 'L': result.Append('\u2028'); break;
                    case 'P': result.Append('\u2029'); break;
                    case 'x': result.Append((char)ParseHexCodePoint(text, ref i, 2, lineNumber)); break;
                    case 'u': result.Append((char)ParseHexCodePoint(text, ref i, 4, lineNumber)); break;
                    case 'U':
                        var codePoint = ParseHexCodePoint(text, ref i, 8, lineNumber);
                        if (codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF))
                        {
                            throw Error(lineNumber, "invalid Unicode code point");
                        }

                        result.Append(char.ConvertFromUtf32((int)codePoint));
                        break;
                    default:
                        throw Error(lineNumber, $"unsupported escape sequence '\\{escaped}'");
                }
            }

            throw Error(lineNumber, "unterminated double-quoted scalar");
        }

        private static uint ParseHexCodePoint(string text, ref int index, int digits, int lineNumber)
        {
            if (index + digits >= text.Length)
            {
                throw Error(lineNumber, "incomplete hexadecimal escape sequence");
            }

            var value = text.Substring(index + 1, digits);
            index += digits;
            uint parsed;
            if (!uint.TryParse(value, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out parsed))
            {
                throw Error(lineNumber, "invalid hexadecimal escape sequence");
            }

            return parsed;
        }

        private string ParseSingleQuoted(string text, int lineNumber)
        {
            var result = new StringBuilder();

            for (var i = 1; i < text.Length; i++)
            {
                if (text[i] != '\'')
                {
                    result.Append(text[i]);
                    continue;
                }

                if (i + 1 < text.Length && text[i + 1] == '\'')
                {
                    result.Append('\'');
                    i++;
                    continue;
                }

                if (i != text.Length - 1)
                {
                    throw Error(lineNumber, "unexpected content after the quoted scalar");
                }

                return result.ToString();
            }

            throw Error(lineNumber, "unterminated single-quoted scalar");
        }

        private bool TryPeekContent(out ContentLine line)
        {
            for (var i = _index; i < _lines.Length; i++)
            {
                var content = StripComment(_lines[i]).TrimEnd();
                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                var indent = GetIndent(content, i + 1);
                line = new ContentLine(i, indent, content.Substring(indent));
                return true;
            }

            line = default(ContentLine);
            return false;
        }

        private void Consume(ContentLine line)
        {
            _index = line.Index + 1;
        }

        private static int CountLeadingSpaces(string line)
        {
            var indent = 0;
            while (indent < line.Length && line[indent] == ' ')
            {
                indent++;
            }

            return indent;
        }

        private static int GetIndent(string line, int lineNumber)
        {
            var indent = CountLeadingSpaces(line);

            if (indent < line.Length && line[indent] == '\t')
            {
                throw Error(lineNumber, "tabs cannot be used for indentation");
            }

            return indent;
        }

        private static string StripComment(string line)
        {
            var inSingleQuotes = false;
            var inDoubleQuotes = false;
            var escaped = false;

            for (var i = 0; i < line.Length; i++)
            {
                var current = line[i];
                if (inDoubleQuotes)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (current == '\\')
                    {
                        escaped = true;
                    }
                    else if (current == '"')
                    {
                        inDoubleQuotes = false;
                    }

                    continue;
                }

                if (inSingleQuotes)
                {
                    if (current == '\'')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '\'')
                        {
                            i++;
                        }
                        else
                        {
                            inSingleQuotes = false;
                        }
                    }

                    continue;
                }

                if ((current == '"' || current == '\'') && CanStartQuotedScalar(line, i))
                {
                    inDoubleQuotes = current == '"';
                    inSingleQuotes = current == '\'';
                }
                else if (current == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1])))
                {
                    return line.Substring(0, i);
                }
            }

            return line;
        }

        private static int FindKeyValueSeparator(string text)
        {
            var inSingleQuotes = false;
            var inDoubleQuotes = false;
            var escaped = false;

            for (var i = 0; i < text.Length; i++)
            {
                var current = text[i];
                if (inDoubleQuotes)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (current == '\\')
                    {
                        escaped = true;
                    }
                    else if (current == '"')
                    {
                        inDoubleQuotes = false;
                    }

                    continue;
                }

                if (inSingleQuotes)
                {
                    if (current == '\'')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\'')
                        {
                            i++;
                        }
                        else
                        {
                            inSingleQuotes = false;
                        }
                    }

                    continue;
                }

                if ((current == '"' || current == '\'') && CanStartQuotedScalar(text, i))
                {
                    inDoubleQuotes = current == '"';
                    inSingleQuotes = current == '\'';
                }
                else if (current == ':' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])))
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool IsSequenceEntry(string content)
        {
            return content.Length >= 2 && content[0] == '-' && char.IsWhiteSpace(content[1]);
        }

        private static bool CanStartQuotedScalar(string text, int quoteIndex)
        {
            var previous = quoteIndex - 1;
            while (previous >= 0 && char.IsWhiteSpace(text[previous]))
            {
                previous--;
            }

            if (previous < 0)
            {
                return true;
            }

            if (text[previous] == '[' || text[previous] == ',')
            {
                return true;
            }

            if (text[previous] == ':')
            {
                return previous + 1 < text.Length && char.IsWhiteSpace(text[previous + 1]);
            }

            if (text[previous] != '-' || previous + 1 >= text.Length || !char.IsWhiteSpace(text[previous + 1]))
            {
                return false;
            }

            var beforeDash = previous - 1;
            while (beforeDash >= 0 && char.IsWhiteSpace(text[beforeDash]))
            {
                beforeDash--;
            }

            return beforeDash < 0 || text[beforeDash] == '[' || text[beforeDash] == ',';
        }

        private static FormatException Error(int lineNumber, string message)
        {
            return new FormatException($"Invalid localhost YAML at line {lineNumber}: {message}.");
        }

        private struct ContentLine
        {
            internal ContentLine(int index, int indent, string content)
            {
                Index = index;
                Indent = indent;
                Content = content;
                Number = index + 1;
            }

            internal int Index { get; }
            internal int Indent { get; }
            internal int Number { get; }
            internal string Content { get; }
        }

        private struct BlockScalarLine
        {
            internal BlockScalarLine(string text, bool moreIndented)
            {
                Text = text;
                MoreIndented = moreIndented;
            }

            internal string Text { get; }
            internal bool MoreIndented { get; }
        }
    }

    internal sealed class LocalhostYamlEntry
    {
        internal string FeatureName { get; set; }
        internal string Treatment { get; set; }
        internal List<string> Keys { get; set; }
        internal string Config { get; set; }
    }
}
