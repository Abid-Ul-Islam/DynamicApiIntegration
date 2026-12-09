using DynamicApiIntegration.Core.Execution;

namespace DynamicApiIntegration.Core.Tests.Docs;

public sealed class PackageDependencyTests
{
    [Fact]
    public void Core_pulls_in_no_entity_framework_assembly()
    {
        // This test project references only the core package and the in-memory test store,
        // so anything EF-related in its output came in transitively through the core.
        Assert.DoesNotContain(
            typeof(ApiExecutionEngine).Assembly.GetReferencedAssemblies(),
            a => a.Name!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(AppContext.BaseDirectory, "Microsoft.EntityFrameworkCore*.dll"));
    }
}
