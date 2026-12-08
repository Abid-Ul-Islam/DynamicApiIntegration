using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Tests.Engine;

public class ExecutionModeResolverTests
{
    public static TheoryData<ExecutionMode?, ExecutionMode?, ExecutionMode?, bool, ExecutionMode, ExecutionMode> Cases => new()
    {
        // override, subscription, endpoint, override allowed, cap, expected
        { null, null, ExecutionMode.Shadow, false, ExecutionMode.Live, ExecutionMode.Shadow },
        { null, ExecutionMode.Live, ExecutionMode.Shadow, false, ExecutionMode.Live, ExecutionMode.Live },
        { null, ExecutionMode.Off, ExecutionMode.Live, false, ExecutionMode.Live, ExecutionMode.Off },
        { null, null, null, false, ExecutionMode.Live, ExecutionMode.Live },
        { ExecutionMode.Shadow, null, ExecutionMode.Live, true, ExecutionMode.Live, ExecutionMode.Shadow },
        { ExecutionMode.Shadow, ExecutionMode.Live, ExecutionMode.Live, true, ExecutionMode.Live, ExecutionMode.Shadow },
        { ExecutionMode.Shadow, null, ExecutionMode.Live, false, ExecutionMode.Live, ExecutionMode.Live },
        { ExecutionMode.Live, ExecutionMode.Off, ExecutionMode.Off, true, ExecutionMode.Live, ExecutionMode.Live },
        { null, ExecutionMode.Live, ExecutionMode.Live, false, ExecutionMode.Shadow, ExecutionMode.Shadow },
        { ExecutionMode.Live, null, ExecutionMode.Live, true, ExecutionMode.Off, ExecutionMode.Off },
        { ExecutionMode.Live, null, ExecutionMode.Live, true, ExecutionMode.Shadow, ExecutionMode.Shadow },
        { null, ExecutionMode.Off, ExecutionMode.Live, false, ExecutionMode.Shadow, ExecutionMode.Off },
        { null, ExecutionMode.Shadow, null, false, ExecutionMode.Off, ExecutionMode.Off },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Precedence_and_cap(ExecutionMode? runtimeOverride, ExecutionMode? subscription, ExecutionMode? endpoint, bool allowOverride, ExecutionMode cap, ExecutionMode expected)
    {
        var options = new ExecutionOptions { AllowRuntimeModeOverride = allowOverride, MaxAllowedExecutionMode = cap };
        Assert.Equal(expected, ExecutionModeResolver.Resolve(options, runtimeOverride, subscription, endpoint));
    }

    [Fact]
    public void Global_default_when_nothing_is_set() =>
        Assert.Equal(ExecutionMode.Shadow, ExecutionModeResolver.Resolve(new ExecutionOptions { DefaultExecutionMode = ExecutionMode.Shadow }, null, null, null));
}
