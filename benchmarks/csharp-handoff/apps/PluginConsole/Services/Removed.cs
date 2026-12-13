using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IRemovedChannel { void Write(string value); }
public sealed class RemovedConsole(ILogger logger) : IRemovedChannel { public void Write(string value) => logger.LogWarning(value); }

public sealed class RemovedQuiet : IRemovedChannel { public void Write(string value) { } }
