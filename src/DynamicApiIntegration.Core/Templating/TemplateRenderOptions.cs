using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>Rendering behavior and limits.</summary>
public sealed class TemplateRenderOptions
{
    /// <summary>What to do with unresolved placeholders. Default <see cref="MissingTokenBehavior.Throw"/>.</summary>
    public MissingTokenBehavior MissingTokenBehavior { get; set; } = MissingTokenBehavior.Throw;

    /// <summary>The maximum rendered length in characters. Default 1,048,576 (1 MB of ASCII).</summary>
    public int MaxRenderedLength { get; set; } = 1024 * 1024;

    /// <summary>The maximum number of parts in a token path (names plus indexers). Default 16.</summary>
    public int MaxPathDepth { get; set; } = 16;
}

/// <summary>The output of rendering one template.</summary>
/// <param name="Text">The rendered text, to send.</param>
/// <param name="RedactedText">The rendered text with every sensitive value replaced by <see cref="Redaction.Marker"/>, to log.</param>
/// <param name="MissingTokens">Paths of placeholders that could not be resolved.</param>
/// <param name="ContainsSensitiveValues">Whether any sensitive value was substituted.</param>
public sealed record RenderResult(string Text, string RedactedText, IReadOnlyList<string> MissingTokens, bool ContainsSensitiveValues);
