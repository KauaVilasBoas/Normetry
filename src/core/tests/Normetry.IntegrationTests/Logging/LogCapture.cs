using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Normetry.IntegrationTests.Logging;

/// <summary>
/// Everything an API writes while a test runs: every log line of every category at every level,
/// Trace included, whatever appsettings.json filters out (message, structured fields, scopes,
/// exception), and every activity of every source (tags, events, baggage).
/// </summary>
internal sealed class LogCapture : IDisposable
{
    private readonly ActivityListener listener;

    public LogCapture()
    {
        listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => Tags.Enqueue(Describe(activity)),
        };
        ActivitySource.AddActivityListener(listener);
    }

    public ConcurrentQueue<string> Lines { get; } = new();

    public ConcurrentQueue<string> Tags { get; } = new();

    /// <summary>For <c>ConfigureLogging</c> of the API under test.</summary>
    public void Attach(ILoggingBuilder logging) =>
        logging.AddProvider(new Provider(Lines)).AddFilter<Provider>(null, LogLevel.Trace);

    public void Dispose() => listener.Dispose();

    private static string Describe(Activity activity) =>
        string.Join(
            " | ",
            [
                activity.DisplayName,
                activity.OperationName,
                activity.StatusDescription ?? "",
                .. activity.TagObjects.Select(tag => $"{tag.Key}={Describe(tag.Value)}"),
                .. activity.Events.SelectMany(@event =>
                    @event
                        .Tags.Select(tag => $"{tag.Key}={Describe(tag.Value)}")
                        .Prepend(@event.Name)
                ),
                .. activity.Baggage.Select(item => $"{item.Key}={item.Value}"),
            ]
        );

    /// <summary>A value as an exporter would write it, collections and structured fields included.</summary>
    private static string Describe(object? value) =>
        value switch
        {
            null => "",
            string text => text,
            IEnumerable<KeyValuePair<string, object?>> fields => string.Join(
                ", ",
                fields.Select(field => $"{field.Key}={Describe(field.Value)}")
            ),
            IEnumerable items => string.Join(", ", items.Cast<object?>().Select(Describe)),
            _ => value.ToString() ?? "",
        };

    private sealed class Provider(ConcurrentQueue<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, lines);

        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                lines.Enqueue($"{category} scope {Describe(state)}");
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            ) =>
                lines.Enqueue(
                    $"{category} {formatter(state, exception)} | {Describe(state)} | {exception}"
                );
        }
    }
}
