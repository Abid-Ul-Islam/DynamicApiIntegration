using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Tests.Tenancy;

public class TenantTests
{
    private sealed class FixedAccessor(string? tenant) : ITenantContextAccessor
    {
        public string? TenantId => tenant;
    }

    [Fact]
    public void Explicit_tenant_wins_over_ambient_accessor()
    {
        Assert.Equal("globex", TenantIds.Resolve("globex", new FixedAccessor("acme")));
    }

    [Fact]
    public void Ambient_tenant_is_used_when_none_is_given()
    {
        Assert.Equal("acme", TenantIds.Resolve(null, new FixedAccessor("acme")));
    }

    [Fact]
    public void No_tenant_without_explicit_id_or_accessor()
    {
        Assert.Null(TenantIds.Resolve(null, null));
        Assert.Null(TenantIds.Resolve(null, new FixedAccessor(null)));
    }

    [Theory]
    [InlineData("acme\n")]
    [InlineData("ac\rme")]
    [InlineData("")]
    public void Invalid_tenant_ids_are_rejected(string tenant)
    {
        Assert.False(TenantIds.TryValidate(tenant, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("acme")]
    [InlineData("tenant-42|eu")]
    public void Valid_tenant_ids_are_accepted(string? tenant)
    {
        Assert.True(TenantIds.TryValidate(tenant, out _));
    }

    [Fact]
    public void Tenant_comparison_is_ordinal_and_case_sensitive()
    {
        Assert.True(TenantScope.For("acme").CanSee("acme"));
        Assert.False(TenantScope.For("acme").CanSee("ACME"));
    }

    [Fact]
    public void Visibility_rules()
    {
        Assert.True(TenantScope.Shared.CanSee(null));
        Assert.False(TenantScope.Shared.CanSee("acme"));
        Assert.False(TenantScope.For("acme").CanSee(null));
        Assert.True(TenantScope.For("acme", includeShared: true).CanSee(null));
        Assert.False(TenantScope.For("acme", includeShared: true).CanSee("globex"));
    }
}
