using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class TupleController(Sink present) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { var (caption, _) = (text, "fallback"); present.Write(caption); }
}
