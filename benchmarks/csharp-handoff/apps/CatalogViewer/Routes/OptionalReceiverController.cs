using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class OptionalReceiverController(Sink? present) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { present?.Write(text); }
}
