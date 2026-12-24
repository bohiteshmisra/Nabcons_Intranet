using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class ReportsModel(Fmt fmt) : AssetPage
{
    public string From { get; private set; } = "";
    public string To { get; private set; } = "";

    public IActionResult OnGet()
    {
        if (!Access.SeesRegister(User)) return NotFound();
        From = fmt.Today.AddDays(1 - fmt.Today.Day).ToString("yyyy-MM-dd"); To = fmt.Today.ToString("yyyy-MM-dd");
        return Page();
    }

    public async Task<IActionResult> OnGetRequestsAsync(string? kind) => !Access.SeesRegister(User) ? NotFound() : await Download(Reports.Requests(Reports.RequestsFor(User, "all"), kind ?? "all"), "xlsx");

    public async Task<IActionResult> OnGetMovementsAsync(string? from, string? to)
    {
        if (!Access.SeesRegister(User)) return NotFound();
        if (ParseDate(from) is not { } a || ParseDate(to) is not { } b || b < a) { FlashError("Choose the from and to dates."); return Redirect("/Assets/Reports"); }
        return await Download(Reports.Movements(Repo.MovementsBetween(User, IsoDate(a)!, IsoDate(b)!), IsoDate(a)!, IsoDate(b)!), "xlsx");
    }
}
