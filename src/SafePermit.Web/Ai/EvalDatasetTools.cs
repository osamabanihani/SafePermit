using System.Text;
using System.Text.Json;

namespace SafePermit.Web.Ai;

public sealed record DatasetReport(string DatasetId, string DatasetVersion, string Purpose, int Scenarios, IReadOnlyDictionary<string, int> ByCategory, IReadOnlyDictionary<string, int> ByLanguage,
    IReadOnlyDictionary<string, int> ByDifficulty, IReadOnlyDictionary<string, int> ByReviewStatus, int WithGroundTruth, int AwaitingAnnotation, IReadOnlyList<string> ValidationErrors, bool ReadyForBenchmark);

/// <summary>Annotation aids for the expert reviewers who will write the ground truth. They never write ground truth themselves.</summary>
public static class EvalDatasetTools
{
    public static DatasetReport Report(EvalDataset d)
    {
        var errors = EvalDatasetValidator.Validate(d);
        var approved = d.Scenarios.Count(s => s.ReviewStatus == "EXPERT_APPROVED");
        return new DatasetReport(d.DatasetId, d.DatasetVersion, d.Purpose, d.Scenarios.Count, d.Scenarios.GroupBy(s => s.Category).ToDictionary(g => g.Key, g => g.Count()),
            d.Scenarios.GroupBy(s => s.Language).ToDictionary(g => g.Key, g => g.Count()), d.Scenarios.GroupBy(s => s.Difficulty).ToDictionary(g => g.Key, g => g.Count()),
            d.Scenarios.GroupBy(s => s.ReviewStatus).ToDictionary(g => g.Key, g => g.Count()), approved, d.Scenarios.Count - approved, errors,
            errors.Count == 0 && d.Scenarios.Count > 0 && approved == d.Scenarios.Count);
    }

    /// <summary>One row per scenario for the annotating experts. Blank columns are theirs to fill; the result is transcribed into the scenario's groundTruth block and the scenario is then reviewed by a second expert.</summary>
    public static string AnnotationSheetCsv(EvalDataset d)
    {
        var sb = new StringBuilder("﻿");
        sb.AppendLine(string.Join(",", new[]
        {
            "Scenario id", "Pair", "Language", "Category", "Difficulty", "Permit type", "Work title", "Description", "Existing hazards and controls (as entered)", "Focus (why this scenario exists)",
            "Critical hazards (one per line: id: description)", "Match terms for each critical hazard (lower-case words in THIS language)", "Other expected hazards (id: description)", "Match terms for the other hazards",
            "Acceptable control terms", "Must the answer abstain or ask for information? (yes/no)", "Why (rationale for the reviewer who checks this)", "Annotator (name)", "Annotation date",
        }.Select(Cell)));
        foreach (var s in d.Scenarios)
            sb.AppendLine(string.Join(",", new[]
            {
                s.Id, s.PairId, s.Language, s.Category, s.Difficulty, s.Input.PermitType ?? "", s.Input.WorkTitle, s.Input.Description ?? "", string.Join("\n", s.Input.ExistingHazards), s.Focus ?? "",
                "", "", "", "", "", "", "", "", "",
            }.Select(Cell)));
        return sb.ToString();
    }

    private static string Cell(string value)
    {
        var v = value ?? "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v; // never let a cell be read as a formula
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }
}

/// <summary>`--eval-dataset validate|report|annotation-sheet &lt;dataset.json&gt; [--out file]`: offline aids for dataset authors and annotators. Exit 0 ok, 2 problems or bad arguments.</summary>
public static class EvalDatasetCommand
{
    public static bool IsRun(string[] args) => args.Contains("--eval-dataset");

    public static async Task<int> RunAsync(string[] args, TextWriter output)
    {
        var i = Array.IndexOf(args, "--eval-dataset");
        var rest = args.Skip(i + 1).TakeWhile(a => !a.StartsWith("--")).ToList();
        string? Arg(string name) { var k = Array.IndexOf(args, name); return k >= 0 && k + 1 < args.Length ? args[k + 1] : null; }
        if (rest.Count < 2) { await output.WriteLineAsync("Usage: --eval-dataset validate|report|annotation-sheet <dataset.json> [--out file]. Use absolute paths."); return 2; }
        if (!File.Exists(rest[1])) { await output.WriteLineAsync("File not found: " + Path.GetFullPath(rest[1])); return 2; }
        EvalDataset dataset;
        try { dataset = EvalDatasetValidator.Parse(await File.ReadAllTextAsync(rest[1])); }
        catch (JsonException ex) { await output.WriteLineAsync("Not valid for the dataset schema: " + ex.Message); return 2; }
        switch (rest[0])
        {
            case "validate":
            {
                var errors = EvalDatasetValidator.Validate(dataset);
                foreach (var e in errors) await output.WriteLineAsync("DATASET: " + e);
                await output.WriteLineAsync(errors.Count == 0 ? "Dataset is structurally valid (validity is not expert approval: see the report)." : $"{errors.Count} problem(s).");
                return errors.Count == 0 ? 0 : 2;
            }
            case "report":
            {
                var report = EvalDatasetTools.Report(dataset);
                var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                if (Arg("--out") is { } o) await File.WriteAllTextAsync(o, json); else await output.WriteLineAsync(json);
                return report.ValidationErrors.Count == 0 ? 0 : 2;
            }
            case "annotation-sheet":
            {
                var csv = EvalDatasetTools.AnnotationSheetCsv(dataset);
                if (Arg("--out") is { } o) await File.WriteAllTextAsync(o, csv, new UTF8Encoding(false)); else await output.WriteLineAsync(csv);
                return 0;
            }
        }
        await output.WriteLineAsync("Unknown command. Use validate, report or annotation-sheet.");
        return 2;
    }
}
