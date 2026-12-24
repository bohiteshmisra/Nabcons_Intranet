using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure.Reports;

namespace NabconsIntranet.Pages.Assets;

public sealed record AssetTableModel(List<Asset> Items, string Empty, bool ShowHolder = true, bool Select = false);
public sealed record AssetRequestTableModel(List<AssetRequest> Items, string Empty);

/// <summary>Base for asset pages (DD-09 §6): 404 when the module is off; every page checks access itself through <see cref="AssetAccess"/>.</summary>
public abstract class AssetPage : AppPage
{
    protected AssetAccess Access => HttpContext.RequestServices.GetRequiredService<AssetAccess>();
    protected AssetRegister Reg => HttpContext.RequestServices.GetRequiredService<AssetRegister>();
    protected AssetRepository Repo => HttpContext.RequestServices.GetRequiredService<AssetRepository>();
    protected AssetReports Reports => HttpContext.RequestServices.GetRequiredService<AssetReports>();

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (!HttpContext.RequestServices.GetRequiredService<AssetOptions>().Enabled) context.Result = NotFound();
        base.OnPageHandlerExecuting(context);
    }

    /// <summary>Runs an action; a refusal is shown as a message. Returns to <paramref name="back"/> either way.</summary>
    protected IActionResult Do(Action a, string done, string back)
    {
        try { a(); Flash(done); }
        catch (WorkflowException e) { FlashError(e.Message); }
        catch (AssetErrorsException e) { FlashError(e.Message); }
        return Redirect(back);
    }

    protected async Task<IActionResult> Download(ReportDocument doc, string format)
    {
        using var slot = await ReportGate.EnterAsync(TimeSpan.FromSeconds(20), HttpContext.RequestAborted);
        if (slot == null) { FlashError("The report generator is busy; please try again in a minute."); return Redirect(Request.Path); }
        var ms = new MemoryStream();
        ReportFormat.Write(doc, format, ms);
        ms.Position = 0;
        return File(ms, ReportFormat.ContentType(format), doc.FileBase + "." + format);
    }

    protected static string Fmt2(string? f) => f == ReportFormat.Pdf ? ReportFormat.Pdf : ReportFormat.Xlsx;

    protected void Clean(AssetFilter f)
    {
        f.Q = Clean(f.Q, 100);
        f.From = ParseDate(f.From) is { } a ? IsoDate(a) : null;
        f.To = ParseDate(f.To) is { } b ? IsoDate(b) : null;
        f.Page = Math.Max(1, f.Page);
    }

    public static string Query(string path, AssetFilter f, int? page = null, string? handler = null, string? format = null)
    {
        var q = new List<string>();
        void Add(string k, object? v) { if (v != null && v.ToString() != "") q.Add(k + "=" + Uri.EscapeDataString(v.ToString()!)); }
        Add("handler", handler); Add("format", format); Add("Q", f.Q); Add("Status", f.Status); Add("Condition", f.Condition); Add("OfficeId", f.OfficeId); Add("TypeId", f.TypeId); Add("Vertical", f.Vertical);
        Add("Free", f.Free); Add("AddedBy", f.AddedBy); Add("From", f.From); Add("To", f.To); Add("Flag", f.Flag);
        if ((page ?? 1) > 1) q.Add("Page=" + page);
        return path + (q.Count > 0 ? "?" + string.Join("&", q) : "");
    }

    /// <summary>Reads an uploaded CSV into memory (never to disk); null with a flashed reason when it is unusable.</summary>
    protected async Task<string?> ReadCsv(IFormFile? file)
    {
        var kb = Access.Options.MaxImportKB;
        if (file == null || file.Length == 0) { FlashError("Choose a CSV file."); return null; }
        if (!Path.GetExtension(file.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase)) { FlashError("The file must be a .csv file."); return null; }
        if (file.Length > kb * 1024L) { FlashError($"CSV files are limited to {kb:N0} KB."); return null; }
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        var text = ComplianceImport.Decode(ms.ToArray(), out var err);
        if (text == null) FlashError(err!);
        return text;
    }
}
