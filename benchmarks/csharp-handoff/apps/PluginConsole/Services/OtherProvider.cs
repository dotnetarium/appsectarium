using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IOtherProviderChannel { void Write(string value); }
public sealed class OtherProviderConsole(ILogger logger) : IOtherProviderChannel { public void Write(string value) => logger.LogWarning(value); }

public sealed class OtherProviderQuiet : IOtherProviderChannel { public void Write(string value) { } }
