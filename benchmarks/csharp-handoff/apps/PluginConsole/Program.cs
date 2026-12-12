using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
var builder = WebApplication.CreateBuilder(args);
var preview = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<ISingleChannel, SingleConsole>();

builder.Services.AddScoped<IReplaceChannel, ReplaceConsole>();
builder.Services.Replace(ServiceDescriptor.Scoped<IReplaceChannel, ReplaceQuiet>());
preview.Services.AddScoped<IOtherProviderChannel, OtherProviderConsole>();
builder.Services.AddScoped<IOtherProviderChannel, OtherProviderQuiet>();
builder.Services.AddScoped<IRemovedChannel, RemovedConsole>();
builder.Services.RemoveAll<IRemovedChannel>(); builder.Services.Add(ServiceDescriptor.Scoped<IRemovedChannel, RemovedQuiet>());
builder.Services.AddScoped<IOrderedChannel, OrderedConsole>();
builder.Services.AddScoped<IOrderedChannel, OrderedQuiet>();
builder.Services.AddScoped<IFactoryChannel>(sp => new FactoryConsole(sp.GetRequiredService<ILogger>()));
builder.Services.AddScoped<IInheritedChannel, InheritedQuiet>();

builder.Services.AddScoped<IRegistrationHelperChannel, RegistrationHelperConsole>();
Override.Register(builder.Services);

var recorder = new RecordLog();

builder.Services.AddSingleton<ILogger>(recorder);
using var provider = builder.Services.BuildServiceProvider();
using var scope = provider.CreateScope();
var services = scope.ServiceProvider;

foreach (var text in new string[] { "first marker", "second marker", "" }) {
recorder.Lines.Clear(); new SingleController(services.GetRequiredService<ISingleChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Single", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new ReplaceController(services.GetRequiredService<IReplaceChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Replace", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new OtherProviderController(services.GetRequiredService<IOtherProviderChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "OtherProvider", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new RemovedController(services.GetRequiredService<IRemovedChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Removed", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new OrderedController(services.GetRequiredService<IOrderedChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Ordered", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new FactoryController(services.GetRequiredService<IFactoryChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Factory", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new InheritedController(services.GetRequiredService<IInheritedChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Inherited", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new RegistrationHelperController(services.GetRequiredService<IRegistrationHelperChannel>()).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "RegistrationHelper", value = text, messages = recorder.Lines }));
}
