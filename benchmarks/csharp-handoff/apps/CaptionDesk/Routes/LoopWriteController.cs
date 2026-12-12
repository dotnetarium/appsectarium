using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class LoopWriteController(LoopWriteWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { ref var slot = ref text; for (var i = 0; i < text.Length; i++) { slot = "fixed"; break; } writer.Write(text); }
}
