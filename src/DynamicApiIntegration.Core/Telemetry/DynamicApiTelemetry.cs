using System.Diagnostics;
using System.Diagnostics.Metrics;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Telemetry;

/// <summary>
/// The library's activity source and meter. Subscribe with
/// <c>.AddSource(DynamicApiTelemetry.ActivitySourceName)</c> and <c>.AddMeter(DynamicApiTelemetry.MeterName)</c>.
/// Tags never contain URLs, header or token values, bodies, ids or correlation values.
/// </summary>
public static class DynamicApiTelemetry
{
    /// <summary>The activity source name.</summary>
    public const string ActivitySourceName = "DynamicApiIntegration";

    /// <summary>The meter name.</summary>
    public const string MeterName = "DynamicApiIntegration";

    /// <summary>Tag names.</summary>
    public static class Tags
    {
        /// <summary>The endpoint name.</summary>
        public const string Endpoint = "dynamic_api.endpoint";

        /// <summary>The subscription name.</summary>
        public const string Subscription = "dynamic_api.subscription";

        /// <summary>The event name.</summary>
        public const string Event = "dynamic_api.event";

        /// <summary>The execution mode.</summary>
        public const string Mode = "dynamic_api.mode";

        /// <summary>The error category.</summary>
        public const string ErrorType = "error.type";

        /// <summary>The HTTP status code (spans).</summary>
        public const string StatusCode = "http.response.status_code";

        /// <summary>The HTTP status class such as <c>2xx</c> (metrics).</summary>
        public const string StatusClass = "http.response.status_class";

        /// <summary>The tenant: always on spans, on metrics only when opted in.</summary>
        public const string Tenant = "dynamic_api.tenant";

        /// <summary>The attempt number (spans).</summary>
        public const string Attempt = "dynamic_api.attempt";

        /// <summary>Why a trigger was skipped.</summary>
        public const string SkipReason = "dynamic_api.skip_reason";

        /// <summary>The new circuit state.</summary>
        public const string CircuitState = "dynamic_api.circuit_state";

        /// <summary>The hook callback, <c>success</c> or <c>failure</c>.</summary>
        public const string Callback = "dynamic_api.callback";

        /// <summary>What an outbox attempt led to: <c>completed</c>, <c>skipped</c>, <c>scheduled</c> or <c>dead_lettered</c>.</summary>
        public const string OutboxOutcome = "dynamic_api.outbox.outcome";
    }

    private static readonly string? s_version = typeof(DynamicApiTelemetry).Assembly.GetName().Version?.ToString();

    internal static ActivitySource Source { get; } = new(ActivitySourceName, s_version);

    internal static Meter Meter { get; } = new(MeterName, s_version);

    internal static Counter<long> Executions { get; } = Meter.CreateCounter<long>("dynamic_api.executions", "{execution}", "Executions, by endpoint, subscription, mode, status class and error type.");

    internal static Histogram<double> ExecutionDuration { get; } = Meter.CreateHistogram<double>("dynamic_api.execution.duration", "s", "Execution duration, including retries and hooks.");

    internal static Counter<long> Attempts { get; } = Meter.CreateCounter<long>("dynamic_api.attempts", "{attempt}", "HTTP attempts sent.");

    internal static Counter<long> Retries { get; } = Meter.CreateCounter<long>("dynamic_api.retries", "{retry}", "Retries scheduled after a failed attempt.");

    internal static Counter<long> Failures { get; } = Meter.CreateCounter<long>("dynamic_api.failures", "{execution}", "Failed executions, by error type.");

    internal static Counter<long> Skipped { get; } = Meter.CreateCounter<long>("dynamic_api.executions.skipped", "{execution}", "Executions that sent nothing because of their mode (Off or Shadow).");

    internal static Counter<long> TriggerMatches { get; } = Meter.CreateCounter<long>("dynamic_api.trigger.matches", "{trigger}", "Active triggers found for published events.");

    internal static Counter<long> TriggerSkips { get; } = Meter.CreateCounter<long>("dynamic_api.trigger.skips", "{trigger}", "Matched triggers that did not run, by reason.");

    internal static Histogram<double> HookDuration { get; } = Meter.CreateHistogram<double>("dynamic_api.hook.duration", "s", "Outcome handler duration.");

