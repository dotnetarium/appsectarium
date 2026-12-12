using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IOrderedChannel { void Write(string value); }
public sealed class OrderedConsole(ILogger logger) : IOrderedChannel { public void Write(string value) => logger.LogWarning(value); }

public sealed class OrderedQuiet : IOrderedChannel { public void Write(string value) { } }
