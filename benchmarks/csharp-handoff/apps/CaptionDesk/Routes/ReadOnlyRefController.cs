using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class ReadOnlyRefController(ReadOnlyRefWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { ref readonly var slot = ref text; writer.Write(slot); }
}
