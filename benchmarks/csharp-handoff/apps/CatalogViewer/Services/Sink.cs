using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

public record Card(string Caption, string Byline);
public record PageRequest(Card Page);
public class Sink(ILogger logger) {
    public void Write(string label) => logger.LogWarning(label);
    public void Assign(out string label) => label = "assigned";
}
