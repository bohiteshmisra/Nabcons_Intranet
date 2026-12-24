using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class MatchModel : AssetPage
{
    public const int Size = 40;
    public List<AssetRegister.HolderMatch> Items { get; private set; } = new();
    public List<StaffMember> Staff { get; private set; } = new();
    public int PageNo { get; private set; } = 1;
    public int Pages { get; private set; } = 1;
    public int Exact { get; private set; }
    public int Total { get; private set; }
    private bool Allowed => User.IsAdmin() || Access.IsIt(User);

    public IActionResult OnGet(int p = 1)
    {
        if (!Allowed) return NotFound();
        var all = Reg.HolderMatches().OrderByDescending(m => m.Exact.Count == 1).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Exact = all.Count(m => m.Exact.Count == 1); Total = all.Count;
        Pages = Math.Max(1, (all.Count + Size - 1) / Size); PageNo = Math.Clamp(p, 1, Pages);
        Items = all.Skip((PageNo - 1) * Size).Take(Size).ToList(); Staff = Repo.CurrentStaff();
        return Page();
    }

    public IActionResult OnPost(List<string> names, List<long> staff)
    {
        if (!Allowed) return NotFound();
        var pairs = names.Zip(staff).Where(x => x.Second > 0).Select(x => (x.First, x.Second)).ToList();
        if (pairs.Count == 0) { FlashError("Choose at least one employee."); return Redirect("/Assets/Match"); }
        var n = 0;
        return Do(() => n = Reg.ConfirmHolders(pairs, User), $"{pairs.Count} name(s) matched.", "/Assets/Match");
    }
}
