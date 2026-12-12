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
}
