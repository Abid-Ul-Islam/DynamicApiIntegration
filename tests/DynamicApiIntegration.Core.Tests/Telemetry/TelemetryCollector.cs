using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using DynamicApiIntegration.Core.Telemetry;

namespace DynamicApiIntegration.Core.Tests.Telemetry;

internal sealed record Measurement(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags);

internal sealed class TelemetryCollector : IDisposable
{
    public static readonly ActivitySource TestSource = new("DynamicApiIntegration.Tests");

    private readonly ActivityListener _activities;
    private readonly MeterListener _meters;

    public TelemetryCollector()
    {
        _activities = new ActivityListener
        {
            ShouldListenTo = s => s.Name is DynamicApiTelemetry.ActivitySourceName or "DynamicApiIntegration.Tests",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => Activities.Enqueue(a),
        };
        ActivitySource.AddActivityListener(_activities);

        _meters = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == DynamicApiTelemetry.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        _meters.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i, v, tags));
        _meters.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i, v, tags));
        _meters.Start();
    }

    public ConcurrentQueue<Activity> Activities { get; } = new();

    public ConcurrentQueue<Measurement> Measurements { get; } = new();

    public List<Activity> InTrace(ActivityTraceId trace) => Activities.Where(a => a.TraceId == trace).ToList();

    public List<Measurement> Tagged(string tag, string value) =>
        Measurements.Where(m => m.Tags.TryGetValue(tag, out var v) && Equals(v, value)).ToList();

    /// <summary>Asks every observable instrument (gauges) for its current value.</summary>
    public void RecordObservables() => _meters.RecordObservableInstruments();

    public void Dispose()
    {
        _activities.Dispose();
        _meters.Dispose();
    }

    private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            copy[tag.Key] = tag.Value;
        }

        Measurements.Enqueue(new Measurement(instrument.Name, value, copy));
    }
}
