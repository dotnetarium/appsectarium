using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class ConditionalWriteController(ConditionalWriteWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { ref var slot = ref text; if (text == "") slot = "fixed"; writer.Write(text); }
}
