using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;

namespace NabconsIntranet.Pages.Assets;

public class CycleModel : AssetPage
{
    public AssetCycle C { get; private set; } = null!;
    public List<AssetCycleItem> Items { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public string? Show { get; private set; }
    public long? OfficeId { get; private set; }
    public bool It => Access.IsIt(User);
    public bool Custodian(long officeId) => Access.IsCustodianOf(User, officeId);

    public IActionResult OnGet(long id, string? show, long? officeId)
    {
        if (!Access.SeesRegister(User) || Repo.Cycle(id) is not { } c) return NotFound();
        (C, Show, OfficeId) = (c, show, officeId);
        Items = Repo.CycleItems(User, id, show, officeId); Offices = Repo.Offices(false);
        return Page();
    }

    public IActionResult OnPostRespond(long id, List<long> items, bool ok, string? remarks) => Do(() => Reg.Respond(items, ok, remarks, User), "Recorded.", $"/Assets/Cycle/{id}?show=pending");
    public IActionResult OnPostSettle(long id, long item) => Do(() => Reg.ResolveDifference(item, User), "Settled.", $"/Assets/Cycle/{id}?show=different");
    public IActionResult OnPostClose(long id) => Do(() => Reg.CloseCycle(id, User), "Verification closed.", $"/Assets/Cycle/{id}");
    public async Task<IActionResult> OnGetExportAsync(long id) => Access.SeesRegister(User) && Repo.Cycle(id) is { } c ? await Download(Reports.Verification(c, Repo.CycleItems(User, id, null, null, 20000)), "xlsx") : NotFound();
}
