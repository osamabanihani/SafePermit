using System.Text;
using System.Text.Json;

namespace SafePermit.Web.Ai;

public sealed record LibraryReport(string LibraryId, string LibraryVersion, string Status, int Entries, IReadOnlyDictionary<string, int> ByStatus, IReadOnlyDictionary<string, int> ByCategory,
    IReadOnlyDictionary<string, int> ApprovedByPermitType, int ApprovedBilingual, IReadOnlyList<string> ValidationErrors, IReadOnlyList<LibraryGap> Gaps, bool UsableByAi);

/// <summary>What an entry still needs before it can move to the next review stage.</summary>
public sealed record LibraryGap(string EntryId, string Stage, IReadOnlyList<string> Missing);

public sealed record LibraryChange(string EntryId, string Kind, IReadOnlyList<string> Fields);
public sealed record LibraryDiff(IReadOnlyList<LibraryChange> Changes, IReadOnlyList<string> Violations);

/// <summary>
/// Authoring and review helpers for the hazard library. They report and compare; they never record a review or an approval, because only named people can do that (by editing
/// the file and being named in it). The diff enforces the governance rule that approved content cannot change silently.
/// </summary>
public static class HazardLibraryTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    public static HazardLibraryFile Parse(string json) => JsonSerializer.Deserialize<HazardLibraryFile>(json, Json) ?? throw new JsonException("empty");

    public static LibraryReport Report(HazardLibraryFile f)
    {
        var errors = HazardLibraryValidator.Validate(f);
        var approved = f.Entries.Where(e => e.ReviewStatus == "APPROVED" && e.Active && !e.Unverified).ToList();
        var permitCounts = new SortedDictionary<string, int>();
        foreach (var e in approved) foreach (var t in e.PermitTypes.DefaultIfEmpty("(all types)")) permitCounts[t] = permitCounts.GetValueOrDefault(t) + 1;
        var gaps = new List<LibraryGap>();
        foreach (var e in f.Entries.Where(x => x.ReviewStatus is "DRAFT" or "IN_REVIEW"))
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(e.Name.Ar)) missing.Add("Arabic name");
            if (string.IsNullOrWhiteSpace(e.Description.En)) missing.Add("English description");
            if (string.IsNullOrWhiteSpace(e.Description.Ar)) missing.Add("Arabic description");
            if (e.Controls.Count == 0) missing.Add("at least one control");
            if (e.Controls.Any(c => string.IsNullOrWhiteSpace(c.Text.Ar))) missing.Add("Arabic text for every control");
            if (e.Sources.Count == 0) missing.Add("reference source(s)");
            if (e.PermitTypes.Count == 0) missing.Add("applicable permit types (or confirm it applies to all)");
            if (e.Unverified) missing.Add("remove the unverified marker once an expert has checked the content");
            if (e.ReviewStatus == "DRAFT") missing.Add("independent review (reviewedBy, reviewedAt)");
            missing.Add("approval by a different person (approvedBy, approvedAt)");
            gaps.Add(new LibraryGap(e.Id, e.ReviewStatus == "DRAFT" ? "to IN_REVIEW/APPROVED" : "to APPROVED", missing));
        }
        return new LibraryReport(f.LibraryId, f.LibraryVersion, f.Status, f.Entries.Count,
            f.Entries.GroupBy(e => e.ReviewStatus).ToDictionary(g => g.Key, g => g.Count()), f.Entries.GroupBy(e => e.CategoryKey).ToDictionary(g => g.Key, g => g.Count()), permitCounts,
            approved.Count(e => !string.IsNullOrWhiteSpace(e.Name.Ar) && e.Controls.All(c => !string.IsNullOrWhiteSpace(c.Text.Ar))), errors, gaps,
            errors.Count == 0 && f.Status == "EXPERT_REVIEWED" && approved.Count > 0);
    }

    /// <summary>One row per entry for reviewers to work through in a spreadsheet. Blank columns are for the reviewer. UTF-8 with a byte-order mark so Arabic opens correctly in Excel.</summary>
    public static string ReviewSheetCsv(HazardLibraryFile f)
    {
        var sb = new StringBuilder("﻿");
        sb.AppendLine(string.Join(",", new[] { "Id", "Version", "Status", "Category", "Permit types", "Work tags", "Hazard (EN)", "Hazard (AR)", "Description (EN)", "Description (AR)", "Controls (EN)", "Controls (AR)", "Sources",
            "Reviewed by", "Reviewed at", "Approved by", "Approved at", "Unverified", "Reviewer decision (accept / change / reject)", "Reviewer comments" }.Select(Cell)));
        foreach (var e in f.Entries)
            sb.AppendLine(string.Join(",", new[]
            {
                e.Id, e.Version.ToString(), e.ReviewStatus, e.CategoryKey, string.Join("; ", e.PermitTypes), string.Join("; ", e.WorkTags), e.Name.En, e.Name.Ar, e.Description.En, e.Description.Ar,
                string.Join("\n", e.Controls.Select(c => c.Id + ": " + c.Text.En)), string.Join("\n", e.Controls.Select(c => c.Id + ": " + c.Text.Ar)),
                string.Join("\n", e.Sources.Select(s => s.Title + (string.IsNullOrWhiteSpace(s.Reference) ? "" : " - " + s.Reference))),
                e.ReviewedBy ?? "", e.ReviewedAt?.ToString("yyyy-MM-dd") ?? "", e.ApprovedBy ?? "", e.ApprovedAt?.ToString("yyyy-MM-dd") ?? "", e.Unverified ? "yes" : "no", "", "",
            }.Select(Cell)));
        return sb.ToString();
    }

    private static string Cell(string value)
    {
        var v = value ?? "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v; // never let a cell be read as a formula
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    private static string Fingerprint(HazardEntry e) => JsonSerializer.Serialize(new
    {
        e.CategoryKey, e.Name, e.Description, Controls = e.Controls.Select(c => new { c.Id, c.Text }), PermitTypes = e.PermitTypes.Order(StringComparer.Ordinal), WorkTags = e.WorkTags.Order(StringComparer.Ordinal),
        Sources = e.Sources.Select(s => new { s.Title, s.Reference, s.Url }),
    });

    private static List<string> ChangedFields(HazardEntry a, HazardEntry b)
    {
        var f = new List<string>();
        if (a.CategoryKey != b.CategoryKey) f.Add("category");
        if (JsonSerializer.Serialize(a.Name) != JsonSerializer.Serialize(b.Name)) f.Add("name");
        if (JsonSerializer.Serialize(a.Description) != JsonSerializer.Serialize(b.Description)) f.Add("description");
        if (JsonSerializer.Serialize(a.Controls) != JsonSerializer.Serialize(b.Controls)) f.Add("controls");
        if (!a.PermitTypes.Order().SequenceEqual(b.PermitTypes.Order())) f.Add("permitTypes");
        if (!a.WorkTags.Order().SequenceEqual(b.WorkTags.Order())) f.Add("workTags");
        if (JsonSerializer.Serialize(a.Sources) != JsonSerializer.Serialize(b.Sources)) f.Add("sources");
        if (a.Version != b.Version) f.Add("version");
        if (a.ReviewStatus != b.ReviewStatus) f.Add("reviewStatus");
        if (a.Active != b.Active) f.Add("active");
        if (a.ReviewedBy != b.ReviewedBy || a.ReviewedAt != b.ReviewedAt) f.Add("review");
        if (a.ApprovedBy != b.ApprovedBy || a.ApprovedAt != b.ApprovedAt) f.Add("approval");
        if (a.Unverified != b.Unverified) f.Add("unverified");
        return f;
    }

    /// <summary>
    /// Compares two versions of the library. Violations: an approved entry removed instead of retired; the version lowered; approved content changed without a higher version;
    /// approved content changed while still marked APPROVED without a newer approval date (it must go back to review and be approved again).
    /// </summary>
    public static LibraryDiff Diff(HazardLibraryFile before, HazardLibraryFile after)
    {
        var changes = new List<LibraryChange>(); var violations = new List<string>();
        var old = before.Entries.ToDictionary(e => e.Id); var now = after.Entries.ToDictionary(e => e.Id);
        foreach (var e in after.Entries.Where(e => !old.ContainsKey(e.Id))) changes.Add(new LibraryChange(e.Id, "ADDED", []));
        foreach (var (id, o) in old)
        {
            if (!now.TryGetValue(id, out var n))
            {
                changes.Add(new LibraryChange(id, "REMOVED", []));
                if (o.ReviewStatus == "APPROVED") violations.Add($"{id}: an APPROVED entry was removed; retire it (reviewStatus RETIRED, active false) so its history stays.");
                continue;
            }
            var fields = ChangedFields(o, n);
            if (fields.Count == 0) continue;
            changes.Add(new LibraryChange(id, "CHANGED", fields));
            if (n.Version < o.Version) violations.Add($"{id}: the version went down ({o.Version} to {n.Version}).");
            if (o.ReviewStatus == "APPROVED" && Fingerprint(o) != Fingerprint(n))
            {
                if (n.Version <= o.Version) violations.Add($"{id}: approved content changed but the version was not increased.");
                if (n.ReviewStatus == "APPROVED" && !(n.ApprovedAt > o.ApprovedAt)) violations.Add($"{id}: approved content changed but the entry is still APPROVED without a newer approval; send it back to review.");
            }
        }
        return new LibraryDiff(changes, violations);
    }
}

