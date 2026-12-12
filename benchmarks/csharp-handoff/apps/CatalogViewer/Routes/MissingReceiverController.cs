using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class MissingReceiverController(Sink? present) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { present?.Write(text); }
}
