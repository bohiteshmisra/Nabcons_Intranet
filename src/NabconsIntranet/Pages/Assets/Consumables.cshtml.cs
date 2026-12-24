using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;

namespace NabconsIntranet.Pages.Assets;

public class ConsumablesModel : AssetPage
{
    public List<AssetConsumable> Items { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public bool Custodian(long officeId) => Access.IsCustodianOf(User, officeId);
    public IActionResult OnGet()
    {
        if (!Access.SeesRegister(User)) return NotFound();
        Items = Repo.Consumables(User); Offices = Repo.Offices().Where(o => Custodian(o.Id)).ToList();
        return Page();
    }
    public IActionResult OnPostSave(long officeId, string? name, string? unit, long minQty) => Do(() => Reg.SaveConsumable(officeId, name, unit, minQty, User), "Saved.", "/Assets/Consumables");
    public IActionResult OnPostEntry(long id, long qty, bool issue, string? reference) => Do(() => Reg.ConsumableEntry(id, qty, issue, reference, User), "Recorded.", "/Assets/Consumables");
}
