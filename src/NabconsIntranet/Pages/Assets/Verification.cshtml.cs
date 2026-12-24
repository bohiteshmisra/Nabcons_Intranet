using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;

namespace NabconsIntranet.Pages.Assets;

public class VerificationModel : AssetPage
{
    public List<AssetCycle> Items { get; private set; } = new();
    public IActionResult OnGet() { if (!Access.SeesRegister(User)) return NotFound(); Items = Repo.Cycles(); return Page(); }
    public IActionResult OnPost(string? title, string? cutOff, bool toVerifyOnly) => Do(() => Reg.OpenCycle(title, cutOff, toVerifyOnly, User), "Verification opened; the custodians have been told.", "/Assets/Verification");
}
