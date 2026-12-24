using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class NewModel(Db db) : AssetPage
{
    [BindProperty] public AssetRequestInput Input { get; set; } = new();
    public AssetRequest? Editing { get; private set; }
    public string? Why { get; private set; }
    public string? Error { get; private set; }
    public Asset? Subject { get; private set; }
    public List<Asset> Assets { get; private set; } = new();
    public List<Asset> MyAssets { get; private set; } = new();
    public List<StaffMember> Staff { get; private set; } = new();
    public List<AssetType> Types { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public List<PersonOption> Approvers { get; private set; } = new();
    public List<NameCount> Free { get; private set; } = new();

    private bool Load(long? id)
    {
        var mine = Access.StaffIdOf(User);
        if (id is long rid)
        {
            Editing = Repo.Request(rid);
            if (Editing == null || Editing.RaisedByUserId != User.UserId() || Editing.Status != AssetStep.Returned) return false;
            Why = Repo.Actions(rid).LastOrDefault(a => a.Action == "Return")?.Remarks;
        }
        Input.Kind = Input.Kind != null && AssetKind.Labels.ContainsKey(Input.Kind) ? Input.Kind : AssetKind.New;
        if (Input.AssetId is long aid)
        {
            Subject = Repo.Get(aid);
            if (Subject == null || !Access.CanSee(Subject, User)) return false;
        }
        else if (Input.Kind is AssetKind.Transfer or AssetKind.Repair or AssetKind.Loss) return false;
        if (Input.Kind == AssetKind.Disposal)
        {
            Assets = Input.AssetIds.Distinct().Take(100).Select(x => Repo.Get(x)).Where(a => a != null && Access.IsCustodianOf(User, a.OfficeId)).Select(a => a!).ToList();
            if (Assets.Count == 0) return false;
        }
        if (Input.Kind is AssetKind.New or AssetKind.Transfer) Staff = Repo.CurrentStaff();
        if (Input.Kind == AssetKind.New)
        {
            Types = Repo.Types(); Offices = Repo.Offices(); MyAssets = mine is long s ? Repo.HeldBy(s) : new();
            Free = db.Query<NameCount>($"SELECT m.Name, t.Name AS Name2, COUNT(*) AS N {AssetRepository.From} WHERE {AssetRepository.FreeSql} GROUP BY m.Name, t.Name ORDER BY m.Name, t.Name");
        }
        Approvers = Repo.Approvers().Where(p => p.Id != User.UserId()).ToList();
        return true;
    }

    public IActionResult OnGet(long? id, string? kind, long? asset, long? replaces, [FromQuery] List<long> assets)
    {
        if (id is long rid && Repo.Request(rid) is { } r)
        {
            var linked = Repo.OfRequest(rid).Select(a => a.Id).ToList();
            Input = new()
            {
                Kind = r.Kind, BeneficiaryStaffId = r.BeneficiaryStaffId, SharedGroup = r.SharedGroup, TypeId = r.TypeId, Quantity = r.Quantity, Purpose = r.Purpose, RequiredBy = r.RequiredBy, ReturnOn = r.ReturnOn,
                ReplacesAssetId = r.ReplacesAssetId, Specification = r.Specification, RecommenderUserId = r.RecommenderUserId, OfficeId = r.OfficeId, IncidentDate = r.IncidentDate, PoliceRef = r.PoliceRef,
                AssetId = r.Kind is AssetKind.New or AssetKind.Disposal ? null : linked.FirstOrDefault(), AssetIds = r.Kind == AssetKind.Disposal ? linked : new(),
            };
        }
        else
        {
            var me = Access.StaffIdOf(User);
            Input = new() { Kind = kind, AssetId = asset, ReplacesAssetId = replaces, AssetIds = assets, BeneficiaryStaffId = kind == AssetKind.Transfer ? null : me, OfficeId = Repo.OfficeOf(me is long s ? Repo.Staff(s) : null)?.Id ?? 0 };
            if (replaces is long x && Repo.Get(x) is { } old && Access.CanSee(old, User)) { Input.TypeId = old.TypeId; Input.OfficeId = old.OfficeId; Input.BeneficiaryStaffId = old.HolderStaffId; }
        }
        return Load(id) ? Page() : NotFound();
    }

    public IActionResult OnPost(long? id, long? rv)
    {
        if (!Load(id)) return NotFound();
        try
        {
            var rid = Reg.Submit(Input, User, id, rv ?? 0);
            Flash($"{Repo.Request(rid)!.Number} submitted.");
            return Redirect($"/Assets/Request/{rid}");
        }
        catch (WorkflowException e) { Error = e.Message; return Page(); }
    }
}
