using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
public sealed class ReadOnlyRefWriter(ILogger logger) { public void Write(string item) { logger.LogWarning(item); } }
