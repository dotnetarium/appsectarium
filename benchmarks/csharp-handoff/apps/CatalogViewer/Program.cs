
var recorder = new RecordLog();

var sink = new Sink(recorder);
var second = new Second(sink);
var third = new Third(second);
var fourth = new Fourth(third);

foreach (var text in new string[] { "first marker", "second marker", "" }) {
recorder.Lines.Clear(); new OptionalReceiverController(sink).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "OptionalReceiver", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new MissingReceiverController(null).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "MissingReceiver", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new TupleController(sink).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Tuple", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new ProjectedController(sink).Run(new Card(text, "byline")); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Projected", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new NestedController(sink).Run(new PageRequest(new Card(text, "byline"))); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Nested", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new ExhaustiveController(sink).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Exhaustive", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new OutHelperController(sink).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "OutHelper", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new TwoRoutesController(second, new ParallelSecond(sink)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "TwoRoutes", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new FourController(fourth).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Four", value = text, messages = recorder.Lines }));
}
