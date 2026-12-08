using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Abstractions;

/// <summary>Renders <c>{{Token}}</c> templates in one pass, escaping values for their context.</summary>
public interface ITemplateEngine
{
    /// <summary>Renders a template.</summary>
    /// <param name="template">The template; null renders as empty.</param>
    /// <param name="context">Where the output goes, which decides escaping.</param>
    /// <param name="tokens">The token values.</param>
    /// <param name="options">Behavior and limits; defaults when null.</param>
    /// <exception cref="Exceptions.TokenResolutionException">A token is missing (with <c>Throw</c>), badly formatted, or a limit was exceeded.</exception>
    /// <exception cref="Exceptions.EndpointConfigurationException">The template is malformed, or a header value would contain a control character.</exception>
    RenderResult Render(string? template, TemplateContext context, TokenSet tokens, TemplateRenderOptions? options = null);

    /// <summary>The root token names a template references.</summary>
    /// <param name="template">The template.</param>
    IReadOnlyCollection<string> GetReferencedTokens(string? template);
}
