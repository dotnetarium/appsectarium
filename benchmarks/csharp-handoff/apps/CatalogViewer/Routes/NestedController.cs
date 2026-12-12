using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class NestedController(Sink present) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] PageRequest request) { present.Write(request.Page.Caption); }
}
