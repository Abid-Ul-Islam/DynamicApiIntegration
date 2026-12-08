using System.Net.Http.Headers;
using System.Text;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>
/// A request rendered once per execution (URL, headers, body). Every attempt calls <see cref="CreateMessage"/> to get a
/// fresh <see cref="HttpRequestMessage"/>; messages are never reused between attempts or executions.
/// </summary>
public sealed class OutboundRequest
{
    private readonly MediaTypeHeaderValue? _contentType;

    private OutboundRequest(HttpMethod method, Uri uri, string? body, MediaTypeHeaderValue? contentType, HeaderBuildResult headers)
    {
        Method = method;
        Uri = uri;
        Body = body;
        _contentType = contentType;
        Headers = headers;
    }

    /// <summary>The HTTP method.</summary>
    public HttpMethod Method { get; }

    /// <summary>The final URL.</summary>
    public Uri Uri { get; }

    /// <summary>The body, or null when none is sent.</summary>
    public string? Body { get; }

    /// <summary>The body content type, or null when no body is sent.</summary>
    public string? ContentType => _contentType?.ToString();

    /// <summary>The merged headers.</summary>
    public HeaderBuildResult Headers { get; }

    /// <summary>Creates a request, applying the body rules.</summary>
    /// <param name="method">The method.</param>
    /// <param name="uri">The final URL.</param>
    /// <param name="body">The rendered payload; an empty payload sends no body.</param>
    /// <param name="contentType">The body content type.</param>
    /// <param name="headers">The merged headers.</param>
    /// <param name="allowBodyForGetAndDelete">Whether GET and DELETE may carry a body.</param>
    /// <exception cref="EndpointConfigurationException">A body is not allowed for the method, or the content type is invalid.</exception>
    public static OutboundRequest Create(HttpMethodType method, Uri uri, string? body, string contentType, HeaderBuildResult headers, bool allowBodyForGetAndDelete = false)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(headers);
        var httpMethod = method switch
        {
            HttpMethodType.Get => HttpMethod.Get,
            HttpMethodType.Post => HttpMethod.Post,
            HttpMethodType.Put => HttpMethod.Put,
            HttpMethodType.Patch => HttpMethod.Patch,
            HttpMethodType.Delete => HttpMethod.Delete,
            _ => throw new EndpointConfigurationException($"Unsupported HTTP method '{method}'."),
        };

        if (string.IsNullOrEmpty(body))
        {
            return new OutboundRequest(httpMethod, uri, null, null, headers);
        }

        if (method is HttpMethodType.Get or HttpMethodType.Delete && !allowBodyForGetAndDelete)
        {
            throw new EndpointConfigurationException($"A {method.ToString().ToUpperInvariant()} request cannot carry a body unless bodies are allowed for GET and DELETE.");
        }

        if (!MediaTypeHeaderValue.TryParse(contentType, out var parsed))
        {
            throw new EndpointConfigurationException($"'{contentType}' is not a valid content type.");
        }

        parsed.CharSet ??= "utf-8";
        return new OutboundRequest(httpMethod, uri, body, parsed, headers);
    }

    /// <summary>Builds a new message for one attempt.</summary>
    public HttpRequestMessage CreateMessage()
    {
        var message = new HttpRequestMessage(Method, Uri);
        if (Body is not null)
        {
            var content = new StringContent(Body, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue(_contentType!.MediaType!)
            {
                CharSet = _contentType.CharSet,
            };
            foreach (var parameter in _contentType.Parameters.Where(p => !p.Name.Equals("charset", StringComparison.OrdinalIgnoreCase)))
            {
                content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue(parameter.Name, parameter.Value));
            }

            message.Content = content;
        }

        Headers.ApplyTo(message);
        return message;
    }
}