/// <summary>`--hazard-library validate|report|review-sheet|diff &lt;file&gt; [&lt;other&gt;] [--out path]`: offline authoring aids. Exit 0 ok, 2 problems found or bad arguments.</summary>
public static class HazardLibraryCommand
{
    public static bool IsRun(string[] args) => args.Contains("--hazard-library");

    public static async Task<int> RunAsync(string[] args, TextWriter output)
    {
        var i = Array.IndexOf(args, "--hazard-library");
        var rest = args.Skip(i + 1).TakeWhile(a => !a.StartsWith("--")).ToList();
        string? Arg(string name) { var k = Array.IndexOf(args, name); return k >= 0 && k + 1 < args.Length ? args[k + 1] : null; }
        if (rest.Count < 2) { await output.WriteLineAsync("Usage: --hazard-library validate|report|review-sheet <library.json> [--out file] | diff <old.json> <new.json>. Use absolute paths."); return 2; }
        foreach (var path in rest.Skip(1).Take(rest[0] == "diff" ? 2 : 1)) if (!File.Exists(path)) { await output.WriteLineAsync("File not found: " + Path.GetFullPath(path)); return 2; }
        HazardLibraryFile Load(string path) => HazardLibraryTools.Parse(File.ReadAllText(path));
        try
        {
            switch (rest[0])
            {
                case "validate":
                {
                    var errors = HazardLibraryValidator.Validate(Load(rest[1]));
                    foreach (var e in errors) await output.WriteLineAsync("LIBRARY: " + e);
                    await output.WriteLineAsync(errors.Count == 0 ? "Library is valid (validity is not approval: see the report)." : $"{errors.Count} problem(s).");
                    return errors.Count == 0 ? 0 : 2;
                }
                case "report":
                {
                    var report = HazardLibraryTools.Report(Load(rest[1]));
                    var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                    if (Arg("--out") is { } o) await File.WriteAllTextAsync(o, json); else await output.WriteLineAsync(json);
                    return report.ValidationErrors.Count == 0 ? 0 : 2;
                }
                case "review-sheet":
                {
                    var csv = HazardLibraryTools.ReviewSheetCsv(Load(rest[1]));
                    if (Arg("--out") is { } o) await File.WriteAllTextAsync(o, csv, new UTF8Encoding(false)); else await output.WriteLineAsync(csv);
                    return 0;
                }
                case "diff" when rest.Count >= 3:
                {
                    var diff = HazardLibraryTools.Diff(Load(rest[1]), Load(rest[2]));
                    foreach (var c in diff.Changes) await output.WriteLineAsync($"{c.Kind,-8} {c.EntryId} {string.Join(",", c.Fields)}");
                    foreach (var v in diff.Violations) await output.WriteLineAsync("VIOLATION: " + v);
                    return diff.Violations.Count == 0 ? 0 : 2;
                }
            }
        }
        catch (JsonException ex) { await output.WriteLineAsync("Not valid for the library schema: " + ex.Message); return 2; }
        await output.WriteLineAsync("Unknown command. Use validate, report, review-sheet or diff.");
        return 2;
    }
}
