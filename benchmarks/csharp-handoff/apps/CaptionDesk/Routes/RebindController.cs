using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class RebindController(RebindWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { string other = "other"; ref var slot = ref text; slot = ref other; slot = "fixed"; writer.Write(text); }
}
