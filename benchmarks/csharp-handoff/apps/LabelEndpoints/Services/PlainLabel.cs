using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IPlainLabel { void Write(string caption); }
public class TalkingPlain(ILogger logger) : IPlainLabel { public void Write(string caption) => logger.LogWarning(caption); }
public class SilentPlain : IPlainLabel { public void Write(string caption) { } }
