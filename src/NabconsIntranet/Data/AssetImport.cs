using System.Globalization;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Data;

public sealed class AssetImportRow
{
    public int Line { get; set; }
    public string Ref { get; set; } = "";
    public string What { get; set; } = "";
    /// <summary>New, Changed, Unchanged or Rejected.</summary>
    public string Result { get; set; } = "";
    public List<string> Errors { get; } = new();
    /// <summary>Kept as they are in the portal although the file says otherwise (custody is never overwritten).</summary>
    public List<string> Differences { get; } = new();
    public List<string> Changes { get; } = new();
    internal Asset? New { get; set; }
    internal long ExistingId { get; set; }
    internal Dictionary<string, object?> Set { get; } = new();
}

/// <summary>
/// The asset list import and the ERP value update (DD-09 §6). Files are read in memory: preview, then all rows or none. A re-import never
/// overwrites holder, office, status, condition or serial number: these belong to the portal once a row is in; differences are listed.
/// </summary>
public sealed partial class AssetRegister
{
    public static readonly string[] ImportColumns =
    {
        "AssetTag", "AssetType", "Description", "SerialNoSuggested", "OwnerOrg", "SiteCode", "SiteName", "HolderType", "HolderName", "HolderGroup", "Status", "Condition", "Vendor", "PurchaseDate",
        "PurchaseValue", "NetValue", "FullyDepreciated", "Remarks", "SourceRef", "ReviewNeeded",
    };
    public static readonly string[] ValueColumns = { "AssetTag", "PurchaseValue", "NetValue", "NetValueAsOn" };

    private static readonly Dictionary<string, string> StatusFrom = AssetStatus.Labels.Where(k => k.Key is AssetStatus.InStock or AssetStatus.Issued or AssetStatus.Shared or AssetStatus.OutOfService or AssetStatus.ToVerify or AssetStatus.DisposalRequested or AssetStatus.Untraceable)
        .ToDictionary(k => k.Value, k => k.Key, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> ConditionFrom = AssetCondition.Labels.ToDictionary(k => k.Value, k => k.Key, StringComparer.OrdinalIgnoreCase);

    public static byte[] Template(bool values) => System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(string.Join(",", values ? ValueColumns : ImportColumns) + "\r\n")).ToArray();

