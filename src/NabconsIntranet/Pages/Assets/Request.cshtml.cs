using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class RequestModel(FileStore store, InwardAccess inward, InwardRepository inwardRepo) : AssetPage
{
    [BindProperty] public AssetActInput Input { get; set; } = new();
    [BindProperty] public List<long> AssetIds { get; set; } = new();
    public AssetRequest R { get; private set; } = null!;
    public List<string> Can { get; private set; } = new();
    public List<AssetRequestAction> History { get; private set; } = new();
    public List<Asset> Assets { get; private set; } = new();
    public List<Asset> ToIssue { get; private set; } = new();
    public List<Asset> FreeHere { get; private set; } = new();
    public List<NameCount> Elsewhere { get; private set; } = new();
    public List<AssetFile> Files { get; private set; } = new();
    public List<PersonOption> Approvers { get; private set; } = new();
    public Asset? Old { get; private set; }
    public string? Invoice { get; private set; }
    public string? Blocked { get; private set; }
    public long Need { get; private set; }
    public bool Mine { get; private set; }
    public bool Slip { get; private set; }
    public string Accept => store.AcceptAttribute;

    private bool Load(long id)
    {
        R = Repo.Request(id)!;
        if (R == null || !Repo.CanSee(R, User)) return false;
        var active = Repo.Links(id).Where(l => l.IsActive || l.Done).Select(l => l.AssetId).ToHashSet();
        Assets = Repo.OfRequest(id).Where(a => active.Contains(a.Id)).ToList();
        Slip = R.Kind is AssetKind.New or AssetKind.Transfer && Assets.Any(a => a.Status is AssetStatus.PendingAck or AssetStatus.Issued or AssetStatus.Shared && a.HolderStaffId == R.BeneficiaryStaffId) && (Access.IsCustodianOf(User, R.OfficeId) || Access.SeesAll(User));
        return true;
    }

    public IActionResult OnGet(long id)
    {
        if (!Load(id)) return NotFound();
        Mine = R.RaisedByUserId == User.UserId();
        Can = Reg.AllowedActions(R, User);
        // explain a missing button: the step is with this user, but segregation of duties stops them
        var decide = R.Status switch { AssetStep.Recommend => "Recommend", AssetStep.IssueApproval => "ApproveIssue", AssetStep.Proposal => "Propose", AssetStep.Budget => "ConfirmBudget", AssetStep.Sanction or AssetStep.Sanction2 => "Sanction", AssetStep.Assess when R.Kind != AssetKind.Repair => "AssessForward", _ => null };
        if (decide != null && !Can.Contains(decide) && Repo.RequestsWaiting(User).Any(x => x.Id == id)) Blocked = Reg.BlockReason(R, decide, User);
        History = Repo.Actions(id); Files = Repo.Files(id);
        if (Can.Contains("Reserve") && R.TypeId is long t)
        {
            Need = Repo.Outstanding(R); FreeHere = Repo.FreeAt(t, R.OfficeId); Elsewhere = Repo.FreeByOffice(t).Where(x => x.Name != R.OfficeName).ToList();
        }
        if (Can.Contains("Issue")) ToIssue = Assets.Where(a => a.Status == AssetStatus.Reserved).ToList();
        if (R.ReplacesAssetId is long o) Old = Repo.Get(o);
        if (R.InvoiceItemId is long inv && inwardRepo.Item(inv, User) is { } it && inward.CanView(it, User)) Invoice = it.Number;
        if (User.IsAdmin()) Approvers = Repo.Approvers().Where(p => p.Id != User.UserId()).ToList();
        return Page();
    }

    public IActionResult OnPost(long id, string? act, long rv)
    {
        if (!Load(id)) return NotFound();
        Input.AssetIds = AssetIds;
        return Do(() => Reg.Act(id, act, Input, rv, User), "Done.", $"/Assets/Request/{id}");
    }

    public async Task<IActionResult> OnPostAttachAsync(long id, List<IFormFile> uploads)
    {
        try { Flash($"{await Reg.Attach(id, uploads, User)} file(s) added."); }
        catch (WorkflowException e) { FlashError(e.Message); }
        catch (UploadRejectedException e) { FlashError(e.Message); }
        return Redirect($"/Assets/Request/{id}");
    }

    public IActionResult OnPostReassign(long id, long toUserId, string? reason, long rv) => Do(() => Reg.Reassign(id, toUserId, reason, rv, User), "Reassigned.", $"/Assets/Request/{id}");
    public async Task<IActionResult> OnGetHandoverAsync(long id) => Load(id) && Slip ? await Download(Reports.Handover(R, Assets.Where(a => a.HolderStaffId == R.BeneficiaryStaffId).ToList()), "pdf") : NotFound();
}
