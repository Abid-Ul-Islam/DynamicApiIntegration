namespace DynamicApiIntegration.Core.Validation;

/// <summary>Options that change what configuration validation accepts.</summary>
public sealed class ConfigurationValidationOptions
{
    /// <summary>Allow payload templates on GET and DELETE subscriptions. Default false.</summary>
    public bool AllowBodyForGetAndDelete { get; set; }

    /// <summary>
    /// Whether shared configuration is enabled. When true, a tenant's trigger may target a shared subscription.
    /// Default false.
    /// </summary>
    public bool EnableSharedConfiguration { get; set; }
}
