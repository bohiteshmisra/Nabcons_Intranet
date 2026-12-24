using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;

namespace NabconsIntranet.Pages.Assets;

public class ExitsModel : AssetPage
{
    public List<AssetExit> Items { get; private set; } = new();
    public bool CanSign => Access.IsCustodian(User) || Access.IsIt(User);

    public IActionResult OnGet()
    {
        if (!Access.SeesRegister(User)) return NotFound();
        Reg.SyncExits();
        Items = Repo.Exits();
        return Page();
    }

    public IActionResult OnPostSignOff(long id, string? remarks) => Do(() => Reg.SignOffExit(id, remarks, User), "Clearance signed off. Print the no-dues slip.", "/Assets/Exits");
    public async Task<IActionResult> OnGetSlipAsync(long id) => Access.SeesRegister(User) && Repo.Exits().FirstOrDefault(e => e.Id == id && e.Status == "Cleared") is { } e ? await Download(Reports.NoDues(e), "pdf") : NotFound();
}
