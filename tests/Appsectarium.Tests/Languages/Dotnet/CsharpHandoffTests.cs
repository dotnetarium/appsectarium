using Appsectarium.Testing;

namespace Appsectarium.Dotnet.Tests;

public sealed class CsharpHandoffTests
{
    private const string Contract = "public interface IReportService { void Show(string label); }";
    private const string Service = """
        public class ReportService : IReportService {
            private readonly ILogger<ReportService> logger;
            public void Show(string message) { logger.LogWarning(message); }
        }
        """;

    private static EvidenceReport Scan(string body = "service.Show(label);", string receiver = "IReportService",
        string contract = Contract, string service = Service, string imports = "")
    {
        using var repo = new TestRepository();
        repo.Write("Routes.cs", $$"""
            using Microsoft.AspNetCore.Mvc;
            {{imports}}
            public class ReportController : ControllerBase {
                private readonly {{receiver}} service;
                [HttpGet] public void Run([FromQuery] string label) {
                    {{body}}
                }
            }
            """);
        repo.Write("Contract.cs", contract);
        repo.Write("Service.cs", "using Microsoft.Extensions.Logging;\n" + service);
        return repo.Evidence(workers: 2);
    }

    private static void Unlinked(EvidenceReport report)
    {
        Assert.Empty(report.SecurityPaths!);
        Assert.Contains(report.Evidence.OfType<DotnetEvidence>(), e => e.Kind == "source");
        Assert.Contains(report.Evidence.OfType<DotnetEvidence>(), e => e.Kind == "sink");
    }

    [Theory]
    [InlineData("label = \"fixed\"; service.Show(label);")]
    [InlineData("return; service.Show(label);")]
    [InlineData("if (false) service.Show(label);")]
    [InlineData("if (label != null) { label = \"fixed\"; service.Show(label); }")]
    [InlineData("#if false\nservice.Show(label);\n#endif")]
    [InlineData("if (true) label = \"fixed\"; service.Show(label);")]
    [InlineData("if (label == null) label = \"a\"; else { label = \"b\"; } service.Show(label);")]
    [InlineData("(label, _) = (\"fixed\", 1); service.Show(label);")]
    public void DropsInvalidHandoffsOnly(string body)
    {
        var report = Scan(body);
        Unlinked(report);
        Assert.DoesNotContain(report.Evidence.OfType<DotnetEvidence>(), e => e.RuleId == CsharpDocument.Forwarded);
    }

    [Theory]
    [InlineData("service.Show(label); label = \"fixed\";")]
    [InlineData("if (false) label = \"fixed\"; service.Show(label);")]
    [InlineData("#if false\nlabel = \"fixed\";\n#endif\nservice.Show(label);")]
    public void OnlyPriorReachableWritesAffectTheArgument(string body)
    {
        Assert.Equal("propagated", Assert.Single(Scan(body).SecurityPaths!).State);
    }

    [Theory]
    [InlineData("if (label == \"\") label = \"fixed\";")]
    [InlineData("#if FLAG\nlabel = \"fixed\";\n#endif")]
    [InlineData("Update(ref label);")]
    public void PreservesUncertainWritesAtEitherHop(string write)
    {
        foreach (var report in new[] { Scan(write + "\nservice.Show(label);"), Relay(write) })
        {
            var path = Assert.Single(report.SecurityPaths!);
            Assert.Equal("unknown", path.State);
            Assert.Contains("handoff_parameter_may_have_changed", path.UncertaintyReasons!);
        }
    }

    [Fact]
    public void ConditionalWritesAtTheFinalUseDoNotClaimCertainPropagation()
    {
        var path = Assert.Single(Scan(service: Service.Replace("logger.LogWarning", "if (message == null) message = string.Empty; logger.LogWarning")).SecurityPaths!);
        Assert.Equal("unknown", path.State);
        Assert.Contains("handoff_parameter_may_have_changed", path.UncertaintyReasons!);
    }

    [Fact]
    public void AnUnresolvedBuildConditionStaysVisible()
    {
        var path = Assert.Single(Scan("#if FLAG\nservice.Show(label);\n#endif").SecurityPaths!);
        Assert.Equal("unknown", path.State);
        Assert.Contains("handoff_call_condition_unresolved", path.UncertaintyReasons!);
    }

    private static EvidenceReport Relay(string before) => Scan(service: $$"""
        public class ReportService : IReportService {
            private readonly ReportStore store;
            public void Show(string label) {
                {{before}}
                store.Save(label);
            }
        }
        public class ReportStore {
            private readonly ILogger<ReportStore> logger;
            public void Save(string text) { logger.LogWarning(text); }
        }
        """);

