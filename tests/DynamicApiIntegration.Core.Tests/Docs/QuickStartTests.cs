global using MyIntegrationStore = DynamicApiIntegration.Testing.InMemoryIntegrationStore;

using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MyApp;

namespace DynamicApiIntegration.Core.Tests.Docs;

public class QuickStartTests
{
    private static string RepoFile(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DynamicApiIntegration.sln")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Repository root not found."), name);
    }

    private static List<string> Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.TrimEnd()).ToList();

    [Fact]
    public void Readme_quick_start_is_the_compiled_code()
    {
        var source = File.ReadAllText(RepoFile("tests/DynamicApiIntegration.Core.Tests/Docs/QuickStart.cs"));
        var compiled = Lines(source[(source.IndexOf("// <quickstart>\n", StringComparison.Ordinal) + "// <quickstart>\n".Length)..source.IndexOf("// </quickstart>", StringComparison.Ordinal)]);

        var readme = File.ReadAllText(RepoFile("README.md"));
        var start = readme.IndexOf("<!-- quickstart -->", StringComparison.Ordinal);
        Assert.True(start >= 0, "README has no <!-- quickstart --> marker.");
        var open = readme.IndexOf("```csharp\n", start, StringComparison.Ordinal) + "```csharp\n".Length;
        var close = readme.IndexOf("```", open, StringComparison.Ordinal);
        var documented = Lines(readme[open..close]);

        Assert.Equal(compiled, documented);
    }

    [Fact]
    public async Task Quick_start_runs_in_shadow()
    {
        var store = new InMemoryIntegrationStore();
        var endpoint = StoreContractTests.Endpoint("Partner");
        store.Save(endpoint);
        store.Save(new EndpointAuth { Id = Guid.NewGuid(), EndpointId = endpoint.Id, AuthType = AuthType.Bearer, BearerToken = "env:PATH", ResolveSecretsViaResolver = true });
        var subscription = StoreContractTests.Subscription(endpoint, "CreateOrder");
        subscription.RelativePath = "orders/{{OrderId}}";
        store.Save(subscription);

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(store);
        services.AddPartnerIntegrations();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var orders = ActivatorUtilities.CreateInstance<OrderService>(scope.ServiceProvider);

        var result = await orders.SendOrderAsync(42, default);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(ExecutionMode.Shadow, result.Mode);
        Assert.EndsWith("/orders/42", Assert.Single(store.Logs).ResolvedUrl, StringComparison.Ordinal);
    }
}
