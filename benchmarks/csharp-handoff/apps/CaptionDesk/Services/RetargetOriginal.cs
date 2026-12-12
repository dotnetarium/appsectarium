using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
public sealed class RetargetOriginalWriter(ILogger logger) { public void Write(string item) { logger.LogWarning(item); } }