    internal static Counter<long> HookErrors { get; } = Meter.CreateCounter<long>("dynamic_api.hook.errors", "{error}", "Outcome handler failures and timeouts.");

    internal static Counter<long> CircuitStateChanges { get; } = Meter.CreateCounter<long>("dynamic_api.circuit.state_changes", "{change}", "Circuit breaker transitions, by new state.");

    internal static Counter<long> LogWriteFailures { get; } = Meter.CreateCounter<long>("dynamic_api.log.write_failures", "{failure}", "Execution log records that could not be written.");

    internal static Counter<long> OutboxAttempts { get; } = Meter.CreateCounter<long>("dynamic_api.outbox.attempts", "{attempt}", "Outbox delivery attempts, by event and outcome.");

    internal static Counter<long> OutboxDeadLetters { get; } = Meter.CreateCounter<long>("dynamic_api.outbox.dead_letters", "{delivery}", "Outbox deliveries moved to the dead-letter state, by event.");

    internal static Histogram<double> OutboxDeliveryLag { get; } = Meter.CreateHistogram<double>("dynamic_api.outbox.delivery.lag", "s", "Time from enqueue to the completion of each outbox delivery.");

    internal static Counter<long> OutboxRequeued { get; } = Meter.CreateCounter<long>("dynamic_api.outbox.requeued", "{delivery}", "Dead-lettered outbox deliveries requeued by an operator.");

    internal static Counter<long> OutboxDiscarded { get; } = Meter.CreateCounter<long>("dynamic_api.outbox.discarded", "{delivery}", "Dead-lettered outbox deliveries discarded by an operator.");

    internal static Counter<long> OutboxPurged { get; } = Meter.CreateCounter<long>("dynamic_api.outbox.purged", "{message}", "Completed outbox messages deleted by cleanup.");

    /// <summary>The backlog last read by a delivery worker in this process, reported by the outbox gauges.</summary>
    internal static OutboxBacklog OutboxBacklog { get; } = new();

    internal static ObservableGauge<long> OutboxPending { get; } = Meter.CreateObservableGauge(
        "dynamic_api.outbox.pending", () => OutboxBacklog.Observe(s => s.PendingMessages), "{message}", "Outbox messages waiting for delivery.");

    internal static ObservableGauge<long> OutboxDeadLettered { get; } = Meter.CreateObservableGauge(
        "dynamic_api.outbox.dead_lettered", () => OutboxBacklog.Observe(s => s.DeadLetteredDeliveries), "{delivery}", "Outbox deliveries currently dead-lettered.");

    internal static ObservableGauge<long> OutboxBlockedPartitions { get; } = Meter.CreateObservableGauge(
        "dynamic_api.outbox.blocked_partitions", () => OutboxBacklog.Observe(s => s.BlockedPartitions), "{partition}", "Outbox partitions held by a dead letter under the Block policy.");

    internal static string? StatusClass(int? statusCode) => statusCode is { } code ? (code / 100) + "xx" : null;

    internal static TagList Names(string? endpoint, string? subscription)
    {
        var tags = default(TagList);
        AddIfSet(ref tags, Tags.Endpoint, endpoint);
        AddIfSet(ref tags, Tags.Subscription, subscription);
        return tags;
    }

    internal static void AddIfSet(ref TagList tags, string name, object? value)
    {
        if (value is not null)
        {
            tags.Add(name, value);
        }
    }

    internal static void SetError(Activity? activity, ErrorCategory? category)
    {
        if (activity is null || category is null)
        {
            return;
        }

        activity.SetTag(Tags.ErrorType, category.Value.ToString());
        activity.SetStatus(ActivityStatusCode.Error, category.Value.ToString());
    }
}

/// <summary>The latest outbox statistics; the gauges report nothing until a worker has read them.</summary>
internal sealed class OutboxBacklog
{
    private Outbox.OutboxStatistics? _latest;

    public Outbox.OutboxStatistics? Latest
    {
        get => Volatile.Read(ref _latest);
        set => Volatile.Write(ref _latest, value);
    }

    public IEnumerable<Measurement<long>> Observe(Func<Outbox.OutboxStatistics, long> select) =>
        Latest is { } latest ? [new Measurement<long>(select(latest))] : [];
}
