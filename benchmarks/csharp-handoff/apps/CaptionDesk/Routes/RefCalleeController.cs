using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class RefCalleeController(RefCalleeWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { writer.Write(text); }
}
