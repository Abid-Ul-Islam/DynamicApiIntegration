using System.Security;
using System.Text;
using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>
/// Renders templates in a single pass: placeholder syntax inside a substituted value is output literally and never
/// evaluated. Every value is escaped for its <see cref="TemplateContext"/>.
/// </summary>
public sealed class TokenTemplateEngine : ITemplateEngine
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> GetReferencedTokens(string? template) =>
        TemplateParser.Parse(template).Placeholders
            .SelectMany(p => Prefixes(p.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <inheritdoc />
    public RenderResult Render(string? template, TemplateContext context, TokenSet tokens, TemplateRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        options ??= new TemplateRenderOptions();
        var parsed = TemplateParser.Parse(template);

        var text = new StringBuilder();
        var redacted = new StringBuilder();
        var missing = new List<string>();
        var containsSensitive = false;
        var json = new JsonStringTracker();

        foreach (var segment in parsed.Segments)
        {
            if (segment is LiteralSegment literal)
            {
                Append(literal.Text, literal.Text);
                if (context == TemplateContext.Json)
                {
                    json.Advance(literal.Text);
                }

                continue;
            }

            var placeholder = (PlaceholderSegment)segment;
            if (placeholder.Path.Count > options.MaxPathDepth)
            {
                throw new TokenResolutionException(
                    $"Token path '{placeholder.PathText}' has {placeholder.Path.Count} parts; the limit is {options.MaxPathDepth}.");
            }

            if (!TokenPathWalker.TryResolve(tokens, placeholder.Path, out var value, out var isSensitive))
            {
                missing.Add(placeholder.PathText);
                switch (options.MissingTokenBehavior)
                {
                    case MissingTokenBehavior.LeaveAsIs:
                        Append(placeholder.Raw, placeholder.Raw);
                        break;
                    case MissingTokenBehavior.ReplaceWithEmpty:
                        var empty = context == TemplateContext.Json && !json.InString ? "null" : string.Empty;
                        Append(empty, empty);
                        break;
                }

                continue;
            }

            var rendered = Escape(value, placeholder, context, json.InString);
            containsSensitive |= isSensitive;
            Append(rendered, isSensitive ? RedactedForm(context, json.InString) : rendered);
        }

        if (missing.Count > 0 && options.MissingTokenBehavior == MissingTokenBehavior.Throw)
        {
            var names = missing.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            throw new TokenResolutionException($"Unresolved tokens: {string.Join(", ", names)}.", names);
        }

        var output = text.ToString();
        if (context == TemplateContext.Path)
        {
            RejectDotSegments(output);
        }

        return new RenderResult(output, redacted.ToString(), missing, containsSensitive);

        void Append(string value, string logged)
        {
            if (text.Length + value.Length > options.MaxRenderedLength)
            {
                throw new TokenResolutionException($"Rendered output exceeds the limit of {options.MaxRenderedLength} characters.");
            }

            text.Append(value);
            redacted.Append(logged);
        }
    }

    private static string Escape(object? value, PlaceholderSegment placeholder, TemplateContext context, bool inJsonString)
    {
        if (context == TemplateContext.Json && !inJsonString)
        {
            return TokenValueFormatter.FormatJsonValue(value, placeholder.Format, placeholder.PathText);
        }

        var text = TokenValueFormatter.Format(value, placeholder.Format, placeholder.PathText) ?? string.Empty;
        switch (context)
        {
            case TemplateContext.Path:
            case TemplateContext.Query:
                // RFC 3986: only unreserved characters stay; '/', '?', '#', '@', '&', '=', '%' and the rest are encoded.
                return Uri.EscapeDataString(text);
            case TemplateContext.Json:
                var encoded = JsonSerializer.Serialize(text, TokenValueFormatter.JsonOptions);
                return encoded[1..^1];
            case TemplateContext.Xml:
                return SecurityElement.Escape(text);
            case TemplateContext.Header:
                if (text.Any(c => char.IsControl(c) && c != '\t'))
                {
                    throw new EndpointConfigurationException(
                        $"Token '{placeholder.PathText}' would put a control character into a header value.");
                }

                return text;
            default:
                return text;
        }
    }

    private static string RedactedForm(TemplateContext context, bool inJsonString) =>
        context == TemplateContext.Json && !inJsonString ? "\"" + Redaction.Marker + "\"" : Redaction.Marker;

    /// <summary>A rendered path must not contain "." or ".." segments, which would move the request up the URL tree.</summary>
    private static void RejectDotSegments(string path)
    {
        var pathOnly = path.Split('?', '#')[0];
        foreach (var segment in pathOnly.Split('/'))
        {
            var decoded = Uri.UnescapeDataString(segment);
            if (decoded is "." or "..")
            {
                throw new TokenResolutionException("The rendered path contains a '.' or '..' segment.");
            }
        }
    }

    private static IEnumerable<string> Prefixes(IReadOnlyList<TokenPathPart> path)
    {
        var names = path.TakeWhile(p => p.Name is not null).Select(p => p.Name!).ToList();
        for (var length = 1; length <= names.Count; length++)
        {
            yield return string.Join('.', names.Take(length));
        }
    }

    /// <summary>Tracks whether the end of the literal text so far is inside a JSON string literal.</summary>
    private struct JsonStringTracker
    {
        private bool _escaped;

        public bool InString { get; private set; }

        public void Advance(string literal)
        {
            foreach (var c in literal)
            {
                if (!InString)
                {
                    InString = c == '"';
                }
                else if (_escaped)
                {
                    _escaped = false;
                }
                else if (c == '\\')
                {
                    _escaped = true;
                }
                else if (c == '"')
                {
                    InString = false;
                }
            }
        }
    }
}