    [Fact]
    public void SecondHopMustStillCarryTheOriginalParameter()
    {
        Unlinked(Relay("label = \"fixed\";"));
        Unlinked(Relay("return;"));
        var path = Assert.Single(Relay("").SecurityPaths!);
        Assert.Contains("two_formal_parameter_hops", path.UncertaintyReasons!);
    }

    [Fact]
    public void ResolvesEachNamespaceInItsOwnFile()
    {
        const string contract = "namespace A { " + Contract + " } namespace B { " + Contract + " }";
        const string implementation = "namespace B { " + Service + " }";
        Unlinked(Scan(receiver: "A.IReportService", contract: contract, service: implementation));
        Unlinked(Scan(imports: "using A;", contract: contract, service: implementation));
        var both = implementation + " namespace A { " + Service + " }";
        var path = Assert.Single(Scan(imports: "using A;", contract: contract, service: both).SecurityPaths!);
        Assert.Equal("propagated", path.State);
        Unlinked(Scan(imports: "using A; using B;", contract: contract, service: both));
    }

    [Fact]
    public void KeepsConstructedContractIdentity()
    {
        const string contract = "public interface IReportService<T> { void Show(string label); }";
        string service = Service.Replace("IReportService", "IReportService<int>");
        Unlinked(Scan(receiver: "IReportService<string>", contract: contract, service: service));
        Assert.Single(Scan(receiver: "IReportService<int>", contract: contract, service: service).SecurityPaths!);
    }

    [Fact]
    public void ResolvesGenericArgumentsInTheDeclaringScope()
    {
        const string contract = "namespace A { public class Item {} } namespace B { public class Item {} } " +
            "public interface IReportService<T> { void Show(string label); }";
        string service = "using B; " + Service.Replace("IReportService", "IReportService<Item>");
        Unlinked(Scan(receiver: "IReportService<Item>", imports: "using A;", contract: contract, service: service));
        Assert.Single(Scan(receiver: "IReportService<B.Item>", contract: contract, service: service).SecurityPaths!);
    }

    [Fact]
    public void ChecksTheDeclaredSignatureBeforeSelectingAnImplementation()
    {
        Unlinked(Scan(contract: "public interface IReportService { void Show(string label, int level = 0); }",
            service: Service.Replace("private readonly", "public void Show(string label, int level = 0) {} private readonly")));
        Unlinked(Scan(service: Service.Replace("Show(string", "Show(int")));
        Unlinked(Scan(service: Service + " public class Other : IReportService { public void Show(string label) {} }"));
        var overloaded = Service.Replace("private readonly", "public void Show(int value) {} private readonly");
        Assert.Single(Scan(service: overloaded).SecurityPaths!);
    }

