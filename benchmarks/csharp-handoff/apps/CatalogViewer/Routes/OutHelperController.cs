using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class OutHelperController(Sink present) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { present.Assign(out text); present.Write(text); }
}
