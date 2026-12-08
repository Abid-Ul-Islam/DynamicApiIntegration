namespace DynamicApiIntegration.Core.Models;

/// <summary>How the delay between retry attempts grows from the base delay.</summary>
public enum BackoffStrategy
{
    /// <summary>Every delay equals the base delay.</summary>
    Constant = 0,

    /// <summary>The delay grows by the base delay each attempt (base, 2×base, 3×base, ...).</summary>
    Linear = 1,

    /// <summary>The delay doubles each attempt (base, 2×base, 4×base, ...).</summary>
    Exponential = 2,
}
