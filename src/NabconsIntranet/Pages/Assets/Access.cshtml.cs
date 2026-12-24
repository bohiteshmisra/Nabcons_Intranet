using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class AccessModel(MasterRepository masters, Db db) : AssetPage
{
    public List<AssetMember> Members { get; private set; } = new();
    public List<AssetMemberChange> History { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public List<PersonOption> Users { get; private set; } = new();
    public List<string> NoCustodian { get; private set; } = new();
    public List<MasterItem> Verticals { get; private set; } = new();
    public string? Itc { get; private set; }
    public string ItcName => Access.Options.ItcVerticalName;
    public long ItcCount { get; private set; }

    public IActionResult OnGet()
    {
        if (!User.IsAdmin()) return NotFound();
        Members = Repo.Members(); History = Repo.MemberHistory(); Offices = Repo.Offices(); Users = Repo.ActiveUsers().Where(u => u.Id != User.UserId()).ToList(); NoCustodian = Repo.OfficesWithoutCustodian();
        Verticals = masters.List(MasterTypes.Vertical); Itc = Access.ItcVertical;
        ItcCount = Itc == null ? 0 : db.Scalar<long>("SELECT COUNT(*) FROM Users WHERE IsActive = 1 AND Vertical = @Itc COLLATE NOCASE", new { Itc });
        return Page();
    }

    public IActionResult OnPostGrant(long userId, string? role, long officeId) => Do(() => Reg.Grant(userId, role, officeId, User), "Access given and the user told.", "/Assets/Access");
    public IActionResult OnPostRevoke(long memberId) => Do(() => Reg.Revoke(memberId, User), "Access removed.", "/Assets/Access");
    public IActionResult OnPostItc(long verticalId) => Do(() => Reg.SetItcVertical(verticalId, User), "ITC group saved.", "/Assets/Access");
}
