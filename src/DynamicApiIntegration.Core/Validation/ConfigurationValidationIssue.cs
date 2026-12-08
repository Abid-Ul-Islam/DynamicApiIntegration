namespace DynamicApiIntegration.Core.Validation;

/// <summary>How serious a validation issue is.</summary>
public enum ValidationSeverity
{
    /// <summary>The configuration must not be saved or executed.</summary>
    Error = 0,

    /// <summary>The configuration works, but probably not as intended.</summary>
    Warning = 1,
}

/// <summary>One problem found in a configuration record.</summary>
/// <param name="Target">The record, for example <c>Subscription 'CreatePayment'</c>.</param>
/// <param name="Field">The field name, for example <c>ExtraHeadersJson</c>.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="Severity">Error or warning.</param>
public sealed record ConfigurationValidationIssue(string Target, string Field, string Message, ValidationSeverity Severity = ValidationSeverity.Error)
{
    /// <inheritdoc />
    public override string ToString() => $"{Target}.{Field}: {Message}";
}

/// <summary>The issues found by validation.</summary>
public sealed class ConfigurationValidationResult
{
    /// <summary>Creates a result.</summary>
    /// <param name="issues">The issues found.</param>
    public ConfigurationValidationResult(IReadOnlyList<ConfigurationValidationIssue> issues)
    {
        Issues = issues;
    }

    /// <summary>All issues.</summary>
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; }

    /// <summary>Issues with severity <see cref="ValidationSeverity.Error"/>.</summary>
    public IReadOnlyList<ConfigurationValidationIssue> Errors => Issues.Where(i => i.Severity == ValidationSeverity.Error).ToList();

    /// <summary>Issues with severity <see cref="ValidationSeverity.Warning"/>.</summary>
    public IReadOnlyList<ConfigurationValidationIssue> Warnings => Issues.Where(i => i.Severity == ValidationSeverity.Warning).ToList();

    /// <summary>True when there are no errors. Warnings do not make a configuration invalid.</summary>
    public bool IsValid => Issues.All(i => i.Severity != ValidationSeverity.Error);

    /// <summary>Throws <see cref="Exceptions.EndpointConfigurationException"/> when there are errors.</summary>
    public void ThrowIfInvalid()
    {
        if (!IsValid)
        {
            throw new Exceptions.EndpointConfigurationException(Errors);
        }
    }
}
