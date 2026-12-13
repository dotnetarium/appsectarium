using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class FourController(Fourth last) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { last.Go(text); }
}
