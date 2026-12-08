namespace DynamicApiIntegration.Core.Models;

/// <summary>One extra request header, as stored in an <c>ExtraHeadersJson</c> field or passed at run time.</summary>
public sealed class HeaderEntry
{
    /// <summary>The header name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The header value. May contain <c>{{Token}}</c> placeholders, or a secret reference when <see cref="IsSecret"/> is set.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>When true, the value is resolved through the secret resolver and always redacted in logs.</summary>
    public bool IsSecret { get; set; }

    /// <summary>Whether this entry replaces or appends to earlier values of the same name. Default <see cref="HeaderMergeBehavior.Replace"/>.</summary>
    public HeaderMergeBehavior Behavior { get; set; } = HeaderMergeBehavior.Replace;
}
