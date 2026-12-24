using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;

namespace NabconsIntranet.Pages.Assets;

public class MineModel : AssetPage
{
    public long? StaffId { get; private set; }
    public List<Asset> Items { get; private set; } = new();
    public List<AssetCycleItem> Verify { get; private set; } = new();

    public void OnGet()
    {
        StaffId = Access.StaffIdOf(User);
        if (StaffId is not long s) return;
        Items = Repo.HeldBy(s).OrderByDescending(a => a.Status == AssetStatus.PendingAck).ToList();
        Verify = Repo.CycleItemsHeld(s);
    }

    public IActionResult OnPostAck(long id, long rv, bool ok, string? remarks) => Do(() => Reg.HolderAck(id, ok, remarks, rv, User), ok ? "Thank you. The asset is now recorded in your name." : "Reported. The custodian has been told.", "/Assets/Mine");
    public IActionResult OnPostReturn(long id, long rv, string? remarks) => Do(() => Reg.StartReturn(id, remarks, rv, User), "The custodian has been told. The asset stays in your name until it is received.", "/Assets/Mine");
    public IActionResult OnPostVerify(long itemId, bool ok, string? remarks) => Do(() => Reg.Respond(new[] { itemId }, ok, remarks, User), "Thank you, recorded.", "/Assets/Mine");
}
