using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class AfterCallController(AfterCallWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { ref var slot = ref text; writer.Write(text); slot = "fixed"; }
}
