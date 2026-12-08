namespace DynamicApiIntegration.Core.Models;

/// <summary>What rendering does with a placeholder whose token cannot be resolved.</summary>
public enum MissingTokenBehavior
{
    /// <summary>Fail with <see cref="ErrorCategory.TokenResolution"/>, listing every unresolved name.</summary>
    Throw = 0,

    /// <summary>Keep the placeholder text unchanged.</summary>
    LeaveAsIs = 1,

    /// <summary>Substitute an empty string.</summary>
    ReplaceWithEmpty = 2,
}
