using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IImplicitLabel { void Write(string caption); }
public class TalkingImplicit(ILogger logger) : IImplicitLabel { public void Write(string caption) => logger.LogWarning(caption); }
public class SilentImplicit : IImplicitLabel { public void Write(string caption) { } }
