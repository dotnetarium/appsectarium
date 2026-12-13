using Microsoft.AspNetCore.Mvc;

public class TwoRoutesController(Second dispatcher, ParallelSecond chain) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { dispatcher.Go(text); chain.Go(text); }
}
