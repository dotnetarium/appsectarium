using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IFactoryChannel { void Write(string value); }
public sealed class FactoryConsole(ILogger logger) : IFactoryChannel { public void Write(string value) => logger.LogWarning(value); }

public sealed class FactoryQuiet : IFactoryChannel { public void Write(string value) { } }
