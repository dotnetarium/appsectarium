
var recorder = new RecordLog();

foreach (var text in new string[] { "first marker", "second marker", "" }) {
recorder.Lines.Clear(); new RefCallerController(new RefCallerWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "RefCaller", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new RefCalleeController(new RefCalleeWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "RefCallee", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new ConditionalWriteController(new ConditionalWriteWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "ConditionalWrite", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new ConditionalRefController(new ConditionalRefWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "ConditionalRef", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new RebindController(new RebindWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Rebind", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new RetargetOriginalController(new RetargetOriginalWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "RetargetOriginal", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new ReadOnlyRefController(new ReadOnlyRefWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "ReadOnlyRef", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new SnapshotController(new SnapshotWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "Snapshot", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new AfterCallController(new AfterCallWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "AfterCall", value = text, messages = recorder.Lines }));
recorder.Lines.Clear(); new LoopWriteController(new LoopWriteWriter(recorder)).Run(text); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { name = "LoopWrite", value = text, messages = recorder.Lines }));
}
