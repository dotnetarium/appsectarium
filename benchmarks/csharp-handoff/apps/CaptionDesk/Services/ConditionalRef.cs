using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
public sealed class ConditionalRefWriter(ILogger logger) { public void Write(string item) { logger.LogWarning(item); } }
