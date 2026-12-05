using System.Diagnostics.Metrics;

namespace TicketApi.Tests;

internal sealed record MetricSample(
    string Name,
    double Value,
    IReadOnlyList<KeyValuePair<string, string>> Tags);

internal sealed class MetricCapture : IDisposable
{
    public const string MeterName = "SupportTickets";

    public const string HistogramName = "support_tickets.classification.latency";

    private readonly object _gate = new();
    private readonly MeterListener _listener = new();
    private readonly List<MetricSample> _samples = [];
    private string? _unit;

    public string? Unit
    {
        get
        {
            lock (_gate)
                return _unit;
        }
    }

    public void Start()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (!string.Equals(instrument.Meter.Name, MeterName, StringComparison.Ordinal)
                || !string.Equals(instrument.Name, HistogramName, StringComparison.Ordinal))
            {
                return;
            }

            lock (_gate)
                _unit = instrument.Unit;

            listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>(Record);
        _listener.SetMeasurementEventCallback<float>(Record);
        _listener.SetMeasurementEventCallback<long>(Record);
        _listener.SetMeasurementEventCallback<int>(Record);
        _listener.SetMeasurementEventCallback<short>(Record);
        _listener.SetMeasurementEventCallback<decimal>(Record);
        _listener.Start();
    }

    public IReadOnlyList<MetricSample> Samples()
    {
        lock (_gate)
            return _samples.ToArray();
    }

    public void AssertSingleResult(string result)
    {
        var sample = Assert.Single(Samples());
        Assert.Equal(HistogramName, sample.Name);
        Assert.Equal("ms", Unit);
        var tag = Assert.Single(sample.Tags);
        Assert.Equal("result", tag.Key);
        Assert.Equal(result, tag.Value);
    }

    public string Dump()
    {
        return string.Join(
            Environment.NewLine,
            Samples().Select(sample =>
                sample.Name
                + " "
                + sample.Value.ToString(CultureInfo.InvariantCulture)
                + " "
                + string.Join(",", sample.Tags.Select(tag => tag.Key + "=" + tag.Value))));
    }

    public void Dispose() => _listener.Dispose();

    private void Record<T>(
        Instrument instrument,
        T measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
        where T : struct
    {
        var copied = new List<KeyValuePair<string, string>>(tags.Length);
        foreach (var tag in tags)
            copied.Add(new KeyValuePair<string, string>(tag.Key, tag.Value?.ToString() ?? string.Empty));

        lock (_gate)
        {
            _samples.Add(new MetricSample(instrument.Name, ToDouble(measurement), copied));
        }
    }

    private static double ToDouble<T>(T value)
        where T : struct =>
        value switch
        {
            double number => number,
            float number => number,
            long number => number,
            int number => number,
            short number => number,
            decimal number => (double)number,
            _ => throw new NotSupportedException(typeof(T).FullName)
        };
}
