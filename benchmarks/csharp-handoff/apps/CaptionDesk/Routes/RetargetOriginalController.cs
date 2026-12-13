using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public class RetargetOriginalController(RetargetOriginalWriter writer) : ControllerBase {
    [HttpGet]
    public void Run([FromQuery] string text) { string other = "other"; ref var slot = ref other; slot = ref text; slot = "fixed"; writer.Write(text); }
}
