using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class ProjectedController(Sink present) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] Card request) { present.Write(request.Caption); }
}
