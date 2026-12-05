using System.Collections;

namespace TicketApi.Tests;

internal sealed class LogCapture : ILoggerProvider
{
    private readonly object _gate = new();
    private readonly List<LogEntry> _entries = [];
    private readonly AsyncLocal<Scope?> _scope = new();

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
                return _entries.ToArray();
        }
    }

    public ILogger CreateLogger(string categoryName) => new CategoryLogger(this, categoryName);

    public void Dispose()
    {
    }

    public LogEntry RequireEvent(string eventName)
    {
        var matches = Entries.Where(entry => entry.IsNamed(eventName)).ToArray();
        Assert.True(
            matches.Length == 1,
            $"Expected one {eventName} event but found {matches.Length}. {Dump()}");
        return matches[0];
    }

    public string Dump()
    {
        return string.Join(
            Environment.NewLine,
            Entries.Select(entry => entry.Dump()));
    }

    private void Add(LogEntry entry)
    {
        lock (_gate)
            _entries.Add(entry);
    }

    private sealed class CategoryLogger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            var properties = ReadPairs(state, out _);
            if (properties.Count == 0)
                properties["scope"] = state.ToString() ?? string.Empty;

            var next = new Scope(owner, owner._scope.Value, properties);
            owner._scope.Value = next;
            return next;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var scope = owner._scope.Value;
            while (scope is not null)
            {
                foreach (var pair in scope.Properties)
                    properties.TryAdd(pair.Key, pair.Value);

                scope = scope.Parent;
            }

            var messageProperties = ReadPairs(state!, out var template);
            foreach (var pair in messageProperties)
                properties[pair.Key] = pair.Value;

            var message = formatter(state, exception);
            owner.Add(new LogEntry(
                category,
                eventId.Name ?? string.Empty,
                template,
                message,
                exception?.ToString(),
                properties));
        }
    }

    private sealed class Scope(LogCapture owner, Scope? parent, Dictionary<string, string> properties) : IDisposable
    {
        public Scope? Parent { get; } = parent;

        public Dictionary<string, string> Properties { get; } = properties;

        public void Dispose() => owner._scope.Value = Parent;
    }

    private static Dictionary<string, string> ReadPairs(object state, out string template)
    {
        template = string.Empty;
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (state is not IEnumerable enumerable)
            return properties;

        foreach (var item in enumerable)
        {
            if (item is not KeyValuePair<string, object?> pair)
                continue;

            var text = pair.Value?.ToString() ?? string.Empty;
            if (pair.Key == "{OriginalFormat}")
                template = text;
            else
                properties[pair.Key] = text;
        }

        return properties;
    }
}

internal sealed record LogEntry(
    string Category,
    string EventName,
    string Template,
    string Message,
    string? ExceptionText,
    IReadOnlyDictionary<string, string> Properties)
{
    public bool IsNamed(string eventName) =>
        string.Equals(EventName, eventName, StringComparison.Ordinal)
        || Template.Contains(eventName, StringComparison.Ordinal)
        || Message.Contains(eventName, StringComparison.Ordinal);

    public string Property(string name)
    {
        if (Properties.TryGetValue(name, out var value))
            return value;

        Assert.Fail(
            $"Log '{Template}' is missing '{name}'. Properties: {string.Join(", ", Properties.Keys)}");
        return string.Empty;
    }

    public double Number(string name)
    {
        var text = Property(name);
        Assert.True(
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number),
            $"Property '{name}' was not a number: {text}");
        return number;
    }

    public string Dump()
    {
        var properties = string.Join(", ", Properties.Select(pair => pair.Key + "=" + pair.Value));
        return string.Join(
            " | ",
            new[] { Category, EventName, Template, Message, ExceptionText ?? string.Empty, properties });
    }
}
