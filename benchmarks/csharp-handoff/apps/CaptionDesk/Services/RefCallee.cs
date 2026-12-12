using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
public sealed class RefCalleeWriter(ILogger logger) { public void Write(string item) { ref var slot = ref item; slot = "fixed"; logger.LogWarning(item); } }
