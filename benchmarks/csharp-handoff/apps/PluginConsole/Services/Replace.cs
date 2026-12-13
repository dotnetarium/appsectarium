using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IReplaceChannel { void Write(string value); }
public sealed class ReplaceConsole(ILogger logger) : IReplaceChannel { public void Write(string value) => logger.LogWarning(value); }

public sealed class ReplaceQuiet : IReplaceChannel { public void Write(string value) { } }
