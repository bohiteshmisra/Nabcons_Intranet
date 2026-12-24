using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class IndexModel : AssetPage
{
    public List<NameCount> Status { get; private set; } = new();
    public List<NameCount> Types { get; private set; } = new();
    public List<NameCount> Offices { get; private set; } = new();
    public List<NameCount> Steps { get; private set; } = new();
    public List<NameCount> Low { get; private set; } = new();
    public List<NameCount> Verticals { get; private set; } = new();
    public List<string> NoCustodian { get; private set; } = new();
    public bool NoItc { get; private set; }
    public long Active { get; private set; }
    public long Leavers { get; private set; }
    public long Overdue { get; private set; }
    public long Expiring { get; private set; }
    public long Old { get; private set; }
    public long Unmatched { get; private set; }
    public int Days => Access.Options.ExpirySoonDays;
    public int EscalateDays => Access.Options.EscalateDays;

    public IActionResult OnGet()
    {
        if (!Access.SeesRegister(User)) return Redirect("/Assets/Mine");
        Status = Repo.ByStatus(User); Types = Repo.ByType(User); Offices = Repo.ByOffice(User); Steps = Repo.RequestsByStep(User); Low = Repo.LowStock(User); Verticals = Repo.ByVertical(User);
        Active = Types.Sum(t => t.N); Leavers = Repo.HeldByLeavers(User); Overdue = Repo.OverdueReturns(User); Expiring = Repo.ExpiringCover(User); Old = Repo.PastReplacement(User);
        Unmatched = Access.SeesAll(User) ? Repo.Unmatched() : Repo.Register(User, new AssetFilter { Flag = "unmatched", Status = "active" }).Total;
        if (User.IsAdmin()) { NoCustodian = Repo.OfficesWithoutCustodian(); NoItc = Access.ItcVertical == null; }
        return Page();
    }
}
