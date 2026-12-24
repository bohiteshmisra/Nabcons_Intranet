using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class RequestsModel : AssetPage
{
    public string View { get; private set; } = "waiting";
    public string? Status { get; private set; }
    public string? Kind { get; private set; }
    public bool SeesAll { get; private set; }
    public List<AssetRequest> Waiting { get; private set; } = new();
    public List<AssetRequest> Items { get; private set; } = new();
    public List<Asset> Returns { get; private set; } = new();
    public List<Asset> Transit { get; private set; } = new();
    public List<PersonOption> Approvers { get; private set; } = new();
    public List<AssetDelegation> Delegations { get; private set; } = new();

    public void OnGet(string? view, string? status, string? kind)
    {
        SeesAll = Repo.SeesAllRequests(User);
        Waiting = Repo.RequestsWaiting(User);
        if (Access.IsCustodian(User)) { Returns = Repo.ReturnsWaiting(User); Transit = Repo.TransitTo(User); }
        View = view is "mine" or "waiting" || (view == "all" && SeesAll) || (view == "delegate" && User.IsApprover()) ? view : Waiting.Count + Returns.Count + Transit.Count > 0 ? "waiting" : "mine";
        Status = status; Kind = kind;
        Items = View switch { "waiting" => Waiting, "mine" => Repo.RequestsMine(User), "all" => Repo.RequestsAll(User, status, kind), _ => new() };
        if (View == "delegate") { Approvers = Repo.Approvers().Where(p => p.Id != User.UserId()).ToList(); Delegations = Repo.Delegations(User.UserId()); }
    }

    public IActionResult OnPostDelegate(long delegateUserId, string? from, string? to) => Do(() => Reg.SetDelegate(delegateUserId, from, to, User), "Delegate saved.", "/Assets/Requests?view=delegate");
    public IActionResult OnPostUndelegate(long id) => Do(() => Reg.CancelDelegate(id, User), "Delegation cancelled.", "/Assets/Requests?view=delegate");
}