    [Theory]
    [InlineData("this.service.Show((label));")]
    [InlineData("var a = label; var b = (a); service.Show(label: b);")]
    [InlineData("var copy = label; label = \"fixed\"; service.Show(copy);")]
    [InlineData("var service = new Other(); this.service.Show(label);")]
    [InlineData("string alias; alias = (label); service.Show(alias);")]
    [InlineData("var copy = \"fixed\"; copy = label; service.Show(copy);")]
    [InlineData("if (false) label = \"fixed\"; service.Show(label);")]
    public void ResolvesTheValueAtCopyTimeAndExplicitReceivers(string body)
    {
        var report = Scan(body);
        var path = Assert.Single(report.SecurityPaths!);
        Assert.Equal("propagated", path.State);
        Assert.Contains(path.Steps, s => s.Symbol?.StartsWith("argument ", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData("var copy = label; copy = \"fixed\"; service.Show(copy);")]
    [InlineData("var copy = \"fixed\"; service.Show(copy);")]
    [InlineData("var service = new Other(); service.Show(label);")]
    [InlineData("service.Show(message: label);")]
    [InlineData("service.Show(ref label);")]
    [InlineData("Action a = () => service.Show(label);")]
    [InlineData("foreach (var service in new[] { new Other() }) service.Show(label);")]
    [InlineData("object value = new Other(); if (value is Other service) service.Show(label);")]
    public void RejectsStaleCopiesShadowedMembersAndUnboundCalls(string body) => Unlinked(Scan(body));

    [Fact]
    public void NamedArgumentsMapByContractSlotIncludingOptionalParameters()
    {
        const string declaration = "public interface IReportService { void Show(string note, string value, int level = 0); }";
        var implementation = Service.Replace("Show(string message)", "Show(string prefix, string message, int level)");
        EvidenceReport Run(string call) => Scan(call, contract: declaration, service: implementation);
        Assert.Single(Run("service.Show(value: label, note: \"a: b\");").SecurityPaths!);
        Assert.Single(Run("service.Show(\"a: b\", label);").SecurityPaths!);
        Unlinked(Run("service.Show(note: label, value: \"fixed\");"));
        Unlinked(Run("service.Show(value: label);"));
        Unlinked(Run("service.Show(value: label, value: \"fixed\");"));
    }

    [Fact]
    public void KeepsDistinctProjectionsAndRejectsReplacedOrComputedMembers()
    {
        using var repo = new TestRepository();
        repo.Write("Filter.cs", """
            public record Filter(string Title) {
                public string Label { get; set; }
                public string Fixed => "fixed";
            }
            """);
        repo.Write("Route.cs", """
            using Microsoft.AspNetCore.Mvc;
            public class RouteController(IReportService service) : ControllerBase {
                [HttpGet] public void Run([FromQuery] Filter input) {
                    var model = input;
                    service.Show(model.Title);
                    var copy = input.Label;
                    service.Show(copy);
                    input.Label = "fixed";
                    service.Show(input.Label);
                    service.Show(model.Label);
                    service.Show(input.Fixed);
                }
            }
            """);
        repo.Write("Service.cs", "using Microsoft.Extensions.Logging;\n" + Contract + Service);
        var report = repo.Evidence();
        var forwarded = report.Evidence.OfType<DotnetEvidence>().Where(e => e.RuleId == CsharpDocument.Forwarded).ToArray();
        Assert.Equal(["Title", "Label"], forwarded.Select(e => e.Captures!["controller_member"].Text).OrderDescending());
        Assert.DoesNotContain(forwarded, e => e.Captures!.Keys.Any(k => k.StartsWith("additional_", StringComparison.Ordinal)));
        Assert.Equal(2, report.SecurityPaths!.Length);
    }

    [Fact]
    public void MinimalApiPreservesTheActualSourceAndItsInjectedReceiver()
    {
        using var repo = new TestRepository();
        repo.Write("Program.cs", """
            using Microsoft.AspNetCore.Mvc;
            app.MapGet("/show", ([FromQuery] string label, [FromServices] IReportCommand command) => {
                var copy = label;
                command.Show(copy);
            });
            app.MapGet("/other", ([FromQuery] string label, [FromQuery] IReportCommand command) => command.Show(label));
            """);
        repo.Write("Command.cs", "using Microsoft.Extensions.Logging;\n" + (Contract + Service).Replace("ReportService", "ReportCommand"));
        var report = repo.Evidence();
        var forwarded = Assert.Single(report.Evidence.OfType<DotnetEvidence>(), e => e.RuleId == CsharpDocument.Forwarded);
        var source = Assert.Single(report.Evidence.OfType<DotnetEvidence>(), e => e.RuleId == CsharpDocument.Minimal && e.Location.Start.Line == 2);
        Assert.Equal(source.Id, Assert.Single(forwarded.RelatedEvidence!));
        Assert.Contains("minimal-api-handoff", forwarded.Tags);
        Assert.Equal(2, Assert.Single(report.SecurityPaths!).Steps[0].Location.Start.Line);
    }

    [Fact]
    public void PartialMembersUseTheirOwnImportsAndProject()
    {
        using var repo = new TestRepository();
        repo.Write("App/App.csproj", "<Project />");
        repo.Write("Other/Other.csproj", "<Project />");
        repo.Write("App/Routes/Route.cs", """
            using Microsoft.AspNetCore.Mvc;
            public partial class RouteController : ControllerBase {
                [HttpGet] public void Run([FromQuery] string label) { handler.Show(label); }
            }
            """);
        const string fields = "using Domain; public partial class RouteController { readonly IReportHandler handler; }";
        repo.Write("Other/Fields.cs", fields);
        repo.Write("App/Handler.cs", "using Microsoft.Extensions.Logging; namespace Domain; " + (Contract + Service).Replace("ReportService", "ReportHandler"));
        Unlinked(repo.Evidence());
        repo.Write("App/Fields.cs", fields);
        Assert.Single(repo.Evidence().SecurityPaths!);
    }

    [Theory]
    [InlineData("Routes/Route.cs", 5)]
    [InlineData("Processing/Relay.cs", 5)]
    public void ChangedCallsSurviveGroupingAtBothHops(string changed, int line)
    {
        using var repo = new TestRepository();
        repo.Write("Routes/Route.cs", """
            using Microsoft.AspNetCore.Mvc;
            public class RouteController(Relay relay) : ControllerBase {
                [HttpGet] public void Run([FromQuery] string label) {
                    relay.Run(label);
                    relay.Run(label);
                }
            }
            """);
        repo.Write("Processing/Relay.cs", """
            public class Relay(IReportService service) {
                public void Run(string value) {
                    var copy = value;
                    service.Show(label: copy);
                    service.Show(label: copy);
                }
            }
            """);
        repo.Write("Reports/Report.cs", "using Microsoft.Extensions.Logging;\n" + Contract + Service);
        repo.Write("Elsewhere/Unrelated.cs", "class Unrelated {}");
        var original = Assert.Single(repo.Evidence().SecurityPaths!);
        Assert.Contains(original.Steps, s => s.Symbol == "intermediate parameter value");
        Assert.Contains(original.Steps, s => s.Symbol == "alternate controller site label");
        Assert.Contains(original.Steps, s => s.Symbol == "alternate service site copy");
        var change = new ChangedFile(changed, "modified", ChangedLines: [new(line, line)]);
        var full = Assert.Single(repo.Evidence(repo.Changes("full", change)).SecurityPaths!);
        Assert.Equal(original.Id, full.Id);
        Assert.Contains(full.Steps, s => s.Location.Path == changed && s.Location.Start.Line == line);
        Assert.Single(repo.Scan(repo.Changes("full", change))["security_paths"]!.AsArray());
        var impact = repo.Evidence(repo.Changes("impact", change));
        Assert.Equal(original.Id, Assert.Single(impact.SecurityPaths!).Id);
        Assert.Contains(impact.ImpactScope!.IncludedFiles!, f => f.Path == "Reports/Report.cs" && f.Reason == "resolved_handoff");
        Assert.DoesNotContain(impact.Coverage, f => f.Path == "Elsewhere/Unrelated.cs");
        Assert.Empty(repo.Evidence(repo.Changes("files", change)).SecurityPaths!);
    }

    [Fact]
    public void PartialImplementationCanDeclareTheInterfaceAndMethodSeparately()
    {
        using var repo = new TestRepository();
        repo.Write("Route.cs", """
            using Microsoft.AspNetCore.Mvc;
            public class RouteController(IReportService service) : ControllerBase {
                [HttpGet] public void Show([FromQuery] string label) => service.Show(label);
            }
            """);
        repo.Write("Contract.cs", Contract + " public partial class ReportService : IReportService {}");
        repo.Write("Method.cs", "using Microsoft.Extensions.Logging;\n" +
            Service.Replace("class ReportService : IReportService", "partial class ReportService"));
        Assert.Single(repo.Evidence().SecurityPaths!);
        repo.Write("First.csproj", "<Project />");
        repo.Write("Second.csproj", "<Project />");
        Unlinked(repo.Evidence());
    }

    [Fact]
    public void MultipleApplicableOptionalSignaturesAreUnresolved()
    {
        const string contract = """
            public interface IReportService {
                void Show(string label, int level = 0);
                void Show(string label, bool enabled = true);
            }
            """;
        string service = Service.Replace("Show(string message)", "Show(string message, int level)")
            .Replace("private readonly", "public void Show(string message, bool enabled) {} private readonly");
        Unlinked(Scan(contract: contract, service: service));
        Assert.Single(Scan("service.Show(label, level: 1);", contract: contract, service: service).SecurityPaths!);
    }

    [Theory]
    [InlineData("var alias = message;", "propagated")]
    [InlineData("var alias = (message);", "propagated")]
    [InlineData("var alias = message; message = \"fixed\";", "propagated")]
    [InlineData("if (message == null) message = \"fixed\"; var alias = message;", "unknown")]
    [InlineData("var alias = message; if (message == null) alias = \"fixed\";", "unknown")]
    [InlineData("var alias = message; Update(ref alias);", "unknown")]
    public void ValidatesEachCalleeCopyAtTheTimeItIsRead(string body, string state)
    {
        var report = Scan(service: Service.Replace("logger.LogWarning(message);", body + " logger.LogWarning(alias);"));
        Assert.Equal(state, Assert.Single(report.SecurityPaths!).State);
    }

    [Fact]
    public void SelectsTheImplementationForTheDeclaredReceiver()
    {
        string explicitLog = Service.Replace("public void Show", "public void Show(string value) {} void IReportService.Show");
        string publicLog = Service.Replace("public void Show", "void IReportService.Show(string value) {} public void Show");
        Assert.Single(Scan(service: explicitLog).SecurityPaths!);
        Unlinked(Scan(service: publicLog));
        Assert.Single(Scan(receiver: "ReportService", service: publicLog).SecurityPaths!);
        Unlinked(Scan(receiver: "ReportService", service: explicitLog));
    }

    [Fact]
    public void ChecksSiblingArgumentsAndStopsAtUnresolvedGenericOverloads()
    {
        var overloads = Service.Replace(" : IReportService", "")
            .Replace("public void Show(string message)", "public void Show(object x, int y) {} public void Show(string message, string y)");
        EvidenceReport Run(string args, string implementation) =>
            Scan("service.Show(" + args + ");", receiver: "ReportService", service: implementation);
        Unlinked(Run("label, 0", overloads));
        Unlinked(Run("label, Other()", overloads));
        Assert.Single(Run("label, \"ok\"", overloads).SecurityPaths!);
        var generic = overloads.Replace("Show(object x, int y)", "Show<T>(string x, T y)").Replace("message, string y", "message, object y");
        Unlinked(Run("label, 0", generic));
        Unlinked(Run("label, Other()", generic));
    }

    [Fact]
    public void BindsClosedContractTypesByPositionIncludingNamedArguments()
    {
        const string contract = "public interface IReportService<TKey, TValue> { void Show(TValue label, TKey key); }";
        var implementation = Service.Replace(": IReportService", ": IReportService<int, string>")
            .Replace("string message)", "string message, int id)");
        EvidenceReport Run(string type) => Scan("service.Show(key: 1, label: label);", type, contract, implementation);
        Assert.Single(Run("IReportService<int, System.String>").SecurityPaths!);
        Unlinked(Run("IReportService<string, int>"));
        Unlinked(Run("IReportService<int, List<string>>"));
    }

    [Fact]
    public void ExcludesIncompatibleFixedParametersOnAnOtherwiseGenericOverload()
    {
        var implementation = Service.Replace("private readonly", "public void Show<T>(int level, T data) {} private readonly")
            .Replace("string message)", "string message, int id)");
        Assert.Single(Scan("service.Show(label, 1);", "ReportService", service: implementation).SecurityPaths!);
        Unlinked(Scan("service.Show(label, 1);", "ReportService", service: implementation.Replace("int level", "string level")));
    }

    private const string Registration = "builder.Services.AddScoped<IReportService, ReportService>();";

    private static EvidenceReport Registered(string registration, ScanProfile profile, string site = "IReportService service",
        string startup = "Program.cs", string before = "")
    {
        using var repo = new TestRepository();
        repo.Write("Routes.cs", $$"""
            using Microsoft.AspNetCore.Mvc;
            public class ReportController({{site}}) : ControllerBase {
                [HttpGet] public void Run([FromQuery] string label) { {{before}} service.Show(label); }
            }
            """);
        repo.Write("Contract.cs", Contract);
        repo.Write("Service.cs", "using Microsoft.Extensions.Logging;\n" + Service +
            " public class Other : IReportService { public void Show(string label) {} }");
        repo.Write(startup, $$"""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            var builder = WebApplication.CreateBuilder(args);
            {{registration}}
            """);
        return Scanner.Evidence(repo.Repository, false, 2, null, profile);
    }

    [Theory]
    [InlineData("AddScoped")]
    [InlineData("AddSingleton")]
    [InlineData("AddTransient")]
    public void UniqueExplicitStartupRegistrationCanDisambiguateInjection(string lifetime)
    {
        var report = Registered(Registration.Replace("AddScoped", lifetime), new());
        Assert.Contains("runtime_dispatch_unverified", Assert.Single(report.SecurityPaths!).UncertaintyReasons!);
        var item = Assert.Single(report.Evidence.OfType<DotnetEvidence>(), e => e.RuleId == CsharpDocument.Forwarded);
        Assert.Contains("explicit-service-registration", item.Tags);
        Unlinked(Registered(Registration.Replace(", ReportService>", ", Other>"), new()));
    }

    [Fact]
    public void MinimalApiRegistrationAppliesOnlyToExplicitServiceParameters()
    {
        using var repo = new TestRepository();
        repo.Write("Program.cs", $$"""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            var builder = WebApplication.CreateBuilder(args);
            {{Registration}}
            var app = builder.Build();
            app.MapGet("/show", ([FromQuery] string label, [FromServices] IReportService service) => service.Show(label));
            app.MapGet("/other", ([FromQuery] string label, [FromQuery] IReportService service) => service.Show(label));
            """);
        repo.Write("Service.cs", "using Microsoft.Extensions.Logging;\n" + Contract + Service +
            " public class Other : IReportService { public void Show(string label) {} }");
        Assert.Equal(7, Assert.Single(repo.Evidence().SecurityPaths!).Steps[0].Location.Start.Line);
    }

    [Fact]
    public void StopExamplesAreBoundedAndDoNotChangeTheReport()
    {
        using var repo = new TestRepository();
        repo.Write("Route.cs", """
            using Microsoft.AspNetCore.Mvc;
            public class RouteController(IReportService service) : ControllerBase {
                [HttpGet] public void Run([FromQuery] string label) {
                    service.Show(label);
                    service.Show(label);
                    service.Show(label);
                    service.Show(label);
                }
            }
            """);
        repo.Write("Contract.cs", Contract);
        var profile = new ScanProfile();
        var report = ScanReport.Read(repo.Repository, false, 2, null, profile);
        Assert.Equal(repo.Scan().ToJsonString(), report.ToJsonString());
        var stop = profile.Result()["csharp_handoff_stops"]!["missing_implementation"]!;
        Assert.Equal(4, (int)stop["count"]!);
        Assert.Equal(new[] { 4, 5, 6 }, stop["examples"]!.AsArray().Select(s => (int)s!["line"]!));
    }

    [Theory]
    [InlineData("", "multiple_implementations")]
    [InlineData("if (enabled) " + Registration, "ambiguous_registration")]
    [InlineData(Registration + "builder.Services.AddSingleton<IReportService, Other>();", "ambiguous_registration")]
    [InlineData(Registration + "builder.Services.AddScoped<IReportService>(factory);", "ambiguous_registration")]
    [InlineData(Registration + "builder.Services.AddScoped(typeof(IReportService), typeof(Other));", "ambiguous_registration")]
    [InlineData("other.Services.AddScoped<IReportService, ReportService>();", "ambiguous_registration")]
    public void ExplainsAmbiguousDispatchWithoutMakingAPath(string startup, string reason)
    {
        var profile = new ScanProfile();
        Unlinked(Registered(startup, profile));
        var stop = profile.Result()["csharp_handoff_stops"]![reason]!;
        Assert.Equal(1, (int)stop["count"]!);
        Assert.Equal("Routes.cs", (string?)stop["examples"]![0]!["path"]);
    }

    [Fact]
    public void RegistrationCannotSelectForKeyedReassignedLocalOrUnrelatedReceivers()
    {
        Unlinked(Registered(Registration, new(), site: "[FromKeyedServices(1)] IReportService service"));
        Unlinked(Registered(Registration, new(), before: "service = new Other();"));
        Unlinked(Registered(Registration, new(), site: "", before: "IReportService service = new Other();"));
        Unlinked(Registered(Registration, new(), startup: "other/Program.cs"));
    }

    [Fact]
    public void HopLimitIsLocalToTheScanAndKeepsShorterPathsStable()
    {
        using var repo = new TestRepository();
        repo.Write("Route.cs", """
            using Microsoft.AspNetCore.Mvc;
            public class RouteController(Layer1 first) : ControllerBase {
                [HttpGet] public void Run([FromQuery] string label) => first.Run(label);
            }
            """);
        for (int i = 1; i <= 8; i++)
        {
            string next = i < 8 ? $", Layer{i + 1} next" : "";
            string call = i < 8 ? "next.Run(label);" : "";
            repo.Write($"Layer{i}.cs", $$"""
                using Microsoft.Extensions.Logging;
                public class Layer{{i}}(ILogger<Layer{{i}}> logger{{next}}) {
                    public void Run(string label) { logger.LogWarning(label); {{call}} }
                }
                """);
        }
        var baseline = repo.Evidence().SecurityPaths!;
        Assert.Equal(3, baseline.Length);
        string[] depths = ["two", "three", "four", "five", "six", "seven"];
        for (int hops = 2; hops <= 7; hops++)
        {
            var profile = new ScanProfile();
            var paths = Scanner.Evidence(repo.Repository, false, 2, null, profile, csharpHops: hops).SecurityPaths!;
            var limit = profile.Result()["csharp_handoff_stops"]!["hop_limit"]!;
            Assert.Equal(1, (int)limit["count"]!);
            Assert.Equal($"Layer{hops}.cs", (string?)limit["examples"]![0]!["path"]);
            Assert.Equal(hops, paths.Length);
            Assert.Contains(paths, p => p.UncertaintyReasons!.Contains(depths[hops - 2] + "_formal_parameter_hops"));
            Assert.Equal(Math.Min(hops, 3), paths.Select(p => p.Id).Intersect(baseline.Select(p => p.Id)).Count());
        }
        Assert.Equal(3, repo.Evidence().SecurityPaths!.Length);
        foreach (int hops in new[] { 1, 8 })
            Assert.Throws<ArgumentException>(() => Scanner.Evidence(repo.Repository, false, 1, null, csharpHops: hops));
    }

    [Fact]
    public void InventoryRetainsCustomDepthWithSharedSyntaxCache()
    {
        using var source = new TestRepository();
        using var output = new TestRepository();
        source.Write("Example.cs", "class Example {}");
        var syntax = Path.Combine(output.Root, "syntax");
        foreach (int hops in new[] { 7, 3, 2 })
        {
            string inventory = Path.Combine(output.Root, $"inventory-{hops}");
            ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _, syntaxCachePath: syntax, csharpHops: hops);
            var scan = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "scan-cache.json")))!["scan"]!;
            Assert.Equal(hops == 3 ? (int?)null : hops, (int?)scan["coverage"]!["csharp_hops"]);
        }
    }

    [Fact]
    public void GroupsRepeatedSitesAcrossThreeCallsAndStopsAtCycles()
    {
        using var repo = new TestRepository();
        repo.Write("Routes.cs", """
            using Microsoft.AspNetCore.Mvc;
            public class RouteController(First first) : ControllerBase {
                [HttpGet] public void Run([FromQuery] string label) { first.Run(label); first.Run(label); }
            }
            """);
        repo.Write("First.cs", "public class First(Second second) { public void Run(string a) { second.Run(a); second.Run(a); } }");
        repo.Write("Second.cs", """
            public class Second(First first, IReportService service) {
                public void Run(string b) {
                    first.Run(b);
                    service.Show(b);
                    service.Show(b);
                }
            }
            """);
        repo.Write("Reports.cs", "using Microsoft.Extensions.Logging;\n" + Contract + Service);
        var report = repo.Evidence();
        var path = Assert.Single(report.SecurityPaths!);
        Assert.Contains("three_formal_parameter_hops", path.UncertaintyReasons!);
        Assert.Equal(3, report.Evidence.OfType<DotnetEvidence>().Count(e => e.RuleId == CsharpDocument.Forwarded));
        Assert.Contains(path.Steps, s => s.Symbol == "intermediate parameter b");
        Assert.Contains(path.Steps, s => s.Symbol == "alternate service2 site b" && s.Location.Start.Line == 5);
        var change = new ChangedFile("Second.cs", "modified", ChangedLines: [new(5, 5)]);
        Assert.Equal(path.Id, Assert.Single(repo.Evidence(repo.Changes("impact", change)).SecurityPaths!).Id);
        repo.Write("First.cs", """
            public class First(Bridge bridge) { public void Run(string a) { bridge.Run(a); } }
            public class Bridge(Second second) { public void Run(string value) { second.Run(value); } }
            """);
        Unlinked(repo.Evidence());
        repo.Write("First.cs", "public class First(Second second) { public void Run(string a) { a = \"fixed\"; second.Run(a); } }");
        Unlinked(repo.Evidence());
    }
    [Theory]
    [InlineData("ref string slot = ref label; slot = \"fixed\"; service.Show(label);", null)]
    [InlineData("ref var slot = ref label; if (label.Length == 0) slot = \"fixed\"; service.Show(label);", "unknown")]
    [InlineData("ref string first = ref label; ref string second = ref first; second = \"fixed\"; service.Show(label);", null)]
    [InlineData("string other = \"other\"; ref var slot = ref label; slot = ref other; slot = \"fixed\"; service.Show(label);", "propagated")]
    [InlineData("string other = \"other\"; ref var slot = ref other; slot = ref label; slot = \"fixed\"; service.Show(label);", null)]
    [InlineData("string other = \"other\"; ref var slot = ref (label.Length == 0 ? ref label : ref other); slot = \"fixed\"; service.Show(label);", "unknown")]
    [InlineData("ref readonly var slot = ref label; service.Show(slot);", "propagated")]
    [InlineData("string saved = label; ref var slot = ref label; slot = \"fixed\"; service.Show(saved);", "propagated")]
    [InlineData("ref var slot = ref label; service.Show(label); slot = \"fixed\";", "propagated")]
    public void ResolvesMutationsThroughRefStorageAtTheCall(string body, string? state)
    {
        var paths = Scan(body).SecurityPaths!;
        if (state == null) Assert.Empty(paths);
        else Assert.Equal(state, Assert.Single(paths).State);
    }

    [Theory]
    [InlineData("slot = \"fixed\";", null)]
    [InlineData("if (message.Length == 0) slot = \"fixed\";", "unknown")]
    [InlineData("", "propagated")]
    public void AppliesTheSameRefWriteRulesInsideAReceiver(string write, string? state)
    {
        var source = Service.Replace("logger.LogWarning(message);", $"ref string slot = ref message; {write} logger.LogWarning(slot);");
        var paths = Scan(service: source).SecurityPaths!;
        if (state == null) Assert.Empty(paths);
        else Assert.Equal(state, Assert.Single(paths).State);
    }

    [Theory]
    [InlineData("builder.Services.Replace(ServiceDescriptor.Scoped<IReportService, Other>());")]
    [InlineData("builder.Services.RemoveAll<IReportService>();")]
    [InlineData("builder.Services.Add(ServiceDescriptor.Scoped<IReportService, Other>());")]
    [InlineData("builder.Services.Clear();")]
    public void ServiceCollectionMutationsVetoTheEarlierTarget(string mutation)
    {
        Unlinked(Registered(Registration + mutation, new()));
    }

    [Fact]
    public void UsesTheProviderBuiltForTheRouteAndRecordsTheRegistration()
    {
        const string preview = "var preview = WebApplication.CreateBuilder(args); ";
        const string build = "var provider = builder.Services.BuildServiceProvider();";
        var report = Registered(preview + Registration + build, new());
        var path = Assert.Single(report.SecurityPaths!);
        Assert.Contains(path.Steps, s => s.Location.Path == "Program.cs" && s.Symbol == "service registration ReportService");
        Unlinked(Registered(preview + Registration.Replace("builder.", "preview.") + build, new()));
        Assert.Single(Registered("builder.Services.AddScoped<IReportService>(sp => new ReportService());", new()).SecurityPaths!);
    }

    [Fact]
    public void FollowsTupleSlotsAndTreatsNullConditionalReceiversAsConditional()
    {
        Assert.Equal("propagated", Assert.Single(Scan("var (caption, _) = (label, \"fixed\"); service.Show(caption);").SecurityPaths!).State);
        Assert.Equal("propagated", Assert.Single(Scan("string caption; (caption, _) = (label, \"fixed\"); service.Show(caption);").SecurityPaths!).State);
        Assert.Equal("unknown", Assert.Single(Scan("service?.Show(label);").SecurityPaths!).State);
        Unlinked(Scan("IReportService local = null; local?.Show(label);"));
    }

    [Fact]
    public void NestedProjectionRequiresDataMembersAndAnUnchangedParent()
    {
        using var repo = new TestRepository();
        repo.Write("Report.cs", "using Microsoft.Extensions.Logging; " + Contract + Service);
        string route = """
            using Microsoft.AspNetCore.Mvc;
            public record Page(string Caption);
            public class Model { public Page Page { get; set; } }
            public class ReportController(IReportService report) : ControllerBase {
                [HttpGet] public void Run([FromQuery] Model model) { report.Show(model.Page.Caption); }
            }
            """;
        repo.Write("Route.cs", route);
        var path = Assert.Single(repo.Evidence().SecurityPaths!);
        Assert.Equal("propagated", path.State);

        repo.Write("Route.cs", route.Replace("report.Show", "model.Page = new Page(\"fixed\"); report.Show"));
        Assert.Empty(repo.Evidence().SecurityPaths!);

        repo.Write("Route.cs", route.Replace("{ get; set; }", "=> new Page(\"fixed\");"));
        Assert.Empty(repo.Evidence().SecurityPaths!);
    }

    [Fact]
    public void OnlyExhaustiveConstantSwitchesBreakTheOriginalFlow()
    {
        const string first = "case \"\": label = \"empty\"; break;";
        Unlinked(Scan("switch (label) { " + first + " default: label = \"fixed\"; break; } service.Show(label);"));
        Assert.Equal("unknown", Assert.Single(Scan("switch (label) { " + first + " } service.Show(label);").SecurityPaths!).State);
    }

    [Theory]
    [InlineData("public void Reset(out string label) => label = \"fixed\";", null)]
    [InlineData("public void Reset(out string label) { label = \"fixed\"; }", null)]
    [InlineData("public void Reset(out string label) { label = GetLabel(); }", "unknown")]
    public void RequiresAnExactConstantOutHelperBeforeDroppingTheLink(string helper, string? state)
    {
        using var repo = new TestRepository();
        repo.Write("Controller.cs", """
            using Microsoft.AspNetCore.Mvc;
            public class RouteController(Printer printer) : ControllerBase {
                [HttpGet] public void Run([FromQuery] string label) { printer.Reset(out label); printer.Write(label); }
            }
            """);
        repo.Write("Printer.cs", "using Microsoft.Extensions.Logging; public class Printer(ILogger logger) { public void Write(string label) => logger.LogWarning(label); " + helper + " }");
        var paths = repo.Evidence().SecurityPaths!;
        if (state == null) Assert.Empty(paths);
        else Assert.Equal(state, Assert.Single(paths).State);
    }

}
