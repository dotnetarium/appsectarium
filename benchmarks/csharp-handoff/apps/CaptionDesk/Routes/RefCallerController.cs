using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class RefCallerController(RefCallerWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { ref string slot = ref text; slot = "fixed"; writer.Write(text); }
}
