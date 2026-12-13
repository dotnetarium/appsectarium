using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IRegistrationHelperChannel { void Write(string value); }
public sealed class RegistrationHelperConsole(ILogger logger) : IRegistrationHelperChannel { public void Write(string value) => logger.LogWarning(value); }

public sealed class RegistrationHelperQuiet : IRegistrationHelperChannel { public void Write(string value) { } }
