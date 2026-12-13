using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class ReplaceController(IReplaceChannel channel) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { channel.Write(text); }
}
