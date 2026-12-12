using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class TwoRoutesController(Second dispatcher, Third chain) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { dispatcher.Go(text); chain.Go(text); }
}
