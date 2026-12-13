using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface ISingleChannel { void Write(string value); }
public sealed class SingleConsole(ILogger logger) : ISingleChannel { public void Write(string value) => logger.LogWarning(value); }

public sealed class SingleQuiet : ISingleChannel { public void Write(string value) { } }