    private List<Dictionary<string, string?>> Table(string text, string[] columns, string[] required)
    {
        text = ComplianceImport.Normalise(text);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > o.MaxImportKB * 1024L) throw new WorkflowException($"The file is larger than {o.MaxImportKB:N0} KB.");
        var t = Csv.Parse(text);
        if (t.Count < 2) throw new WorkflowException("The file has no rows.");
        var h = t[0].Select(x => x.Trim()).ToList();
        var unknown = h.Where(x => x.Length > 0 && !columns.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0) throw new WorkflowException("Unknown column(s): " + string.Join(", ", unknown) + ". Download the template for the column names.");
        var missing = required.Where(x => !h.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0) throw new WorkflowException("Missing column(s): " + string.Join(", ", missing) + ".");
        if (t.Count - 1 > o.MaxImportRows) throw new WorkflowException($"At most {o.MaxImportRows:N0} rows per file.");
        return t.Skip(1).Select(r => columns.ToDictionary(c => c, c => { var i = h.FindIndex(x => x.Equals(c, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i < r.Count && !string.IsNullOrWhiteSpace(r[i]) ? r[i].Trim() : null; })).ToList();
    }

    /// <summary>Checks every row against the register, the type list and the saved site mapping. Nothing is written.</summary>
    public List<AssetImportRow> PreviewImport(string text)
    {
        var table = Table(text, ImportColumns, new[] { "AssetTag", "AssetType", "SiteCode", "Status", "Condition", "SourceRef" });
        var types = repo.Types(false).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var sites = repo.Sites().ToDictionary(s => s.SiteCode, s => s, StringComparer.OrdinalIgnoreCase);
        var existing = db.Query<Asset>(AssetRepository.Select + AssetRepository.From);
        var byTag = existing.Where(a => a.Tag != null).ToDictionary(a => a.Tag!, StringComparer.OrdinalIgnoreCase);
        var bySource = existing.Where(a => a.SourceRef != null && a.Source == "Import").GroupBy(a => a.SourceRef!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var serials = existing.Where(a => a.SerialKey != null).GroupBy(a => a.SerialKey!).ToDictionary(g => g.Key, g => g.First().Ref);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<AssetImportRow>();
        for (var n = 0; n < table.Count; n++)
        {
            var v = table[n];
            var row = new AssetImportRow { Line = n + 2, Ref = v["AssetTag"] ?? "(no tag)", What = v["Description"] ?? v["AssetType"] ?? "" };
            rows.Add(row);
            string? X(string label, string col, int max) { try { return T(label, v[col]?.TrimStart('\''), max); } catch (WorkflowException e) { row.Errors.Add(e.Message); return null; } }
            long? Money(string col) { try { return Paise.Parse(decimal.TryParse(v[col], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? decimal.Round(d, 2).ToString(CultureInfo.InvariantCulture) : v[col], col); } catch (WorkflowException e) { row.Errors.Add(e.Message); return null; } }
            var tag = X("Asset tag", "AssetTag", 40)?.ToUpperInvariant(); var source = X("Source reference", "SourceRef", 200);
            if (tag == null && source == null) row.Errors.Add("A row without an asset tag needs a source reference.");
            if (!seen.Add(tag ?? "src:" + source)) row.Errors.Add("This asset is in the file twice.");
            if (v["AssetType"] == null || !types.TryGetValue(v["AssetType"]!, out var type)) { row.Errors.Add($"Asset type \"{v["AssetType"]}\" is not on Assets → Settings."); type = null; }
            if (v["SiteCode"] == null || !sites.TryGetValue(v["SiteCode"]!, out var site)) { row.Errors.Add($"Site code \"{v["SiteCode"]}\" has no office on Assets → Settings."); site = null; }
            if (v["Status"] == null || !StatusFrom.TryGetValue(v["Status"]!, out var status)) { row.Errors.Add($"Status \"{v["Status"]}\" is not known."); status = AssetStatus.ToVerify; }
            var condText = v["Condition"] is { } ct && ct.Equals("Untraceable", StringComparison.OrdinalIgnoreCase) ? "Not recorded" : v["Condition"];
            if (condText == null || !ConditionFrom.TryGetValue(condText, out var cond)) { row.Errors.Add($"Condition \"{v["Condition"]}\" is not known."); cond = AssetCondition.NotRecorded; }
            string? date = null; try { date = Day("Purchase date", v["PurchaseDate"]); } catch (WorkflowException e) { row.Errors.Add(e.Message); }
            var (pv, nv) = (Money("PurchaseValue"), Money("NetValue"));
            var serial = X("Serial number", "SerialNoSuggested", 60); var desc = X("Description", "Description", 300);
            var holder = X("Holder name", "HolderName", 120); var group = X("Holder group", "HolderGroup", 100);
            if (status is AssetStatus.Issued && holder == null) row.Errors.Add("An issued asset needs a holder name.");
            var a = new Asset
            {
                Tag = tag, TypeId = type?.Id ?? 0, Description = desc, SerialNo = serial, OwnerOrg = X("Owner", "OwnerOrg", 80) ?? "NABCONS", OfficeId = site?.OfficeId ?? 0, SiteCode = v["SiteCode"]?.ToUpperInvariant(),
                HolderText = holder, HolderGroup = group, Status = status!, Condition = cond!, Vendor = X("Vendor", "Vendor", 200), PurchaseDate = date, PurchasePaise = pv, NetPaise = nv,
                Remarks = X("Remarks", "Remarks", 1000), SourceRef = source, ReviewNeeded = X("Review needed", "ReviewNeeded", 1000), Source = "Import",
            };
            if (row.Errors.Count > 0) { row.Result = "Rejected"; continue; }
            var old = tag != null && byTag.TryGetValue(tag, out var e1) ? e1 : tag == null && bySource.TryGetValue(source!, out var e2) ? e2 : null;
            if (old == null)
            {
                row.Result = "New"; row.New = a;
                var key = SerialKey(serial);
                if (key != null && serials.TryGetValue(key, out var other))
                {
                    // possible duplicate: both rows are kept, the second without a serial key, and a person decides
                    a.SerialKey = ""; a.ReviewNeeded = Join(a.ReviewNeeded, $"Serial number is also on {other}");
                    row.Changes.Add($"Same serial number as {other}: to be checked");
                }
                else if (key != null) serials[key] = tag ?? source!;
                continue;
            }
            row.ExistingId = old.Id; row.Ref = old.Ref;
            void Set(string what, string col, object? was, object? now)
            {
                if (now == null || Equals(was, now)) return;
                row.Set[col] = now; row.Changes.Add(what);
            }
            Set("description", "Description", old.Description, a.Description); Set("vendor", "Vendor", old.Vendor, a.Vendor); Set("purchase date", "PurchaseDate", old.PurchaseDate, a.PurchaseDate);
            Set("purchase value", "PurchasePaise", old.PurchasePaise, a.PurchasePaise); Set("net value", "NetPaise", old.NetPaise, a.NetPaise);
            void Diff(string what, string? portal, string? file) { if (NormName(portal) != NormName(file) && file != null) row.Differences.Add($"{what}: portal \"{portal ?? "—"}\", file \"{file}\""); }
            Diff("holder", old.Holder, holder); Diff("status", AssetStatus.Label(old.Status), AssetStatus.Label(status)); Diff("condition", AssetCondition.Label(old.Condition), AssetCondition.Label(cond));
            if (old.OfficeId != a.OfficeId) row.Differences.Add($"office: portal \"{old.OfficeName}\", file \"{site!.OfficeName}\"");
            row.Result = row.Changes.Count > 0 ? "Changed" : "Unchanged";
        }
        return rows;
    }

    private static string Join(string? a, string b) => string.IsNullOrEmpty(a) ? b : a + "; " + b;

    /// <summary>Saves a checked file: one transaction, safe to repeat.</summary>
    public (int Added, int Changed) Import(string text, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        var rows = PreviewImport(text);
        if (rows.Any(r => r.Result == "Rejected")) throw new WorkflowException("Some rows have errors. Correct the file and upload it again; nothing has been imported.");
        var sha = ComplianceImport.Sha(ComplianceImport.Normalise(text));
        var r = InTx(db, (c, tx) =>
        {
            int added = 0, changed = 0;
            foreach (var x in rows)
            {
                if (x.New != null)
                {
                    var blankKey = x.New.SerialKey == "";
                    InsertAsset(c, tx, x.New, u, "Imported from asset list", x.New.SourceRef, null);
                    if (blankKey) Db.Exec(c, tx, "UPDATE Assets SET SerialKey = NULL WHERE Id = @Id", new { x.New.Id });
                    added++;
                }
                else if (x.Set.Count > 0) { Apply(c, tx, x); changed++; }
            }
            Db.Exec(c, tx, "INSERT INTO AssetImports (Kind, Sha256, Rows, Added, Changed, ByName, At) VALUES ('Assets', @sha, @n, @added, @changed, @by, @now)", new { sha, n = rows.Count, added, changed, by = u.DisplayName(), now = Db.Now() });
            return (added, changed);
        });
        Touch();
        audit.Log("Asset.Imported", "AssetImport", null, $"{rows.Count} rows; {r.added} added; {r.changed} changed; SHA-256 {sha}");
        return r;
    }

    private static void Apply(SqliteConnection c, SqliteTransaction tx, AssetImportRow x)
    {
        // column names come from the fixed list in the preview code, never from the file
        var args = new Dictionary<string, object?>(x.Set) { ["Id"] = x.ExistingId, ["now"] = Db.Now() };
        Db.Exec(c, tx, $"UPDATE Assets SET {string.Join(", ", x.Set.Keys.Select(k => $"{k} = @{k}"))}, RowVersion = RowVersion + 1, UpdatedAt = @now WHERE Id = @Id", args);
    }

    /// <summary>"ERP values update": purchase and net values matched on the asset tag; nothing else changes.</summary>
    public List<AssetImportRow> PreviewValues(string text)
    {
        var table = Table(text, ValueColumns, new[] { "AssetTag", "NetValue", "NetValueAsOn" });
        var byTag = db.Query<Asset>(AssetRepository.Select + AssetRepository.From + " WHERE a.Tag IS NOT NULL").ToDictionary(a => a.Tag!, StringComparer.OrdinalIgnoreCase);
        var rows = new List<AssetImportRow>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var n = 0; n < table.Count; n++)
        {
            var v = table[n]; var row = new AssetImportRow { Line = n + 2, Ref = v["AssetTag"] ?? "" };
            rows.Add(row);
            try
            {
                if (v["AssetTag"] == null || !byTag.TryGetValue(v["AssetTag"]!, out var a)) throw new WorkflowException("No asset has this tag.");
                if (!seen.Add(a.Tag!)) throw new WorkflowException("This tag is in the file twice.");
                row.ExistingId = a.Id; row.What = a.Title;
                var (pv, nv, on) = (Paise.Parse(v["PurchaseValue"], "Purchase value"), Paise.Parse(v["NetValue"], "Net value") ?? throw new WorkflowException("Net value is required."), Day("Net value as on", v["NetValueAsOn"], true));
                if (pv != null && pv != a.PurchasePaise) { row.Set["PurchasePaise"] = pv; row.Changes.Add($"purchase value {Paise.Plain(a.PurchasePaise)} → {Paise.Plain(pv)}"); }
                if (nv != a.NetPaise || on != a.NetAsOn) { row.Set["NetPaise"] = nv; row.Set["NetAsOn"] = on; row.Changes.Add($"net value {Paise.Plain(a.NetPaise)} → {Paise.Plain(nv)}"); }
                row.Result = row.Set.Count > 0 ? "Changed" : "Unchanged";
            }
            catch (WorkflowException e) { row.Errors.Add(e.Message); row.Result = "Rejected"; }
        }
        return rows;
    }

    public int ImportValues(string text, ClaimsPrincipal u)
    {
        if (!u.IsAdmin() && !access.IsFinance(u)) throw new WorkflowException("Only the Administrator or Asset Finance can update values.");
        var rows = PreviewValues(text);
        if (rows.Any(r => r.Result == "Rejected")) throw new WorkflowException("Some rows have errors. Correct the file and upload it again; nothing has been changed.");
        var sha = ComplianceImport.Sha(ComplianceImport.Normalise(text));
        var n = InTx(db, (c, tx) =>
        {
            var k = 0;
            foreach (var x in rows.Where(r => r.Set.Count > 0)) { Apply(c, tx, x); k++; }
            Db.Exec(c, tx, "INSERT INTO AssetImports (Kind, Sha256, Rows, Added, Changed, ByName, At) VALUES ('Values', @sha, @n, 0, @k, @by, @now)", new { sha, n = rows.Count, k, by = u.DisplayName(), now = Db.Now() });
            return k;
        });
        audit.Log("Asset.ValuesImported", "AssetImport", null, $"{rows.Count} rows; {n} changed; SHA-256 {sha}");
        return n;
    }
}
