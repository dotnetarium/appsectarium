using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class OtherProviderController(IOtherProviderChannel channel) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { channel.Write(text); }
}
