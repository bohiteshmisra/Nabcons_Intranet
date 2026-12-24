using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;

namespace NabconsIntranet.Pages.Assets;

public class DisposalModel : AssetPage
{
    public long? OfficeId { get; private set; }
    public List<OfficeOption> Offices { get; private set; } = new();
    public List<Asset> Items { get; private set; } = new();

    public IActionResult OnGet(long? officeId)
    {
        if (!Access.IsCustodian(User)) return NotFound();
        Offices = Repo.Offices(false).Where(o => Access.IsCustodianOf(User, o.Id)).ToList();
        OfficeId = officeId is long x && Offices.Any(o => o.Id == x) ? x : Offices.Count == 1 ? Offices[0].Id : null;
        if (OfficeId != null) Items = Repo.Disposable(User, OfficeId).Take(100).ToList();
        return Page();
    }
}
