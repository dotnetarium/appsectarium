using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class ExhaustiveController(Sink present) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { switch (text) { case "": text = "none"; break; default: text = "selected"; break; } present.Write(text); }
}
