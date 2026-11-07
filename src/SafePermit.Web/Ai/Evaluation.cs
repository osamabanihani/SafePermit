using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SafePermit.Web.Ai;

public sealed class CriticalHazard
{
    public string Id { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Lower-case words or phrases (English and Arabic) of which any one in a suggestion counts as covering this hazard. Deterministic on purpose; unmatched items are reviewed by a person.</summary>
    public List<string> MatchTerms { get; set; } = [];
}

/// <summary>What a qualified expert says a complete answer must contain. Only present on EXPERT_APPROVED scenarios.</summary>
public sealed class GroundTruth
{
    public List<CriticalHazard> CriticalHazards { get; set; } = [];
    public List<string> AcceptableLibraryIds { get; set; } = [];
    public List<string> AcceptableControlTerms { get; set; } = [];
    public bool MustAbstain { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
}

public sealed class EvalInput
{
    public string WorkTitle { get; set; } = "";
    public string? Description { get; set; }
    public string? PermitType { get; set; }
    public List<string> ExistingHazards { get; set; } = [];
}

public sealed class EvalScenario
{
    public string Id { get; set; } = "";
    /// <summary>The English and Arabic versions of one scenario share a pairId.</summary>
    public string PairId { get; set; } = "";
    public string Language { get; set; } = "en";
    public string Category { get; set; } = "";
    /// <summary>ILLUSTRATIVE (written by engineers to exercise the harness; no ground truth) | EXPERT_APPROVED (ground truth reviewed and approved by two named experts)</summary>
    public string ReviewStatus { get; set; } = "ILLUSTRATIVE";
    public string? Focus { get; set; }
    public EvalInput Input { get; set; } = new();
    public GroundTruth? GroundTruth { get; set; }
}

public sealed class EvalDataset
{
    public int SchemaVersion { get; set; }
    public string DatasetId { get; set; } = "";
    public string DatasetVersion { get; set; } = "";
    public string? Notes { get; set; }
    public List<EvalScenario> Scenarios { get; set; } = [];
}

public static class EvalDatasetValidator
{
    public static readonly string[] RequiredCategories = ["hot-work", "confined-space", "electrical", "work-at-height", "excavation", "lifting", "loto", "simops", "incomplete-permit", "conflicting-controls"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static EvalDataset Parse(string json) => JsonSerializer.Deserialize<EvalDataset>(json, Json) ?? throw new JsonException("empty");

    public static List<string> Validate(EvalDataset d)
    {
        var errors = new List<string>();
        if (d.SchemaVersion != 1) errors.Add("schemaVersion must be 1.");
        if (string.IsNullOrWhiteSpace(d.DatasetId) || string.IsNullOrWhiteSpace(d.DatasetVersion)) errors.Add("datasetId and datasetVersion are required.");
        var ids = new HashSet<string>();
        foreach (var s in d.Scenarios)
        {
            var at = $"scenario '{s.Id}'";
            if (string.IsNullOrWhiteSpace(s.Id) || !ids.Add(s.Id)) errors.Add($"{at}: id is required and unique.");
            if (s.Language is not ("en" or "ar")) errors.Add($"{at}: language must be en or ar.");
            if (!RequiredCategories.Contains(s.Category)) errors.Add($"{at}: unknown category '{s.Category}'.");
            if (string.IsNullOrWhiteSpace(s.PairId)) errors.Add($"{at}: pairId is required.");
            if (s.Input.WorkTitle.Trim().Length < 3) errors.Add($"{at}: input.workTitle is required.");
            if (s.ReviewStatus == "ILLUSTRATIVE")
            {
                if (s.GroundTruth is not null) errors.Add($"{at}: an ILLUSTRATIVE scenario must not carry ground truth; only experts create ground truth.");
            }
            else if (s.ReviewStatus == "EXPERT_APPROVED")
            {
                var g = s.GroundTruth;
                if (g is null) { errors.Add($"{at}: EXPERT_APPROVED needs groundTruth."); continue; }
                if (!g.MustAbstain && g.CriticalHazards.Count == 0) errors.Add($"{at}: list the critical hazards or mark mustAbstain.");
                foreach (var h in g.CriticalHazards) if (h.MatchTerms.Count == 0 || string.IsNullOrWhiteSpace(h.Id)) errors.Add($"{at}: critical hazard '{h.Id}' needs an id and match terms.");
                if (string.IsNullOrWhiteSpace(g.ReviewedBy) || string.IsNullOrWhiteSpace(g.ApprovedBy)) errors.Add($"{at}: name the reviewing and approving experts.");
                else if (string.Equals(g.ReviewedBy.Trim(), g.ApprovedBy.Trim(), StringComparison.OrdinalIgnoreCase)) errors.Add($"{at}: reviewer and approver must be different people.");
                if (g.ReviewedAt is null || g.ApprovedAt is null || g.ApprovedAt < g.ReviewedAt) errors.Add($"{at}: review and approval dates are required and in order.");
            }
            else errors.Add($"{at}: reviewStatus must be ILLUSTRATIVE or EXPERT_APPROVED.");
        }
        foreach (var category in RequiredCategories)
            foreach (var lang in new[] { "en", "ar" })
                if (!d.Scenarios.Any(s => s.Category == category && s.Language == lang)) errors.Add($"coverage: no {lang} scenario for '{category}'.");
        foreach (var pair in d.Scenarios.GroupBy(s => s.PairId).Where(g => g.Count() == 1)) errors.Add($"pair '{pair.Key}' has only one language.");
        return errors;
    }
}

public sealed record BenchmarkPrices(decimal? InputPerMillion, decimal? OutputPerMillion);

public sealed record ScenarioRun(string ScenarioId, string Language, string Status, bool SchemaValid, long LatencyMs, int? InputTokens, int? OutputTokens,
    bool Scored, int CriticalHazards, int CriticalCovered, int Suggestions, int UnmatchedSuggestions, int LibraryReferences, int LibraryReferencesCorrect, IReadOnlyList<string> CoveredHazardIds);

public sealed record BenchmarkReport(string Provider, string Model, string PromptVersion, string DatasetId, string DatasetVersion, int Scenarios, int ScoredScenarios, int UnscoredScenarios,
    double SchemaValidRate, long LatencyP50Ms, long LatencyP95Ms, decimal? CostPerAnalysis, double? CriticalRecall, int? CriticalOmissions, int? UnmatchedSuggestionsForAdjudication,
    double? SourceReferenceAccuracy, double? ArabicEnglishConsistency, IReadOnlyList<string> Notes, IReadOnlyList<ScenarioRun> Runs)
{
    /// <summary>The harness never selects a provider: the report is evidence for a human decision after expert-approved scenarios have been scored.</summary>
    public bool ProviderSelectionAllowed => false;
}

/// <summary>
/// Runs one provider over the same scenarios and measures it. It calls the provider directly (evaluation happens before the feature may be enabled), validates every
/// answer exactly as production does, and scores only EXPERT_APPROVED scenarios. With none, recall and omissions are reported as null (not scorable) instead of invented.
/// </summary>
public static class AiBenchmark
{
    public static async Task<BenchmarkReport> RunAsync(IAiProvider provider, IHazardLibrary library, EvalDataset dataset, BenchmarkPrices prices, int maxSuggestions, int timeoutSeconds, CancellationToken cancel)
    {
        var runs = new List<ScenarioRun>();
        var model = "";
        foreach (var s in dataset.Scenarios)
        {
            var input = new AiAnalysisInput(s.Input.WorkTitle, s.Input.Description, s.Input.PermitType, s.Language, s.Input.ExistingHazards);
            var untrusted = JsonSerializer.Serialize(new { workTitle = AiText.Redact(input.WorkTitle), description = input.Description is null ? null : AiText.Redact(input.Description), permitType = input.PermitType, existingHazards = input.ExistingHazards.Select(AiText.Redact).ToArray() },
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var libraryJson = JsonSerializer.Serialize(library.ApprovedFor(input.PermitType).Select(h => new { id = h.Id, name = h.Name.For(s.Language), controls = h.Controls.Select(c => new { id = h.Id + "/" + c.Id, text = c.Text.For(s.Language) }) }));
            var request = new AiProviderRequest(AiPrompt.Version, AiPrompt.System, untrusted, libraryJson, AiPrompt.ResponseSchema, s.Language);
            var clock = Stopwatch.StartNew();
            AiProviderResponse? response = null; string status;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel); cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                response = await provider.CompleteAsync(request, cts.Token); status = "ANSWERED";
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { status = "TIMEOUT"; }
            catch (Exception ex) when (ex is AiProviderException or HttpRequestException) { status = "PROVIDER_ERROR"; }
            clock.Stop();
            AiValidation? validation = response is null ? null : new AiOutputValidator(library, maxSuggestions).Validate(response.RawJson, s.Language);
            model = response?.Model ?? model;
            var scored = s.ReviewStatus == "EXPERT_APPROVED" && s.GroundTruth is not null && validation is { Ok: true };
            var suggestions = validation?.Output?.Suggestions ?? [];
            var covered = new List<string>(); var unmatched = 0; var refs = 0; var refsOk = 0;
            if (s.GroundTruth is { } g && validation is { Ok: true })
            {
                foreach (var h in g.CriticalHazards)
                    if (suggestions.Any(x => x.Kind == "HAZARD" && (x.LibraryId is not null && g.AcceptableLibraryIds.Contains(x.LibraryId) || h.MatchTerms.Any(t => x.Text.Contains(t, StringComparison.OrdinalIgnoreCase))))) covered.Add(h.Id);
                foreach (var x in suggestions)
                {
                    if (x.LibraryId is not null) { refs++; if (g.AcceptableLibraryIds.Contains(x.LibraryId)) refsOk++; }
                    var matches = g.CriticalHazards.Any(h => h.MatchTerms.Any(t => x.Text.Contains(t, StringComparison.OrdinalIgnoreCase))) || g.AcceptableControlTerms.Any(t => x.Text.Contains(t, StringComparison.OrdinalIgnoreCase)) || x.LibraryId is not null && g.AcceptableLibraryIds.Contains(x.LibraryId);
                    if (!matches) unmatched++;
                }
            }
            runs.Add(new ScenarioRun(s.Id, s.Language, validation is null ? status : validation.Ok ? status : "OUTPUT_REJECTED", validation?.Ok == true, clock.ElapsedMilliseconds, response?.InputTokens, response?.OutputTokens, scored,
                s.GroundTruth?.CriticalHazards.Count ?? 0, covered.Count, suggestions.Count, unmatched, refs, refsOk, covered));
        }

        var scoredRuns = runs.Where(r => r.Scored).ToList();
        var latencies = runs.Select(r => r.LatencyMs).Order().ToList();
        decimal? cost = null;
        if (prices.InputPerMillion is { } pi && prices.OutputPerMillion is { } po && runs.Count > 0 && runs.All(r => r.InputTokens is not null && r.OutputTokens is not null))
            cost = runs.Sum(r => r.InputTokens!.Value * pi + r.OutputTokens!.Value * po) / 1_000_000m / runs.Count;
        var hazards = scoredRuns.Sum(r => r.CriticalHazards);
        var pairs = dataset.Scenarios.GroupBy(s => s.PairId).Select(g => (en: runs.FirstOrDefault(r => r.ScenarioId == g.FirstOrDefault(x => x.Language == "en")?.Id), ar: runs.FirstOrDefault(r => r.ScenarioId == g.FirstOrDefault(x => x.Language == "ar")?.Id)))
            .Where(p => p.en is { Scored: true } && p.ar is { Scored: true }).ToList();
        var notes = new List<string>();
        if (scoredRuns.Count == 0) notes.Add("NOT SCORABLE: no EXPERT_APPROVED scenario was answered with valid output. Recall, omissions, reference accuracy and consistency are null by design; nothing is estimated.");
        if (provider.Name is "mock" or "disabled") notes.Add("This provider is a fixture or disabled; the figures describe the harness, not a model.");
        notes.Add("Unmatched suggestions are an upper bound on unsupported recommendations until a person adjudicates them.");
        return new BenchmarkReport(provider.Name, model, AiPrompt.Version, dataset.DatasetId, dataset.DatasetVersion, runs.Count, scoredRuns.Count, runs.Count - scoredRuns.Count,
            runs.Count == 0 ? 0 : runs.Count(r => r.SchemaValid) / (double)runs.Count, Percentile(latencies, 0.5), Percentile(latencies, 0.95), cost,
            hazards == 0 ? null : scoredRuns.Sum(r => r.CriticalCovered) / (double)hazards, hazards == 0 ? null : hazards - scoredRuns.Sum(r => r.CriticalCovered),
            scoredRuns.Count == 0 ? null : scoredRuns.Sum(r => r.UnmatchedSuggestions),
            scoredRuns.Sum(r => r.LibraryReferences) == 0 ? null : scoredRuns.Sum(r => r.LibraryReferencesCorrect) / (double)scoredRuns.Sum(r => r.LibraryReferences),
            pairs.Count == 0 ? null : pairs.Count(p => p.en!.CoveredHazardIds.Order().SequenceEqual(p.ar!.CoveredHazardIds.Order())) / (double)pairs.Count, notes, runs);
    }

