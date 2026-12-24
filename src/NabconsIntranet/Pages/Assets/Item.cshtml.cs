using Microsoft.AspNetCore.Mvc;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Pages.Assets;

public class ItemModel(InwardAccess inward, InwardRepository inwardRepo, Db db) : AssetPage
{
    public Asset A { get; private set; } = null!;
    public List<AssetMovement> Trail { get; private set; } = new();
    public List<OfficeOption> Offices { get; private set; } = new();
    public List<StaffMember> Staff { get; private set; } = new();
    public AssetRequest? OpenRequest { get; private set; }
    public string? Invoice { get; private set; }
    public string? ToOffice { get; private set; }
    public bool Custodian { get; private set; }
    public bool It { get; private set; }
    public bool Receiver { get; private set; }
    public bool CanEdit { get; private set; }
    public bool CanVerify { get; private set; }
    public bool Values { get; private set; }
    public bool Reg0 { get; private set; }
    public AssetMovement? LastReturn { get; private set; }

    private bool Load(long id)
    {
        A = Repo.Get(id)!;
        if (A == null || !Access.CanSee(A, User)) return false;
        Reg0 = Access.SeesAll(User) || Access.IsCustodianOf(User, A.OfficeId);
        Custodian = Access.IsCustodianOf(User, A.OfficeId); It = Access.IsIt(User); Values = Reg0;
        Trail = Repo.Movements(id);
        if (!Reg0)
        {
            // a holder or an ITC member does not see who had the asset before
            foreach (var m in Trail) { m.FromHolder = m.FromHolder == null ? null : "another holder"; if (m.ToHolder != A.HolderShown) m.ToHolder = m.ToHolder == null ? null : "another holder"; m.Remarks = null; }
        }
        LastReturn = Trail.FirstOrDefault() is { Action: "Returned to store" } r && Custodian ? r : null;
        ToOffice = A.TransitToOfficeId is long t ? Repo.Offices(false).FirstOrDefault(o => o.Id == t)?.Name : null;
        return true;
    }

    public IActionResult OnGet(long id)
    {
        if (!Load(id)) return NotFound();
        Offices = Repo.Offices();
        Receiver = A.Status == AssetStatus.InTransit && A.TransitToOfficeId is long t && Access.IsCustodianOf(User, t);
        CanEdit = Reg.CanEdit(A, User);
        var settled = A.OpenRequest == 0 && !AssetStatus.Gone(A.Status) && A.Status is not (AssetStatus.InTransit or AssetStatus.Reserved or AssetStatus.PendingAck or AssetStatus.UnderRepair);
        CanVerify = settled && (It || (Custodian && A.Status is AssetStatus.ToVerify or AssetStatus.Untraceable));
        if (CanVerify) Staff = Repo.CurrentStaff();
        var rid = db.Scalar<long?>("SELECT RequestId FROM AssetRequestAssets WHERE AssetId = @id AND IsActive = 1", new { id }) ?? A.RequestId;
        if (rid is long q && Repo.Request(q) is { IsOpen: true } r && Repo.CanSee(r, User)) OpenRequest = r;
        if (A.InvoiceItemId is long inv && inwardRepo.Item(inv, User) is { } it && inward.CanView(it, User)) Invoice = it.Number;
        return Page();
    }

    private string Back(long id) => $"/Assets/Item/{id}";
    public IActionResult OnPostInspect(long id, long rv, string? condition, string? place, bool outOfService, string? remarks) => Do(() => Reg.Inspect(id, condition, place, outOfService, remarks, rv, User), "Condition recorded.", Back(id));
    public IActionResult OnPostDispatch(long id, long rv, long toOfficeId, string? remarks) => Do(() => Reg.Dispatch(id, toOfficeId, remarks, rv, User), "Sent. The receiving custodian has been told; print the gate pass if needed.", Back(id));
    public IActionResult OnPostReceive(long id, long rv, string? condition, string? place, string? remarks) => Do(() => Reg.ReceiveReturn(id, condition, place, remarks, rv, User), "Return recorded. Print the return slip if needed.", Back(id));
    public IActionResult OnPostTransit(long id, long rv, bool arrived, string? condition, string? place, string? remarks) => Do(() => Reg.ReceiveTransit(id, arrived, condition, place, remarks, rv, User), arrived ? "Received." : "Difference reported.", Back(id));
    public IActionResult OnPostVerify(long id, long rv, string? found, long? staffId, string? group, string? condition, string? place, long? officeId, string? remarks) =>
        Do(() => Reg.Verify(id, found, staffId, group, condition, place, officeId, remarks, rv, User), "Recorded.", Back(id));
    public IActionResult OnPostReview(long id, long rv) => Do(() => Reg.ClearReview(id, rv, User), "Marked as checked.", Back(id));

    public async Task<IActionResult> OnGetReturnSlipAsync(long id) => Load(id) && LastReturn != null ? await Download(Reports.ReturnSlip(A, LastReturn), "pdf") : NotFound();
    public async Task<IActionResult> OnGetGatePassAsync(long id) => Load(id) && Reg0 && A.Status == AssetStatus.InTransit ? await Download(Reports.GatePass(A, ToOffice ?? "", Trail.FirstOrDefault()), "pdf") : NotFound();
}
