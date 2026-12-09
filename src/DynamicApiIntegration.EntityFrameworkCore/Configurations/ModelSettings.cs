using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DynamicApiIntegration.EntityFrameworkCore.Configurations;

/// <summary>The database providers that need special handling.</summary>
internal enum ProviderKind
{
    Other,
    SqlServer,
    Sqlite,
}

/// <summary>Schema, prefix and provider used by every entity configuration.</summary>
internal sealed record ModelSettings(string? Schema, string TablePrefix, ProviderKind Provider)
{
    public const int NameLength = 200;
    public const int TenantLength = 128;
    public const int EnumLength = 32;

    public static ProviderKind ProviderOf(string? providerName) => providerName switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => ProviderKind.SqlServer,
        "Microsoft.EntityFrameworkCore.Sqlite" => ProviderKind.Sqlite,
        _ => ProviderKind.Other,
    };

    public void Table<T>(EntityTypeBuilder<T> builder, string name)
        where T : class
    {
        builder.ToTable(TablePrefix + name, Schema);
        if (Provider == ProviderKind.Sqlite)
        {
            // SQLite cannot compare or order DateTimeOffset values stored as text; store them as sortable integers.
            foreach (var property in builder.Metadata.ClrType.GetProperties())
            {
                if (property.PropertyType == typeof(DateTimeOffset))
                {
                    builder.Property(property.Name).HasConversion(new DateTimeOffsetToBinaryConverter());
                }
                else if (property.PropertyType == typeof(DateTimeOffset?))
                {
                    builder.Property(property.Name).HasConversion(new DateTimeOffsetToBinaryConverter());
                }
            }
        }
    }

    /// <summary>Tenant ids are compared exactly, as <c>TenantScope</c> does, even where the database default is case-insensitive.</summary>
    public void TenantColumn(PropertyBuilder<string?> property)
    {
        property.HasMaxLength(TenantLength);
        if (Provider == ProviderKind.SqlServer)
        {
            property.UseCollation("Latin1_General_BIN2");
        }
    }

    /// <summary>Text compared exactly (ordinal), like tenant ids, even where the database default is case-insensitive.</summary>
    public void ExactText(PropertyBuilder<string?> property, int maxLength)
    {
        property.HasMaxLength(maxLength);
        if (Provider == ProviderKind.SqlServer)
        {
            property.UseCollation("Latin1_General_BIN2");
        }
    }

    /// <summary>
    /// Names and event names are matched ignoring case. SQL Server's default collation already does; SQLite needs NOCASE.
    /// On other providers the database collation decides.
    /// </summary>
    public void CaseInsensitive(PropertyBuilder<string> property)
    {
        if (Provider == ProviderKind.Sqlite)
        {
            property.UseCollation("NOCASE");
        }
    }

    /// <summary>
    /// Makes (TenantId, Name) unique with a null tenant counted as one scope. SQL Server already treats NULLs as equal in a
    /// unique index (EF's default filter is removed); other providers treat NULLs as distinct, so shared names get a
    /// second, filtered unique index.
    /// </summary>
    public void UniquePerTenant<T>(EntityTypeBuilder<T> builder, string table, params string[] properties)
        where T : class
    {
        builder.HasIndex(["TenantId", .. properties]).IsUnique().HasFilter(null).HasDatabaseName($"UX_{TablePrefix}{table}_Tenant_{string.Join('_', properties)}");
        builder.HasIndex(properties).IsUnique().HasFilter("\"TenantId\" IS NULL").HasDatabaseName($"UX_{TablePrefix}{table}_Shared_{string.Join('_', properties)}");
    }

    public static void Enum<T, TEnum>(EntityTypeBuilder<T> builder, System.Linq.Expressions.Expression<Func<T, TEnum>> property)
        where T : class =>
        builder.Property(property).HasConversion<string>().HasMaxLength(EnumLength);
}
