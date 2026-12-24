using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class SettingsModel : AssetPage
{
    public List<AssetRule> Rules { get; private set; } = new();
    public List<AssetType> Types { get; private set; } = new();
    public List<AssetType> AllTypes { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public List<PersonOption> Approvers { get; private set; } = new();
    public List<(string Code, long? OfficeId, bool Saved)> Sites { get; private set; } = new();

    public IActionResult OnGet()
    {
        if (!User.IsAdmin()) return NotFound();
        Rules = Repo.Rules(false); Types = Repo.Types(); AllTypes = Repo.Types(false); Offices = Repo.Offices(); Approvers = Repo.Approvers(); Sites = Reg.SiteMapping();
        return Page();
    }

    private const string Back = "/Assets/Settings";
    public IActionResult OnPostRule(string? kind, long? typeId, string? min, string? max, long s1, long? s2, bool finance) => Do(() => Reg.AddRule(kind, typeId, min, max, s1, s2, finance, User), "Rule added.", Back);
    public IActionResult OnPostRetire(long id) => Do(() => Reg.RetireRule(id, User), "Rule retired.", Back);
    public IActionResult OnPostSites(List<string?> codes, List<long> offices) => Do(() => Reg.SaveSites(codes.Zip(offices).Select(x => (x.First ?? "", x.Second)), User), "Site codes saved.", Back);
    public IActionResult OnPostType(AssetType t) => Do(() => Reg.SaveType(t, User), "Type saved.", Back);
}
