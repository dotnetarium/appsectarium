using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface IKeyedLabel { void Write(string caption); }
public class TalkingKey(ILogger logger) : IKeyedLabel { public void Write(string caption) => logger.LogWarning(caption); }
public class SilentKey : IKeyedLabel { public void Write(string caption) { } }
