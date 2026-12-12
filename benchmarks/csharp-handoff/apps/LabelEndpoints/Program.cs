using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection.Extensions;
var recorder = new RecordLog();
var builder = WebApplication.CreateBuilder(args);
var preview = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ILogger>(recorder);
builder.Services.AddScoped<IPlainLabel, TalkingPlain>();
builder.Services.AddScoped<IImplicitLabel, TalkingImplicit>();
builder.Services.AddScoped<IKeyedLabel, TalkingKey>();
builder.Services.AddKeyedScoped<IKeyedLabel, SilentKey>("quiet");
builder.Services.AddScoped<IChangedLabel, TalkingChanged>();
builder.Services.Replace(ServiceDescriptor.Scoped<IChangedLabel, SilentChanged>());
preview.Services.AddScoped<ISiblingLabel, TalkingSibling>();
builder.Services.Add(ServiceDescriptor.Scoped<ISiblingLabel, SilentSibling>());
var app = builder.Build();
app.MapGet("/Explicit", ([FromQuery] string text, [FromServices] IPlainLabel writer) => { writer.Write(text); });
app.MapGet("/Implicit", ([FromQuery] string text,  IImplicitLabel writer) => { writer.Write(text); });
app.MapGet("/Keyed", ([FromQuery] string text, [FromKeyedServices("quiet")] IKeyedLabel writer) => { writer.Write(text); });
app.MapGet("/Overridden", ([FromQuery] string text, [FromServices] IChangedLabel writer) => { writer.Write(text); });
app.MapGet("/SiblingBuilder", ([FromQuery] string text, [FromServices] ISiblingLabel writer) => { writer.Write(text); });

var dataSources = ((IEndpointRouteBuilder)app).DataSources;
foreach (var endpoint in dataSources.SelectMany(ds => ds.Endpoints).Cast<RouteEndpoint>()) {
    foreach (var text in new[] { "first marker", "second marker", "" }) {
        await using var scope = app.Services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Method = "GET";
        context.Request.QueryString = QueryString.Create("text", text);
        context.SetEndpoint(endpoint);
        recorder.Lines.Clear();
        await endpoint.RequestDelegate!(context);
        if (context.Response.StatusCode != StatusCodes.Status200OK) throw new Exception("Endpoint invocation did not succeed.");
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
            name = endpoint.RoutePattern.RawText![1..], value = text, messages = recorder.Lines
        }));
    }
}
