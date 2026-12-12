using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public interface ISiblingLabel { void Write(string caption); }
public class TalkingSibling(ILogger logger) : ISiblingLabel { public void Write(string caption) => logger.LogWarning(caption); }
public class SilentSibling : ISiblingLabel { public void Write(string caption) { } }
