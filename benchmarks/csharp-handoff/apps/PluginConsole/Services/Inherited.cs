using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IInheritedChannel { void Write(string value); }
public sealed class InheritedConsole(ILogger logger) : IInheritedChannel { public void Write(string value) => logger.LogWarning(value); }
public abstract class InheritedBase : IInheritedChannel { public void Write(string value) { } }
public sealed class InheritedQuiet : InheritedBase { }
