using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class RegisterModel(AuditService audit, MasterRepository masters) : AssetPage
{
    public AssetFilter Filter { get; private set; } = new();
    public Paged<Asset> Result { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public List<AssetType> Types { get; private set; } = new();
    public List<string> Verticals { get; private set; } = new();
    public bool Any { get; private set; }
    public Dictionary<string, string> Flags { get; } = new() { ["review"] = "Review points open", ["notag"] = "Tag pending", ["unmatched"] = "Holder not matched", ["left"] = "Held by someone who has left" };
    public string Link(int? page = null, string? handler = null, string? format = null)
    {
        var s = Filter.Status; if (Any) Filter.Status = "any";
        try { return Query("/Assets/Register", Filter, page, handler, format); } finally { Filter.Status = s; }
    }

    private void Read(AssetFilter f) { Clean(f); Any = f.Status == "any"; if (Any) f.Status = null; else if (f.Status == null || !AssetStatus.Labels.ContainsKey(f.Status)) f.Status = "active"; Filter = f; }

    public IActionResult OnGet([FromQuery] AssetFilter f)
    {
        if (!Access.SeesRegister(User)) return NotFound();
        Read(f);
        Result = Repo.Register(User, f); Offices = Repo.Offices(false); Types = Repo.Types(false); Verticals = masters.Names(MasterTypes.Vertical);
        return Page();
    }

    public async Task<IActionResult> OnGetExportAsync([FromQuery] AssetFilter f, string? by)
    {
        if (!Access.SeesRegister(User)) return NotFound();
        Read(f);
        var rows = Repo.RegisterRows(User, f);
        audit.Log("Asset.RegisterExported", "Asset", null, $"{rows.Count} rows");
        return await Download(Reports.Register(rows, by switch { "employee" => "Assets by employee", "office" => "Assets by office", _ => "Asset register" }, Any ? "All assets, also disposed" : f.Status == "active" ? "Current assets" : AssetStatus.Label(f.Status), by), "xlsx");
    }

    public async Task<IActionResult> OnGetLabelsAsync([FromQuery] AssetFilter f)
    {
        if (!Access.SeesRegister(User)) return NotFound();
        Read(f);
        var rows = Repo.RegisterRows(User, f);
        if (rows.Count > 600) { FlashError("At most 600 labels at a time. Narrow the filter."); return Redirect(Link()); }
        return await Download(Reports.Labels(rows), "pdf");
    }
}
