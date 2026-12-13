using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class ConditionalRefController(ConditionalRefWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { string other = "other"; ref string slot = ref (text == "" ? ref text : ref other); slot = "fixed"; writer.Write(text); }
}
