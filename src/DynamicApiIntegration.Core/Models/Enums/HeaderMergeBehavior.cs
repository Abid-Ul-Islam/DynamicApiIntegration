namespace DynamicApiIntegration.Core.Models;

/// <summary>How a header entry combines with earlier values of the same header name.</summary>
public enum HeaderMergeBehavior
{
    /// <summary>Remove all earlier values of the header name (case-insensitive), then set this value.</summary>
    Replace = 0,

    /// <summary>Add this value alongside earlier values.</summary>
    Append = 1,
}
