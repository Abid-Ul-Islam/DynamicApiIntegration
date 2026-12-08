using DynamicApiIntegration.Core.Abstractions;

namespace DynamicApiIntegration.Core.Tests.Auth;

internal sealed class FakeSecretResolver : ISecretResolver
{
    private readonly Func<SecretReference, string?> _resolve;

    public FakeSecretResolver(Func<SecretReference, string?> resolve) => _resolve = resolve;

    public FakeSecretResolver(Dictionary<string, string> secrets) => _resolve = r => secrets.GetValueOrDefault(r.Reference);

    public List<SecretReference> Calls { get; } = [];

    public ValueTask<string?> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        Calls.Add(reference);
        return ValueTask.FromResult(_resolve(reference));
    }
}