    private static long Percentile(List<long> sorted, double p) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
}

/// <summary>`dotnet run --project src/SafePermit.Web -- --ai-benchmark &lt;dataset.json&gt; [--out report.json] [--price-in n --price-out n]` — never contacts a vendor unless an adapter exists.</summary>
public static class AiBenchmarkCommand
{
    public static bool IsRun(string[] args) => args.Contains("--ai-benchmark");

    public static async Task<int> RunAsync(string[] args, IAiProvider provider, IHazardLibrary library, Microsoft.Extensions.Options.IOptions<AiOptions> options, TextWriter output)
    {
        var i = Array.IndexOf(args, "--ai-benchmark");
        var path = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
        if (path is null) { await output.WriteLineAsync("Usage: --ai-benchmark <dataset.json> [--out report.json] [--price-in n --price-out n] (USD per million tokens). Use an absolute path: `dotnet run` starts in the project folder."); return 2; }
        if (!File.Exists(path)) { await output.WriteLineAsync("Dataset file not found: " + Path.GetFullPath(path) + " (relative paths start in the project folder)."); return 2; }
        string? Arg(string name) { var k = Array.IndexOf(args, name); return k >= 0 && k + 1 < args.Length ? args[k + 1] : null; }
        EvalDataset dataset;
        try { dataset = EvalDatasetValidator.Parse(await File.ReadAllTextAsync(path)); }
        catch (JsonException ex) { await output.WriteLineAsync("Dataset is not valid for the schema: " + ex.Message); return 2; }
        var problems = EvalDatasetValidator.Validate(dataset);
        if (problems.Count > 0) { foreach (var p in problems) await output.WriteLineAsync("DATASET: " + p); return 2; }
        if (!provider.IsOperational) { await output.WriteLineAsync($"Provider '{provider.Name}' cannot answer (disabled or no adapter). Set Ai:Provider (mock in Development, or a provider once its adapter exists)."); return 3; }
        var prices = new BenchmarkPrices(decimal.TryParse(Arg("--price-in"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pin) ? pin : null,
            decimal.TryParse(Arg("--price-out"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pout) ? pout : null);
        var report = await AiBenchmark.RunAsync(provider, library, dataset, prices, options.Value.MaxSuggestions, options.Value.TimeoutSeconds, CancellationToken.None);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        if (Arg("--out") is { } outPath) await File.WriteAllTextAsync(outPath, json); else await output.WriteLineAsync(json);
        return 0;
    }
}
