namespace DynamicApiIntegration.Core.Templating;

/// <summary>One step of a token path: a name (<c>Customer</c>) or an indexer (<c>[0]</c>).</summary>
/// <param name="Name">The member name, or null for an indexer.</param>
/// <param name="Index">The index, or null for a name.</param>
public readonly record struct TokenPathPart(string? Name, int? Index)
{
    /// <inheritdoc />
    public override string ToString() => Name ?? $"[{Index}]";
}

/// <summary>A piece of a parsed template.</summary>
public abstract record TemplateSegment;

/// <summary>Literal template text, output unchanged.</summary>
/// <param name="Text">The text.</param>
public sealed record LiteralSegment(string Text) : TemplateSegment;

/// <summary>A <c>{{Path:Format}}</c> placeholder.</summary>
/// <param name="Raw">The original placeholder text including braces, output as-is when left unresolved.</param>
/// <param name="Path">The token path.</param>
/// <param name="Format">The format specifier, or null.</param>
public sealed record PlaceholderSegment(string Raw, IReadOnlyList<TokenPathPart> Path, string? Format) : TemplateSegment
{
    /// <summary>The path as written, without format, for example <c>Items[0].Sku</c>.</summary>
    public string PathText { get; } = BuildPathText(Path);

    /// <summary>The first name of the path, which names the token.</summary>
    public string RootName => Path[0].Name!;

    private static string BuildPathText(IReadOnlyList<TokenPathPart> path)
    {
        var text = new System.Text.StringBuilder();
        foreach (var part in path)
        {
            if (part.Name is not null)
            {
                if (text.Length > 0)
                {
                    text.Append('.');
                }

                text.Append(part.Name);
            }
            else
            {
                text.Append('[').Append(part.Index!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(']');
            }
        }

        return text.ToString();
    }
}

/// <summary>A template split into literal text and placeholders.</summary>
/// <param name="Segments">The segments, in order.</param>
public sealed record ParsedTemplate(IReadOnlyList<TemplateSegment> Segments)
{
    /// <summary>The placeholders in the template.</summary>
    public IEnumerable<PlaceholderSegment> Placeholders => Segments.OfType<PlaceholderSegment>();
}
