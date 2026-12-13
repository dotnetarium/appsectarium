using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class SnapshotController(SnapshotWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { var copy = text; ref var slot = ref text; slot = "fixed"; writer.Write(copy); }
}
