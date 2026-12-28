using Microsoft.Extensions.Logging;

namespace Normetry.Api.Mcp;

/// <summary>
/// The MCP SDK writes every message it sends, tool results included, to its loggers at Trace.
/// Logs carry no tenant data at any level, so the SDK's categories never get Trace, whatever the
/// logging configuration says: a filter rule would lose to a more specific one.
/// </summary>
internal sealed class McpPayloadLogGuard(ILoggerFactory inner) : ILoggerFactory
{
    private const string SdkCategoryPrefix = "ModelContextProtocol";

    public static void Add(IServiceCollection services) =>
        services.AddSingleton<ILoggerFactory>(provider => new McpPayloadLogGuard(
            ActivatorUtilities.CreateInstance<LoggerFactory>(provider)
        ));

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith(SdkCategoryPrefix, StringComparison.Ordinal)
            ? new AboveTrace(inner.CreateLogger(categoryName))
            : inner.CreateLogger(categoryName);

    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

    public void Dispose() => inner.Dispose();

    private sealed class AboveTrace(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel > LogLevel.Trace && inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (logLevel > LogLevel.Trace)
            {
                inner.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
}
