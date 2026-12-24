using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class StockModel(AuditService audit) : AssetPage
{
    public AssetFilter Filter { get; private set; } = new();
    public Paged<Asset> Result { get; private set; } = new();
    public List<NameCount> Totals { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public List<AssetType> Types { get; private set; } = new();
    public List<string> Adders { get; private set; } = new();
    public long? Added { get; private set; }
    public bool CanAdd => Access.CanAdd(User);
    public int DaysIn(Asset a) => Reports.DaysIn(a);
    public string Link(int? page = null, string? handler = null, string? format = null) { var f = Filter; f.Status = null; return Query("/Assets/Stock", f, page, handler, format); }

    public IActionResult OnGet([FromQuery] AssetFilter f, long? added)
    {
        if (!Access.SeesStock(User)) return NotFound();
        Clean(f); f.Flag = null; f.Vertical = null; f.StaffId = null; Filter = f; Added = CanAdd ? added : null;
        Result = Repo.Stock(User, f); Totals = Repo.StockTotals(User, f); Offices = Repo.Offices(false); Types = Repo.Types(false); Adders = Repo.AddedByNames();
        return Page();
    }

    public async Task<IActionResult> OnGetExportAsync([FromQuery] AssetFilter f, string? format)
    {
        if (!Access.SeesStock(User)) return NotFound();
        Clean(f); f.Flag = null; f.Vertical = null; f.StaffId = null;
        var rows = Repo.StockRows(User, f);
        audit.Log("Asset.StockExported", "Asset", null, $"{rows.Count} rows; {Fmt2(format)}");
        var any = f.OfficeId != null || f.TypeId != null || f.Condition != null || f.Free != null || f.AddedBy != null || f.From != null || f.To != null || f.Q != null;
        return await Download(Reports.Stock(rows, Repo.StockTotals(User, f), any ? "Filtered" : "All offices you can see"), Fmt2(format));
    }
}
