using System.Globalization;
using System.Security.Claims;
using NabconsIntranet.Infrastructure;
using NabconsIntranet.Infrastructure.Reports;

namespace NabconsIntranet.Data;

/// <summary>Printed slips and exports of the asset module (DD-09 §6), built as <see cref="ReportDocument"/>s.</summary>
public sealed class AssetReports(IntranetOptions io, AssetRepository repo, AssetAccess access, Fmt fmt)
{
    private DateTime Now => DateTime.SpecifyKind(new DateTime(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    private string Stamp => fmt.LocalNow.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    private string Day => fmt.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Rs(long? p) => p.HasValue ? Paise.Format(p).Replace("₹ ", "") : "";
    private static List<ReportColumn> Cols(params (string h, float w)[] c) => c.Select(x => new ReportColumn(x.h, x.w)).ToList();

    private ReportDocument Doc(string title, string file, IEnumerable<ReportSection> sections, params string[] sub)
    {
        var d = new ReportDocument { OrganisationLine = io.OrganisationName, Title = title, Footer = $"{io.OrganisationName} · {title}", GeneratedAt = Now, FileBase = file + "-" + Day, Sections = sections.ToList() };
        d.Subtitles.AddRange(sub.Append("Printed " + Stamp));
        return d;
    }

    /// <summary>In-stock report: every asset in stock whatever its source, with totals; reserved assets are a separate column.</summary>
    public ReportDocument Stock(List<Asset> rows, List<NameCount> totals, string filter)
    {
        var free = rows.Count(a => a.Free);
        return Doc("In-stock report", "In-stock", new[]
        {
            new ReportSection
            {
                SheetName = "In stock", Columns = Cols(("Tag / reference", 11), ("Type", 8), ("Make / model", 16), ("Serial number / IMEI", 13), ("Office", 11), ("Storage place", 10), ("Condition", 8), ("Free to issue", 9), ("Source", 8), ("Added by", 9), ("Added on", 8), ("Days in stock", 6)),
                Rows = rows.Select(a => new ReportRow(new[] { a.Ref, a.TypeName, a.Title, a.SerialNo ?? a.Imei1 ?? "", a.OfficeName, a.StoragePlace ?? "", AssetCondition.Label(a.Condition), a.Free ? "Yes" : "No: " + a.NotFreeReason, AssetSource.Label(a.Source), a.AddedByName, fmt.DateDot(a.AddedAt), DaysIn(a).ToString(CultureInfo.InvariantCulture) })).ToList(),
            },
            new ReportSection
            {
                Heading = "Totals", SheetName = "Totals", Columns = Cols(("Office", 30), ("Type", 20), ("Free to issue", 14), ("In stock, not free", 16), ("Reserved (not in stock count)", 20)),
                Rows = totals.Select(t => new ReportRow(new[] { t.Name ?? "", t.Name2 ?? "", t.N.ToString(CultureInfo.InvariantCulture), t.N2.ToString(CultureInfo.InvariantCulture), t.N3.ToString(CultureInfo.InvariantCulture) }))
                    .Append(new ReportRow(new[] { "Total", "", totals.Sum(t => t.N).ToString(CultureInfo.InvariantCulture), totals.Sum(t => t.N2).ToString(CultureInfo.InvariantCulture), totals.Sum(t => t.N3).ToString(CultureInfo.InvariantCulture) }, true)).ToList(),
            },
        }, filter, $"{rows.Count:N0} asset(s) in stock, {free:N0} free to issue");
    }

    /// <summary>Whole office days since the asset came into stock.</summary>
    public int DaysIn(Asset a) => a.StockSince == null ? 0 : Math.Max(0, fmt.Today.DayNumber - DateOnly.FromDateTime(DateTime.Parse(a.StockSince, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).AddMinutes(fmt.OffsetMinutes)).DayNumber);

    /// <summary>The register; with <paramref name="by"/> "employee" or "office" the rows come grouped that way.</summary>
    public ReportDocument Register(List<Asset> rows, string title, string filter, string? by = null)
    {
        IEnumerable<Asset> r = by == "employee" ? rows.Where(a => a.Holder != null).OrderBy(a => a.Holder, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Tag) : by == "office" ? rows.OrderBy(a => a.OfficeName).ThenBy(a => a.Status).ThenBy(a => a.Tag) : rows;
        var list = r.ToList();
        return Doc(title, title.Replace(' ', '-'), new[]
        {
            new ReportSection
            {
                SheetName = "Assets",
                Columns = Cols(("Tag / reference", 9), ("Type", 6), ("Make / model / description", 13), ("Serial number", 9), ("IMEI", 7), ("Owner", 6), ("Office", 8), ("Holder", 10), ("Employee code", 6), ("Vertical", 7), ("Team / use", 6), ("Since", 6), ("Status", 8), ("Condition", 7), ("Purchase date", 6), ("Purchase value", 7), ("Net value", 6), ("Vendor", 9), ("Warranty end", 6), ("To check", 9)),
                Rows = list.Select(a => new ReportRow(new[]
                {
                    a.Ref, a.TypeName, a.Title, a.SerialNo ?? "", a.Imei1 ?? "", a.OwnerOrg, a.OfficeName, a.Holder ?? "", a.HolderCode ?? "", a.HolderVertical ?? "", a.HolderGroup ?? "", fmt.DateDot(a.HolderSince), AssetStatus.Label(a.Status),
                    AssetCondition.Label(a.Condition), fmt.DateDot(a.PurchaseDate), Rs(a.PurchasePaise), Rs(a.NetPaise), a.Vendor ?? "", fmt.DateDot(a.WarrantyEnd), a.ReviewClearedAt == null ? a.ReviewNeeded ?? "" : "",
                })).ToList(),
            },
        }, filter, $"{list.Count:N0} asset(s)");
    }

    public ReportDocument Movements(List<AssetMovement> rows, string from, string to) => Doc("Asset movements", "Asset-movements", new[]
    {
        new ReportSection
        {
            SheetName = "Movements", Columns = Cols(("When", 10), ("Asset", 10), ("What", 14), ("From holder", 12), ("To holder", 12), ("From office", 9), ("To office", 9), ("Status after", 10), ("Request", 12), ("By", 10), ("Remarks", 16)),
            Rows = rows.Select(m => new ReportRow(new[] { fmt.DateTime(m.At), m.AssetRef ?? "", m.Action, m.FromHolder ?? "", m.ToHolder ?? "", m.FromOffice ?? "", m.ToOffice ?? "", AssetStatus.Label(m.ToStatus), m.RequestNumber ?? "", m.ActorName, m.Remarks ?? "" })).ToList(),
        },
    }, $"{fmt.DateDot(from)} to {fmt.DateDot(to)}", $"{rows.Count:N0} movement(s)");

    /// <summary>Requests with turnaround; "purchase" and "disposal" show only those columns that matter for them.</summary>
    public ReportDocument Requests(List<AssetRequest> rows, string kind)
    {
        static double Days(string a, string b) => (DateTime.Parse(b, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) - DateTime.Parse(a, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)).TotalDays;
        string D(AssetRequest r) => Days(r.CreatedAt, r.ClosedAt ?? Db.Now()).ToString("0.0", CultureInfo.InvariantCulture);
        ReportSection S = kind switch
        {
            "purchase" => new() { SheetName = "Purchases", Columns = Cols(("Request", 12), ("Office", 9), ("What", 12), ("Estimate", 8), ("Sanctioned", 8), ("Sanctioned by", 12), ("Budget head", 10), ("PO / GeM", 10), ("Vendor", 12), ("Order date", 7), ("Order value", 8), ("Received", 6), ("Invoice", 10), ("Status", 10)),
                Rows = rows.Where(r => r.PurchaseQty > 0).Select(r => new ReportRow(new[] { r.Number, r.OfficeName, r.What, Rs(r.EstimatedPaise), Rs(r.SanctionedPaise), string.Join(", ", new[] { r.Sanction1Name, r.Sanction2Name }.Where(x => x != null)), r.BudgetHead ?? "", r.OrderRef ?? "", r.OrderVendor ?? "", fmt.DateDot(r.OrderDate), Rs(r.OrderPaise), $"{r.ReceivedQty} of {r.PurchaseQty}", r.InvoiceNumber ?? "", AssetStep.Label(r.Status) })).ToList() },
            "disposal" => new() { SheetName = "Disposals", Columns = Cols(("Request", 14), ("Office", 10), ("Assets", 6), ("Book value", 9), ("Sanctioned by", 14), ("Method", 10), ("Date", 8), ("Buyer", 14), ("Value received", 9), ("Data wiped", 7), ("Status", 12)),
                Rows = rows.Where(r => r.Kind == AssetKind.Disposal).Select(r => new ReportRow(new[] { r.Number, r.OfficeName, r.Quantity.ToString(CultureInfo.InvariantCulture), Rs(r.EstimatedPaise), string.Join(", ", new[] { r.Sanction1Name, r.Sanction2Name }.Where(x => x != null)), r.DisposalMethod ?? "", fmt.DateDot(r.DisposalDate), r.DisposalBuyer ?? "", Rs(r.DisposalPaise), r.DataWiped ? "Yes" : "", AssetStep.Label(r.Status) })).ToList() },
            _ => new() { SheetName = "Requests", Columns = Cols(("Request", 13), ("Kind", 10), ("What", 13), ("For", 12), ("Office", 9), ("Raised by", 11), ("Raised on", 8), ("Step", 14), ("With", 12), ("Closed on", 8), ("Days taken / open", 7)),
                Rows = rows.Select(r => new ReportRow(new[] { r.Number, AssetKind.Label(r.Kind), r.What, r.BeneficiaryName ?? "", r.OfficeName, r.RaisedByName, fmt.DateDot(r.CreatedAt), AssetStep.Label(r.Status), r.With, fmt.DateDot(r.ClosedAt), D(r) })).ToList() },
        };
        var title = kind switch { "purchase" => "Asset purchases", "disposal" => "Asset disposals", _ => "Asset requests" };
        return Doc(title, title.Replace(' ', '-'), new[] { S }, $"{S.Rows.Count:N0} request(s)");
    }

    public ReportDocument Verification(AssetCycle c, List<AssetCycleItem> rows) => Doc("Physical verification", "Verification", new[]
    {
        new ReportSection
        {
            SheetName = "Verification", Columns = Cols(("Office", 11), ("Asset", 11), ("Description", 16), ("Serial number", 12), ("Expected", 11), ("Expected holder", 13), ("Result", 9), ("Remarks", 18), ("By", 11), ("On", 8), ("Settled by", 11)),
            Rows = rows.Select(i => new ReportRow(new[] { i.OfficeName ?? "", i.AssetRef ?? "", i.AssetTitle ?? "", i.SerialNo ?? "", AssetStatus.Label(i.ExpectedStatus), i.ExpectedHolder ?? "", i.Result ?? "Not verified", i.Remarks ?? "", i.ByName ?? "", fmt.DateDot(i.At), i.ResolvedByName ?? "" })).ToList(),
        },
    }, c.Title, $"{c.Confirmed} confirmed, {c.Different} different, {c.Total - c.Confirmed - c.Different} not verified");

    // ---------------------------------------------------------------- slips (A4 portrait, signed on paper)

    private ReportDocument Slip(string title, string file, List<(string k, string? v)> facts, IEnumerable<Asset>? assets, string left, string right, string? note = null)
    {
        var s = new List<ReportSection> { new() { Columns = Cols(("Particulars", 30), ("Details", 70)), Rows = facts.Where(f => !string.IsNullOrEmpty(f.v)).Select(f => new ReportRow(new[] { f.k, f.v! })).ToList() } };
        if (assets != null) s.Add(new()
        {
            Heading = "Assets", Columns = Cols(("Tag / reference", 20), ("Type", 14), ("Make / model", 28), ("Serial number / IMEI", 24), ("Condition", 14)),
            Rows = assets.Select(a => new ReportRow(new[] { a.Ref, a.TypeName, a.Title, a.SerialNo ?? a.Imei1 ?? "", AssetCondition.Label(a.Condition) })).DefaultIfEmpty(new ReportRow(new[] { "None", "", "", "", "" })).ToList(),
        });
        s.Add(new() { Heading = "Signatures", Columns = Cols((left, 50), (right, 50)), Rows = { new(new[] { "\n\n\nName and date:", "\n\n\nName and date:" }) } });
        var d = new ReportDocument { OrganisationLine = io.OrganisationName, Title = title, Portrait = true, GeneratedAt = Now, FileBase = file, Footer = $"{io.OrganisationName} · {title} · printed {Stamp}", Sections = s };
        if (note != null) d.Subtitles.Add(note);
        return d;
    }

    public ReportDocument Handover(AssetRequest r, List<Asset> assets) => Slip("Asset handover slip", "Handover-" + r.Number.Replace('/', '-'), new()
    {
        ("Request", r.Number), ("Issued to", r.BeneficiaryName), ("Team / use", r.SharedGroup), ("Office", r.OfficeName), ("To be returned on", fmt.DateDot(r.ReturnOn)), ("Accessories (charger, bag, SIM…)", " "),
    }, assets, "Handed over by (custodian)", "Received by", "I have received the assets below in the condition shown and will return them when asked or on leaving.");

    public ReportDocument ReturnSlip(Asset a, AssetMovement m) => Slip("Asset return slip", "Return-" + a.Ref, new()
    {
        ("Asset", a.Ref), ("Returned by", m.FromHolder), ("Office", m.ToOffice), ("Returned on", fmt.DateTime(m.At)), ("Condition on return", AssetCondition.Label(m.ToCondition)), ("Remarks", m.Remarks),
    }, new[] { a }, "Received by (custodian)", "Returned by");

    public ReportDocument GatePass(Asset a, string toOffice, AssetMovement? m) => Slip("Asset gate pass", "Gate-pass-" + a.Ref, new()
    {
        ("From office", a.OfficeName), ("To office", toOffice), ("Sent on", fmt.DateTime(m?.At)), ("Sent by", m?.ActorName), ("Carrier / docket", " "), ("Remarks", m?.Remarks),
    }, new[] { a }, "Sent by (custodian)", "Received by");

    public ReportDocument NoDues(AssetExit e) => Slip("Asset clearance (no dues)", "No-dues-" + e.Id, new()
    {
        ("Employee", e.StaffName), ("Leaving on", fmt.DateDot(e.LeavingOn)), ("Assets still held", e.Held.ToString(CultureInfo.InvariantCulture)), ("Cleared by", e.SignedOffByName), ("Cleared on", fmt.DateTime(e.SignedOffAt)), ("Remarks", e.Remarks),
    }, null, "Asset Custodian / IT", "Employee", "All assets issued to the employee have been returned, transferred or settled.");

    /// <summary>Labels to cut out: tag and serial number as text, three across.</summary>
    public ReportDocument Labels(List<Asset> assets) => new()
    {
        OrganisationLine = io.OrganisationName, Title = "Asset labels", Portrait = true, GeneratedAt = Now, FileBase = "Asset-labels-" + Day, Footer = io.OrganisationName + " · asset labels",
        Sections = { new ReportSection { Columns = Cols(("Label", 33), ("Label", 33), ("Label", 33)), Rows = assets.Chunk(3).Select(x => new ReportRow(Enumerable.Range(0, 3).Select(i => i < x.Length ? $"{io.ShortName}\n{x[i].Ref}\n{x[i].TypeName}\nS/N {x[i].SerialNo ?? x[i].Imei1 ?? "—"}\n " : "").ToArray(), true)).ToList() } },
    };

    public List<AssetRequest> RequestsFor(ClaimsPrincipal u, string? status) => repo.RequestsAll(u, status ?? "all", null, 20000);
    public bool Allowed(ClaimsPrincipal u) => access.SeesRegister(u);
}
