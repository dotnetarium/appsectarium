namespace Appsectarium;

internal sealed class ScanContext(List<SourceFile> discovered, ImpactScope? scope, int jobs, bool includeTests, ScanProfile? profile,
    bool includeReviewQuestions = false, CsharpSyntaxCache? csharpSyntax = null, int csharpHops = CsharpScanner.DefaultHops)
{
    public List<SourceFile> Discovered => discovered;
    public bool IncludeReviewQuestions => includeReviewQuestions;
    public bool IncludeTests => includeTests;
    public bool IsImpactScan => scope?.ResultPolicy == "impact_scope";
    internal IEnumerable<string> ImpactChanges => IsImpactScan ? scope!.ChangedFiles.Select(f => f.Path) : [];
    public ScanProfile? Profile => profile;
    internal int CsharpHops { get; } = CsharpScanner.ValidateHops(csharpHops);
    internal CsharpSyntaxCache? CsharpSyntax => csharpSyntax;
    internal JavaProject? JavaTypes { get; set; }
    internal Dictionary<string, bool>? RazorEncoderShadows { get; set; }
    internal HashSet<string>? RazorListCheckedFiles { get; set; }
    public ParallelOptions Workers { get; } = new() { MaxDegreeOfParallelism = jobs };
    public Dictionary<string, ChangedFile>? Changes { get; } = scope?.ResultPolicy == "changed_locations"
        ? scope.ChangedFiles.ToDictionary(f => f.Path, StringComparer.Ordinal) : null;

    internal bool MatchesChangedScope(Location location) => Changes == null ||
        Changes.TryGetValue(location.Path, out var file) &&
        (file.ChangedLines is not { Length: > 0 } lines || Scanner.Overlaps(lines, location));
}
