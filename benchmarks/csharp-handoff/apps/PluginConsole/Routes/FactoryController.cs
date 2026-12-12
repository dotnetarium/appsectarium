using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class FactoryController(IFactoryChannel channel) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { channel.Write(text); }
}
