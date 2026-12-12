using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
public sealed class SnapshotWriter(ILogger logger) { public void Write(string item) { logger.LogWarning(item); } }
