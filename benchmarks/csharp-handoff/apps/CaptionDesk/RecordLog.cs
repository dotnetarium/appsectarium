
using Microsoft.Extensions.Logging;
public sealed class RecordLog : ILogger {
    public List<string> Lines { get; } = [];
    public IDisposable BeginScope<T>(T value) where T : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<T>(LogLevel level, EventId id, T value, Exception error, Func<T, Exception, string> format) =>
        Lines.Add(format(value, error));
}
