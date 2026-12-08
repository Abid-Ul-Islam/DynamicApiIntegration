using System.Globalization;
using System.Text;
using DynamicApiIntegration.Core.Exceptions;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>
/// Parses templates in one left-to-right pass. Grammar of a placeholder:
/// <c>{{ name ( "." name | "[" digits "]" )* ( ":" format )? }}</c>, where a name is a letter or underscore followed
/// by letters, digits, underscores or hyphens. Extra leading braces (<c>{{{X}}}</c>) are literal. A lone <c>}}</c>
/// is literal.
/// </summary>
public static class TemplateParser
{
    /// <summary>Parses a template, throwing on malformed placeholder syntax.</summary>
    /// <param name="template">The template; null is treated as empty.</param>
    /// <exception cref="EndpointConfigurationException">A placeholder is malformed.</exception>
    public static ParsedTemplate Parse(string? template)
    {
        if (!TryParse(template, out var parsed, out var error))
        {
            throw new EndpointConfigurationException(error!);
        }

        return parsed;
    }

    /// <summary>Parses a template.</summary>
    /// <param name="template">The template; null is treated as empty.</param>
    /// <param name="parsed">The parsed template.</param>
    /// <param name="error">Why parsing failed, or null.</param>
    public static bool TryParse(string? template, out ParsedTemplate parsed, out string? error)
    {
        parsed = new ParsedTemplate([]);
        error = null;
        if (string.IsNullOrEmpty(template))
        {
            return true;
        }

        var segments = new List<TemplateSegment>();
        var literal = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            var open = template.IndexOf("{{", i, StringComparison.Ordinal);
            if (open < 0)
            {
                literal.Append(template, i, template.Length - i);
                break;
            }

            // "{{{X}}}": every brace before the last "{{" is literal text.
            while (open + 2 < template.Length && template[open + 2] == '{')
            {
                open++;
            }

            literal.Append(template, i, open - i);
            var close = template.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                error = $"Unclosed placeholder at position {open}.";
                return false;
            }

            var raw = template.Substring(open, close + 2 - open);
            if (!TryParsePlaceholder(raw, out var placeholder, out var placeholderError))
            {
                error = $"Invalid placeholder '{raw}' at position {open}: {placeholderError}";
                return false;
            }

            if (literal.Length > 0)
            {
                segments.Add(new LiteralSegment(literal.ToString()));
                literal.Clear();
            }

            segments.Add(placeholder);
            i = close + 2;
        }

        if (literal.Length > 0)
        {
            segments.Add(new LiteralSegment(literal.ToString()));
        }

        parsed = new ParsedTemplate(segments);
        return true;
    }

    private static bool TryParsePlaceholder(string raw, out PlaceholderSegment placeholder, out string? error)
    {
        placeholder = null!;
        var body = raw[2..^2];
        string? format = null;
        var colon = body.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            format = body[(colon + 1)..].Trim();
            body = body[..colon];
            if (format.Length == 0)
            {
                error = "the format specifier after ':' is empty.";
                return false;
            }
        }

        body = body.Trim();
        var parts = new List<TokenPathPart>();
        var p = 0;
        while (true)
        {
            if (!TryReadName(body, ref p, out var name))
            {
                error = parts.Count == 0 ? "expected a token name." : "expected a name after '.'.";
                return false;
            }

            parts.Add(new TokenPathPart(name, null));
            while (p < body.Length && body[p] == '[')
            {
                var end = body.IndexOf(']', p);
                if (end < 0 || !int.TryParse(body.AsSpan(p + 1, end - p - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    error = "an indexer must be a non-negative integer in brackets.";
                    return false;
                }

                parts.Add(new TokenPathPart(null, index));
                p = end + 1;
            }

            if (p == body.Length)
            {
                break;
            }

            if (body[p] != '.')
            {
                error = $"unexpected character '{body[p]}'.";
                return false;
            }

            p++;
        }

        placeholder = new PlaceholderSegment(raw, parts, format);
        error = null;
        return true;
    }

    private static bool TryReadName(string body, ref int p, out string name)
    {
        var start = p;
        if (p < body.Length && (char.IsAsciiLetter(body[p]) || body[p] == '_'))
        {
            p++;
            while (p < body.Length && (char.IsAsciiLetterOrDigit(body[p]) || body[p] is '_' or '-'))
            {
                p++;
            }
        }

        name = body[start..p];
        return name.Length > 0;
    }
}
