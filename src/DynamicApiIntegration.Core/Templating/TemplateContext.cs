namespace DynamicApiIntegration.Core.Templating;

/// <summary>Where a template's output goes, which decides how substituted values are escaped.</summary>
public enum TemplateContext
{
    /// <summary>A relative URL path: each value is percent-encoded as a single path segment.</summary>
    Path = 0,

    /// <summary>A query string (or form-encoded body): each value is percent-encoded as a query component.</summary>
    Query = 1,

    /// <summary>A JSON body: values inside string literals are JSON-string escaped; bare values are serialized as JSON values.</summary>
    Json = 2,

    /// <summary>An XML body: values are XML-escaped.</summary>
    Xml = 3,

    /// <summary>A header value: values are inserted as-is, and a value containing a control character is rejected.</summary>
    Header = 4,

    /// <summary>Any other body: values are inserted as-is.</summary>
    Raw = 5,
}

/// <summary>Chooses the template context for a request body.</summary>
public static class TemplateContexts
{
    /// <summary>Returns the body context for a content type.</summary>
    /// <param name="contentType">The content type, for example <c>application/json; charset=utf-8</c>.</param>
    public static TemplateContext ForContentType(string? contentType)
    {
        var mediaType = (contentType ?? string.Empty).Split(';')[0].Trim();
        if (mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
        {
            return TemplateContext.Json;
        }

        if (mediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            return TemplateContext.Query;
        }

        if (mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("text/xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase))
        {
            return TemplateContext.Xml;
        }

        return TemplateContext.Raw;
    }
}
