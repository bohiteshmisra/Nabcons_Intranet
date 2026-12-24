using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class ImportModel : AssetPage
{
    public string Kind { get; private set; } = "assets";
    public string? Text { get; private set; }
    public List<AssetImportRow> Rows { get; private set; } = new();
    public List<string> Summary { get; private set; } = new();

    private bool Allowed(string? kind) => User.IsAdmin() || (kind == "values" && Access.IsFinance(User));
    public IActionResult OnGet() => User.IsAdmin() || Access.IsFinance(User) ? Page() : NotFound();
    public IActionResult OnGetTemplate(bool values) => Allowed(values ? "values" : "assets") ? File(AssetRegister.Template(values), "text/csv", values ? "asset-values-template.csv" : "asset-list-template.csv") : NotFound();

    public async Task<IActionResult> OnPostPreviewAsync(IFormFile? file, string? kind)
    {
        if (!Allowed(kind)) return NotFound();
        if (await ReadCsv(file) is not { } t) return Redirect("/Assets/Import");
        try { Rows = kind == "values" ? Reg.PreviewValues(t) : Reg.PreviewImport(t); }
        catch (WorkflowException e) { FlashError(e.Message); return Redirect("/Assets/Import"); }
        (Kind, Text) = (kind!, ComplianceImport.Normalise(t));
        Summary = Rows.Where(r => r.New != null).GroupBy(r => AssetStatus.Label(r.New!.Status)).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}: {g.Count()}").ToList();
        return Page();
    }

    public IActionResult OnPostConfirm(string? csv, string? kind)
    {
        if (!Allowed(kind)) return NotFound();
        if (string.IsNullOrEmpty(csv)) { FlashError("The preview has expired. Upload the file again."); return Redirect("/Assets/Import"); }
        try
        {
            if (kind == "values") Flash($"{Reg.ImportValues(csv, User)} asset(s) updated.");
            else { var (a, c) = Reg.Import(csv, User); Flash($"{a} asset(s) added, {c} changed. Next: match the holders, then open the first verification."); }
        }
        catch (WorkflowException e) { FlashError(e.Message); }
        return Redirect("/Assets/Import");
    }
}
