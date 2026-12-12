using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IChangedLabel { void Write(string caption); }
public class TalkingChanged(ILogger logger) : IChangedLabel { public void Write(string caption) => logger.LogWarning(caption); }
public class SilentChanged : IChangedLabel { public void Write(string caption) { } }
