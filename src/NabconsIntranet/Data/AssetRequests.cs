using System.Globalization;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Data;

public sealed class AssetRequestInput
{
    public string? Kind { get; set; }
    public long? BeneficiaryStaffId { get; set; }
    public string? SharedGroup { get; set; }
    public long? TypeId { get; set; }
    public long Quantity { get; set; } = 1;
    public string? Purpose { get; set; }
    public string? RequiredBy { get; set; }
    public string? ReturnOn { get; set; }
    public long? ReplacesAssetId { get; set; }
    public string? Specification { get; set; }
    public long? RecommenderUserId { get; set; }
    public long OfficeId { get; set; }
    /// <summary>The asset a transfer, repair or loss is about.</summary>
    public long? AssetId { get; set; }
    public string? IncidentDate { get; set; }
    public string? PoliceRef { get; set; }
    /// <summary>Disposal: the assets proposed together.</summary>
    public List<long> AssetIds { get; set; } = new();
}

/// <summary>Everything a step form can send; each action reads only its own fields.</summary>
public sealed class AssetActInput
{
    public string? Remarks { get; set; }
    public List<long> AssetIds { get; set; } = new();
    public string? Estimate { get; set; }
    public string? Proposal { get; set; }
    public string? BudgetHead { get; set; }
    public string? OrderRef { get; set; }
    public string? OrderVendor { get; set; }
    public string? OrderDate { get; set; }
    public string? OrderValue { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? Make { get; set; }
    public string? Model { get; set; }
    public string? Units { get; set; }
    public string? UnitValue { get; set; }
    public string? WarrantyEnd { get; set; }
    public string? StoragePlace { get; set; }
    public string? Condition { get; set; }
    public string? Result { get; set; }
    public string? DisposalMethod { get; set; }
    public string? DisposalDate { get; set; }
    public string? DisposalBuyer { get; set; }
    public string? DisposalValue { get; set; }
    public bool DataWiped { get; set; }
}

public sealed partial class AssetRegister
{
    // action codes; the label is what the button says
    public static readonly Dictionary<string, string> ActionLabels = new()
    {
        ["Recommend"] = "Recommend", ["Reserve"] = "Reserve the ticked assets", ["NotAvailable"] = "Not enough in stock: send for purchase", ["ApproveIssue"] = "Approve issue",
        ["Propose"] = "Forward purchase proposal", ["ConfirmBudget"] = "Confirm budget", ["Sanction"] = "Sanction", ["RecordOrder"] = "Record order", ["Receive"] = "Receive units",
        ["Issue"] = "Issue the ticked assets", ["AcknowledgePaper"] = "Record signed slip", ["AssessRepair"] = "Start repair (no cost, warranty or AMC)", ["AssessPaid"] = "Send for sanction (paid repair)",
        ["AssessNoRepair"] = "Not repairable: take out of service", ["AssessForward"] = "Forward with technical opinion", ["RepairDone"] = "Repair finished", ["RecordDisposal"] = "Record disposal",
        ["Return"] = "Return to raiser", ["Reject"] = "Reject", ["Withdraw"] = "Withdraw", ["CancelRequest"] = "Cancel request",
    };
    /// <summary>What the history shows for an action, including the ones that are not buttons.</summary>
    public static string HistoryLabel(string action) => action switch
    {
        "OrderAboveSanction" => "Order above the sanctioned amount", "ReservationLapsed" => "Reservation lapsed", "Resubmitted" => "Sent again", "Disputed" => "Not accepted by the holder",
        _ => ActionLabels.GetValueOrDefault(action, action),
    };
    /// <summary>Actions that decide a step. One person may take only one of them in a round, and never on a request they raised or benefit from.</summary>
    private static readonly HashSet<string> Decisions = new() { "Recommend", "ApproveIssue", "Propose", "ConfirmBudget", "Sanction", "AssessPaid", "AssessForward" };

    private static readonly HashSet<string> RemarksNeeded = new() { "Return", "Reject", "CancelRequest", "AssessNoRepair" };

    private sealed class PersonRow { public long ActorUserId { get; set; } public string Action { get; set; } = ""; }

    // ================================================================= visibility of actions

    /// <summary>The actions this user can take now. The server checks the same list again when the action is posted.</summary>
    public List<string> AllowedActions(AssetRequest r, ClaimsPrincipal u)
    {
        var l = new List<string>();
        if (!r.IsOpen) return l;
        var uid = u.UserId();
        var mine = r.RaisedByUserId == uid;
        var named = r.CurrentUserId is long cu && (cu == uid || access.DelegatorsOf(uid).Contains(cu));
        var it = access.IsIt(u);
        var cust = access.IsCustodianOf(u, r.OfficeId);
        switch (r.Status)
        {
            case AssetStep.Recommend: if (named) l.AddRange(new[] { "Recommend", "Return", "Reject" }); break;
            case AssetStep.StockCheck: if (cust) l.AddRange(new[] { "Reserve", "NotAvailable", "Return" }); break;
            case AssetStep.IssueApproval: if (it) l.AddRange(new[] { "ApproveIssue", "Return", "Reject" }); break;
            case AssetStep.Proposal: if (it) l.AddRange(new[] { "Propose", "Return", "Reject" }); break;
            case AssetStep.Budget: if (access.IsFinance(u)) l.AddRange(new[] { "ConfirmBudget", "Return" }); break;
            case AssetStep.Sanction or AssetStep.Sanction2: if (named) l.AddRange(new[] { "Sanction", "Return", "Reject" }); break;
            case AssetStep.Order:
                if (it || cust) { l.Add("RecordOrder"); if (r.OrderRef != null) l.Add("Receive"); }
                if (cust) l.Add("Issue");
                break;
            case AssetStep.Ready: if (cust) l.Add("Issue"); break;
            case AssetStep.Ack: if (cust) l.AddRange(new[] { "AcknowledgePaper" }); break;
            case AssetStep.Assess:
                if (it) l.AddRange(r.Kind == AssetKind.Repair ? new[] { "AssessRepair", "AssessPaid", "AssessNoRepair", "Return" } : new[] { "AssessForward", "Return", "Reject" });
                break;
            case AssetStep.InRepair: if (it) l.Add("RepairDone"); break;
            case AssetStep.DisposalRecord: if (cust) l.Add("RecordDisposal"); break;
        }
        if (mine && r.Status is (AssetStep.Recommend or AssetStep.StockCheck or AssetStep.IssueApproval or AssetStep.Proposal or AssetStep.Budget or AssetStep.Sanction or AssetStep.Sanction2 or AssetStep.Assess or AssetStep.Returned)) l.Add("Withdraw");
        if (it && r.Status is (AssetStep.Order or AssetStep.Ready or AssetStep.DisposalRecord)) l.Add("CancelRequest");
        return l.Where(a => !Decisions.Contains(a) || BlockReason(r, a, u) == null).ToList();
    }

    /// <summary>Why this user may not take a deciding step (segregation of duties), or null.</summary>
    public string? BlockReason(AssetRequest r, string action, ClaimsPrincipal u)
    {
        using var c = db.Open();
        return Block(c, null, r, action, u);
    }

    private string? Block(SqliteConnection c, SqliteTransaction? tx, AssetRequest r, string action, ClaimsPrincipal u)
    {
        if (!Decisions.Contains(action)) return null;
        var uid = u.UserId();
        if (r.RaisedByUserId == uid) return "You raised this request, so another officer must decide it.";
        var staff = Db.Scalar<long?>(c, tx, "SELECT StaffId FROM Users WHERE Id = @uid", new { uid });
        if (staff != null && staff == r.BeneficiaryStaffId) return "This request is for you, so another officer must decide it.";
        var round = Db.Query<PersonRow>(c, tx, """
            SELECT ActorUserId, Action FROM AssetRequestActions WHERE RequestId = @Id AND ActorUserId = @uid
            AND Id >= (SELECT MAX(Id) FROM AssetRequestActions WHERE RequestId = @Id AND Action IN ('Submitted','Resubmitted'))
            """, new { r.Id, uid });
        // the second sanction is a separate step; repeating the same step after a fresh proposal is allowed
        if (round.Any(p => Decisions.Contains(p.Action) && (p.Action != action || r.Status == AssetStep.Sanction2))) return "You have already decided another step of this request, so another officer must take this one.";
        return null;
    }

    // ================================================================= raise, edit, resubmit

    private string NextNumber(SqliteConnection c, SqliteTransaction tx, long officeId)
    {
        var code = Db.Scalar<string>(c, tx, "SELECT Code FROM MasterItems WHERE Id = @officeId", new { officeId }) is { Length: > 0 } x ? x : "GEN";
        var fy = LeadRepository.FinancialYear(fmt.Today);
        var n = Db.Scalar<long>(c, tx, "INSERT INTO AssetSerials (OfficeCode, FinancialYear, LastSerial) VALUES (@code, @fy, 1) ON CONFLICT (OfficeCode, FinancialYear) DO UPDATE SET LastSerial = LastSerial + 1 RETURNING LastSerial", new { code, fy });
        return $"{o.NumberPrefix}/{code}/{fy}/{n:D5}";
    }

    private void CheckRecommender(SqliteConnection c, SqliteTransaction tx, long? id, long raiser, long? beneficiaryStaff)
    {
        if (id is not > 0 || Db.Scalar<long>(c, tx, "SELECT COUNT(*) FROM Users WHERE Id = @id AND IsActive = 1 AND (',' || Roles || ',') LIKE '%,Approver,%'", new { id }) == 0)
            throw new WorkflowException("Choose the recommending officer.");
        if (id == raiser) throw new WorkflowException("You cannot choose yourself as the recommending officer.");
        if (beneficiaryStaff != null && Db.Scalar<long?>(c, tx, "SELECT StaffId FROM Users WHERE Id = @id", new { id }) == beneficiaryStaff)
            throw new WorkflowException("The person who will get the asset cannot recommend it.");
    }

    /// <summary>Raises a request, or sends a returned one again (<paramref name="editId"/>). Returns the request id.</summary>
    public long Submit(AssetRequestInput i, ClaimsPrincipal u, long? editId = null, long rv = 0)
    {
        if (!o.Enabled || u.UserId() <= 0) throw new WorkflowException("Not available.");
        var uid = u.UserId();
        var kind = OneOf(i.Kind, AssetKind.Labels.Keys, "Choose what the request is for.");
        var purpose = T(kind switch { AssetKind.Repair => "What is wrong", AssetKind.Loss => "What happened", AssetKind.Disposal => "Condition and reason", _ => "Purpose" }, i.Purpose, 2000, true)!;
        var myStaff = access.StaffIdOf(u);
        var id = InTx(db, (c, tx) =>
        {
            AssetRequest? old = null;
            if (editId != null)
            {
                old = LoadReq(c, tx, editId.Value);
                if (old.RaisedByUserId != uid || old.Status != AssetStep.Returned) throw new WorkflowException("Only the raiser can change a returned request.");
                if (old.RowVersion != rv) throw new WorkflowException(Changed);
                if (old.Kind != kind) throw new WorkflowException("The kind of request cannot be changed. Withdraw it and raise a new one.");
            }
            long office; long? type = null, beneficiary = null; string? benName = null; long qty = 1;
            var subjects = new List<Asset>();
            string first;
            if (kind == AssetKind.New)
            {
                var t = TypeOf(i.TypeId ?? 0);
                var s = CurrentStaff(i.BeneficiaryStaffId ?? myStaff);
                if (i.Quantity is < 1 or > 50) throw new WorkflowException("Quantity must be between 1 and 50.");
                (type, beneficiary, benName, qty, office, first) = (t.Id, s.StaffId, s.FullName, i.Quantity, i.OfficeId, AssetStep.Recommend);
                if (i.ReplacesAssetId is long ra)
                {
                    var o1 = Load(c, tx, ra);
                    if (o1.HolderStaffId != s.StaffId) throw new WorkflowException("The asset to be replaced must be held by the person who will get the new one.");
                    if (qty != 1) throw new WorkflowException("A replacement is for one asset at a time.");
                }
            }
            else if (kind == AssetKind.Disposal)
            {
                var ids = i.AssetIds.Distinct().ToList();
                if (ids.Count == 0 && old != null) ids = Db.Query<Asset>(c, tx, "SELECT AssetId AS Id FROM AssetRequestAssets WHERE RequestId = @Id AND IsActive = 1", new { old.Id }).Select(a => a.Id).ToList();
                if (ids.Count is 0 or > 100) throw new WorkflowException("Tick between 1 and 100 assets.");
                subjects = ids.Select(x => Load(c, tx, x)).ToList();
                office = subjects[0].OfficeId;
                if (subjects.Any(a => a.OfficeId != office)) throw new WorkflowException("Propose the assets of one office at a time.");
                if (!access.IsCustodianOf(u, office)) throw new WorkflowException("Only the Asset Custodian of the office can propose disposal.");
                if (subjects.Any(a => a.Status is not (AssetStatus.DisposalRequested or AssetStatus.OutOfService or AssetStatus.InStock or AssetStatus.ToVerify))) throw new WorkflowException("Only assets in the store, out of service, to verify or already marked for disposal can be proposed.");
                qty = subjects.Count; first = AssetStep.Assess;
            }
            else
            {
                var a = Load(c, tx, i.AssetId ?? 0);
                if (!access.CanSee(a, u)) throw new WorkflowException(NotFound);
                var holder = a.HolderStaffId != null && a.HolderStaffId == myStaff;
                if (!holder && !access.IsCustodianOf(u, a.OfficeId) && !access.IsIt(u)) throw new WorkflowException("Only the holder or the custodian can do this.");
                if (kind != AssetKind.Repair || a.HolderStaffId != null)
                    if (a.Status is not (AssetStatus.Issued or AssetStatus.Shared) && !(kind != AssetKind.Transfer && a.Status is AssetStatus.InStock or AssetStatus.OutOfService or AssetStatus.Untraceable))
                        throw new WorkflowException($"This is not possible while the asset is \"{AssetStatus.Label(a.Status)}\".");
                if (kind == AssetKind.Repair && a.HolderStaffId == null && a.Status is not (AssetStatus.InStock or AssetStatus.OutOfService)) throw new WorkflowException("This asset is not in the store or with a holder.");
                subjects.Add(a);
                (office, type) = (a.OfficeId, a.TypeId);
                first = kind == AssetKind.Repair ? AssetStep.Assess : AssetStep.Recommend;
                if (kind == AssetKind.Transfer)
                {
                    if (a.Status is not (AssetStatus.Issued or AssetStatus.Shared)) throw new WorkflowException("Only an issued asset can be transferred to another employee.");
                    var s = CurrentStaff(i.BeneficiaryStaffId);
                    if (s.StaffId == a.HolderStaffId) throw new WorkflowException("Choose a different employee.");
                    (beneficiary, benName) = (s.StaffId, s.FullName);
                }
                else (beneficiary, benName) = (a.HolderStaffId, a.Holder);
            }
            OfficeName(c, tx, office);
            var needsRec = first == AssetStep.Recommend;
            if (needsRec) CheckRecommender(c, tx, i.RecommenderUserId, uid, kind == AssetKind.New || kind == AssetKind.Transfer ? beneficiary : null);
            var requiredBy = Day("Required by", i.RequiredBy);
            var returnOn = kind == AssetKind.New ? Day("Return date", i.ReturnOn) : null;
            if (returnOn != null && string.CompareOrdinal(returnOn, Today) <= 0) throw new WorkflowException("The return date must be in the future.");
            var incident = Day("Date of the incident", i.IncidentDate, kind == AssetKind.Loss);
            if (incident != null && string.CompareOrdinal(incident, Today) > 0) throw new WorkflowException("The incident date cannot be in the future.");
            var now = Db.Now();
            var v = new
            {
                kind, office, type, beneficiary, benName, qty, purpose, requiredBy, returnOn, incident, uid, name = u.DisplayName(), first, now, id = old?.Id,
                grp = kind == AssetKind.New ? T("Team or shared use", i.SharedGroup, 100) : null, repl = kind == AssetKind.New ? i.ReplacesAssetId : null, spec = T("Specification", i.Specification, 1000),
                rec = needsRec ? i.RecommenderUserId : null, police = T("Police report reference", i.PoliceRef, 100), number = old == null ? NextNumber(c, tx, office) : old.Number,
            };
            long rid;
            if (old == null)
                rid = Db.Insert(c, tx, """
                    INSERT INTO AssetRequests (Number, Kind, OfficeId, TypeId, BeneficiaryStaffId, BeneficiaryName, SharedGroup, Quantity, Purpose, RequiredBy, ReturnOn, ReplacesAssetId, Specification,
                                               RaisedByUserId, RaisedByName, RecommenderUserId, Status, StepSince, IncidentDate, PoliceRef, CreatedAt, UpdatedAt)
                    VALUES (@number, @kind, @office, @type, @beneficiary, @benName, @grp, @qty, @purpose, @requiredBy, @returnOn, @repl, @spec, @uid, @name, @rec, @first, @now, @incident, @police, @now, @now)
                    """, v);
            else
            {
                rid = old.Id;
                Db.Exec(c, tx, """
                    UPDATE AssetRequests SET OfficeId = @office, TypeId = @type, BeneficiaryStaffId = @beneficiary, BeneficiaryName = @benName, SharedGroup = @grp, Quantity = @qty, Purpose = @purpose, RequiredBy = @requiredBy,
                           ReturnOn = @returnOn, ReplacesAssetId = @repl, Specification = @spec, RecommenderUserId = @rec, IncidentDate = @incident, PoliceRef = @police,
                           RuleId = NULL, NeedsFinance = 0, Sanction1UserId = NULL, Sanction2UserId = NULL, EstimatedPaise = NULL, Proposal = NULL, BudgetHead = NULL, SanctionedPaise = NULL, PurchaseQty = 0 WHERE Id = @id
                    """, v);
                ReleaseAll(c, tx, rid, u, "Request sent again");
            }
            foreach (var a in subjects)
            {
                var fresh = old == null ? a : Load(c, tx, a.Id);
                Db.Exec(c, tx, "INSERT INTO AssetRequestAssets (RequestId, AssetId, Part, PrevStatus) VALUES (@rid, @aid, 'Subject', @st)", new { rid, aid = fresh.Id, st = fresh.Status });
                if (kind == AssetKind.Disposal && fresh.Status != AssetStatus.DisposalRequested) Change(c, tx, fresh, "Disposal proposed", u, x => x.Status = AssetStatus.DisposalRequested, null, rid);
            }
            var r = LoadReq(c, tx, rid);
            Step(c, tx, r, old == null ? "Submitted" : "Resubmitted", first, u, null, "Raiser");
            return rid;
        });
        Touch();
        audit.Log(editId == null ? "Asset.RequestRaised" : "Asset.RequestResubmitted", "AssetRequest", id, repo.Request(id)!.Number + "; " + AssetKind.Label(kind));
        return id;
    }

    // ================================================================= step engine

    private static AssetRequest LoadReq(SqliteConnection c, SqliteTransaction tx, long id) =>
        Db.Query<AssetRequest>(c, tx, AssetRepository.ReqSelect + " WHERE r.Id = @id", new { id }).FirstOrDefault() ?? throw new WorkflowException("Request not found.");

    /// <summary>Moves the request to a step, sets who holds it, writes the history row and notifies the next officer and the raiser.</summary>
    private void Step(SqliteConnection c, SqliteTransaction tx, AssetRequest r, string action, string to, ClaimsPrincipal? u, string? remarks, string actorRole)
    {
        long? user = null; string? role = null;
        switch (to)
        {
            case AssetStep.Recommend: user = r.RecommenderUserId; break;
            case AssetStep.StockCheck or AssetStep.Ready or AssetStep.Order or AssetStep.OldReturn or AssetStep.DisposalRecord: role = AssetRole.Custodian; break;
            case AssetStep.IssueApproval or AssetStep.Proposal or AssetStep.Assess or AssetStep.InRepair: role = AssetRole.It; break;
            case AssetStep.Budget: role = AssetRole.Finance; break;
            case AssetStep.Sanction: user = r.Sanction1UserId; break;
            case AssetStep.Sanction2: user = r.Sanction2UserId; break;
            case AssetStep.Returned: user = r.RaisedByUserId; break;
            case AssetStep.Ack: user = UserOfStaff(c, tx, r.BeneficiaryStaffId); if (user == null) role = AssetRole.Custodian; break;
        }
        var now = Db.Now();
        var n = Db.Exec(c, tx, """
            UPDATE AssetRequests SET Status = @to, CurrentUserId = @user, CurrentRole = @role, StepSince = @now, LastEscalatedOn = NULL, RowVersion = RowVersion + 1, UpdatedAt = @now,
                   ClosedAt = CASE WHEN @final = 1 THEN @now ELSE NULL END WHERE Id = @Id AND RowVersion = @RowVersion
            """, new { to, user, role, now, final = AssetStep.IsFinal(to), r.Id, r.RowVersion });
        if (n == 0) throw new WorkflowException(Changed);
        History(c, tx, r, action, to, u, remarks, actorRole, now);
        r.RowVersion++; r.Status = to; r.CurrentUserId = user; r.CurrentRole = role;
        var link = $"/Assets/Request/{r.Id}";
        var what = $"{r.Number}: {r.What}" + (r.BeneficiaryName == null ? "" : " for " + r.BeneficiaryName);
        var next = user != null ? DelegatesOf(c, tx, user.Value).Append(user.Value).Select(x => (long?)x) : role != null ? access.Ids(role, role == AssetRole.Custodian ? r.OfficeId : null).Select(x => (long?)x) : Array.Empty<long?>();
        Notify(c, tx, next.Where(x => x != r.RaisedByUserId || to == AssetStep.Returned), u, "Step", $"{AssetStep.Label(to)}: {what}", remarks, link, "AssetRequest", r.Id);
        if (to != AssetStep.Returned)
            Notify(c, tx, new long?[] { r.RaisedByUserId, AssetStep.IsFinal(to) ? UserOfStaff(c, tx, r.BeneficiaryStaffId) : null }, u, "Progress", $"{r.Number}: {(AssetStep.IsFinal(to) ? "" : "now ") + AssetStep.InSentence(to)}", remarks, link, "AssetRequest", r.Id);
    }

    private static void History(SqliteConnection c, SqliteTransaction tx, AssetRequest r, string action, string to, ClaimsPrincipal? u, string? remarks, string role, string now) =>
        Db.Exec(c, tx, "INSERT INTO AssetRequestActions (RequestId, At, ActorUserId, ActorName, ActorRole, Action, FromStatus, ToStatus, Remarks) VALUES (@Id, @now, @uid, @name, @role, @action, @from, @to, @remarks)",
            new { r.Id, now, uid = u?.UserId() ?? 0, name = u?.DisplayName() ?? "system", role, action, from = r.Status, to, remarks });

    /// <summary>A step that stays where it is (order recorded, units received, assets issued one by one).</summary>
    private static void Note(SqliteConnection c, SqliteTransaction tx, AssetRequest r, string action, ClaimsPrincipal u, string? remarks, string role)
    {
        var now = Db.Now();
        if (Db.Exec(c, tx, "UPDATE AssetRequests SET RowVersion = RowVersion + 1, UpdatedAt = @now WHERE Id = @Id AND RowVersion = @RowVersion", new { now, r.Id, r.RowVersion }) == 0) throw new WorkflowException(Changed);
        r.RowVersion++;
        History(c, tx, r, action, r.Status, u, remarks, role, now);
    }

    private List<long> DelegatesOf(SqliteConnection c, SqliteTransaction tx, long userId) => Db.Query<AssetDelegation>(c, tx,
        "SELECT DelegateUserId FROM AssetDelegations WHERE UserId = @userId AND CancelledAt IS NULL AND FromDate <= @Today AND ToDate >= @Today", new { userId, Today }).Select(d => d.DelegateUserId).ToList();

    private static List<AssetRequestLink> LinksOf(SqliteConnection c, SqliteTransaction tx, long rid, string? part = null) =>
        Db.Query<AssetRequestLink>(c, tx, "SELECT * FROM AssetRequestAssets WHERE RequestId = @rid AND IsActive = 1" + (part == null ? "" : " AND Part = @part") + " ORDER BY Id", new { rid, part });

    /// <summary>Gives up every asset the request still holds: reservations go back to stock, proposed assets to the status they had.</summary>
    private void ReleaseAll(SqliteConnection c, SqliteTransaction tx, long rid, ClaimsPrincipal? u, string why)
    {
        foreach (var l in LinksOf(c, tx, rid).Where(l => !l.Done))
        {
            var a = Load(c, tx, l.AssetId);
            if (a.Status == AssetStatus.PendingAck) continue;      // already handed over: the holder still has to acknowledge it
            Db.Exec(c, tx, "UPDATE AssetRequestAssets SET IsActive = 0 WHERE Id = @Id", new { l.Id });
            a = Load(c, tx, l.AssetId);
            if (l.Part == "Reserved" && a.Status == AssetStatus.Reserved) Change(c, tx, a, "Reservation released", u, x => { x.Status = AssetStatus.InStock; x.RequestId = null; x.ReservedUntil = null; }, why, rid);
            else if (l.Part == "Subject" && a.Status is AssetStatus.DisposalRequested && l.PrevStatus != null && l.PrevStatus != a.Status) Change(c, tx, a, "Disposal not taken further", u, x => x.Status = l.PrevStatus, why, rid);
        }
    }

    private AssetRule RuleFor(SqliteConnection c, SqliteTransaction tx, string kind, long? typeId, long paise)
    {
        var rules = Db.Query<AssetRule>(c, tx, """
            SELECT * FROM AssetRules WHERE IsActive = 1 AND Kind = @kind AND (TypeId IS NULL OR TypeId = @typeId) AND MinPaise <= @paise AND (MaxPaise IS NULL OR MaxPaise >= @paise) ORDER BY TypeId IS NULL, MinPaise DESC
            """, new { kind, typeId, paise });
        return rules.FirstOrDefault() ?? throw new WorkflowException(
            $"No approval rule covers \"{AssetKind.RuleLabels[kind]}\" for {Paise.Format(paise)}. Ask the Administrator to add it on Assets → Settings → Approval rules; nothing has been changed.");
    }

    private void ApplyRule(SqliteConnection c, SqliteTransaction tx, AssetRequest r, AssetRule rule, long paise, string? proposal)
    {
        Db.Exec(c, tx, "UPDATE AssetRequests SET RuleId = @rule, NeedsFinance = @fin, Sanction1UserId = @s1, Sanction2UserId = @s2, EstimatedPaise = @paise, Proposal = @proposal WHERE Id = @Id",
            new { rule = rule.Id, fin = rule.NeedsFinance, s1 = rule.Sanction1UserId, s2 = rule.Sanction2UserId, paise, proposal, r.Id });
        r.RuleId = rule.Id; r.NeedsFinance = rule.NeedsFinance; r.Sanction1UserId = rule.Sanction1UserId; r.Sanction2UserId = rule.Sanction2UserId; r.EstimatedPaise = paise;
    }

    private static long Amount(string? v, string label) { var p = Paise.Parse(v, label); return p > 0 ? p.Value : throw new WorkflowException(label + " is required."); }

    // ================================================================= actions

    /// <summary>Takes one step (DD-09 §4). Everything is checked again here; the pages only show what is allowed.</summary>
    public void Act(long id, string? action, AssetActInput i, long rv, ClaimsPrincipal u)
    {
        var number = InTx(db, (c, tx) =>
        {
            var r = LoadReq(c, tx, id);
            if (!repo.CanSee(r, u)) throw new WorkflowException("Request not found.");
            if (r.RowVersion != rv) throw new WorkflowException(Changed);
            if (action == null || !ActionLabels.ContainsKey(action)) throw new WorkflowException("Choose an action.");
            if (Block(c, tx, r, action, u) is { } why) throw new WorkflowException(why);
            if (!AllowedActions(r, u).Contains(action)) throw new WorkflowException("You cannot do this at the present step.");
            var rem = T("Remarks", i.Remarks, 1000, RemarksNeeded.Contains(action));
            switch (action)
            {
                case "Recommend":
                    if (r.Kind == AssetKind.New) Step(c, tx, r, action, AssetStep.StockCheck, u, rem, "Recommending officer");
                    else if (r.Kind == AssetKind.Loss) Step(c, tx, r, action, AssetStep.Assess, u, rem, "Recommending officer");
                    else TransferNow(c, tx, r, u, rem);
                    break;
                case "Reserve": Reserve(c, tx, r, i.AssetIds, false, u, rem); break;
                case "NotAvailable": Reserve(c, tx, r, i.AssetIds, true, u, rem); break;
                case "ApproveIssue": Step(c, tx, r, action, AssetStep.Ready, u, rem, "IT Approver"); break;
                case "Propose":
                {
                    var est = Amount(i.Estimate, "Estimated cost");
                    ApplyRule(c, tx, r, RuleFor(c, tx, AssetKind.Purchase, r.TypeId, est), est, T("Specification and reason", i.Proposal, 2000, true));
                    Step(c, tx, r, action, r.NeedsFinance ? AssetStep.Budget : AssetStep.Sanction, u, rem, "IT Approver");
                    break;
                }
                case "ConfirmBudget":
                    Db.Exec(c, tx, "UPDATE AssetRequests SET BudgetHead = @h WHERE Id = @id", new { h = T("Budget head", i.BudgetHead, 150, true), id });
                    Step(c, tx, r, action, AssetStep.Sanction, u, rem, "Finance");
                    break;
                case "Sanction":
                    if (r.Status == AssetStep.Sanction && r.Sanction2UserId != null) { Step(c, tx, r, action, AssetStep.Sanction2, u, rem, "Sanctioning authority"); break; }
                    Sanctioned(c, tx, r, u, rem);
                    break;
                case "RecordOrder": RecordOrder(c, tx, r, i, u, rem); break;
                case "Receive": Receive(c, tx, r, i, u, rem); break;
                case "Issue": Issue(c, tx, r, i.AssetIds, u, rem); break;
                case "AcknowledgePaper": Acknowledge(c, tx, r, null, u, rem ?? "Signed handover slip received", "Custodian"); break;
                case "AssessRepair": StartRepair(c, tx, r, u, rem, "AssessRepair"); break;
                case "AssessPaid":
                {
                    var est = Amount(i.Estimate, "Estimated cost");
                    ApplyRule(c, tx, r, RuleFor(c, tx, AssetKind.Repair, r.TypeId, est), est, T("Technical opinion", i.Proposal, 2000, true));
                    Step(c, tx, r, action, r.NeedsFinance ? AssetStep.Budget : AssetStep.Sanction, u, rem, "IT Approver");
                    break;
                }
                case "AssessNoRepair":
                {
                    var l = LinksOf(c, tx, id).Single();
                    var a = Load(c, tx, l.AssetId);
                    // an asset with a holder stays with them until the custodian receives it back
                    Change(c, tx, a, "Not repairable", u, x => { x.Condition = AssetCondition.NotWorking; if (x.HolderStaffId == null) x.Status = AssetStatus.OutOfService; else x.ReturnRequestedAt = Db.Now(); }, rem, id);
                    Finish(c, tx, r, u, action, rem, "IT Approver");
                    break;
                }
                case "AssessForward":
                {
                    var assets = LinksOf(c, tx, id).Select(l => Load(c, tx, l.AssetId)).ToList();
                    var value = assets.Sum(a => a.NetPaise ?? a.PurchasePaise ?? 0);
                    ApplyRule(c, tx, r, RuleFor(c, tx, r.Kind, assets.Select(a => a.TypeId).Distinct().Count() == 1 ? assets[0].TypeId : null, value), value, T("Technical opinion", i.Proposal, 2000, true));
                    Step(c, tx, r, action, r.NeedsFinance ? AssetStep.Budget : AssetStep.Sanction, u, rem, "IT Approver");
                    break;
                }
                case "RepairDone": RepairDone(c, tx, r, i, u, rem); break;
                case "RecordDisposal": RecordDisposal(c, tx, r, i, u, rem); break;
                case "Return": KeepOrRelease(c, tx, r, u, "Returned to raiser"); Step(c, tx, r, action, AssetStep.Returned, u, rem, RoleAt(r)); break;
                case "Reject": ReleaseAll(c, tx, id, u, "Request rejected"); Step(c, tx, r, action, AssetStep.Rejected, u, rem, RoleAt(r)); break;
                case "Withdraw": ReleaseAll(c, tx, id, u, "Request withdrawn"); Step(c, tx, r, action, AssetStep.Withdrawn, u, rem, "Raiser"); break;
                case "CancelRequest":
                    if (Db.Scalar<long>(c, tx, "SELECT COUNT(*) FROM Assets WHERE RequestId = @id AND Status = 'PendingAck'", new { id }) > 0) throw new WorkflowException("An asset issued on this request is waiting for acknowledgement; complete that first.");
                    ReleaseAll(c, tx, id, u, "Request cancelled"); Step(c, tx, r, action, AssetStep.Withdrawn, u, rem, "IT Approver");
                    break;
            }
            return r.Number;
        });
        Touch();
        audit.Log("Asset.Request" + action, "AssetRequest", id, number);
    }

    private static string RoleAt(AssetRequest r) => r.Status switch
    {
        AssetStep.Recommend => "Recommending officer", AssetStep.StockCheck => "Custodian", AssetStep.Budget => "Finance", AssetStep.Sanction or AssetStep.Sanction2 => "Sanctioning authority", _ => "IT Approver",
    };

    /// <summary>On return a disposal keeps its assets together (the raiser edits and sends it again); reservations are given up.</summary>
    private void KeepOrRelease(SqliteConnection c, SqliteTransaction tx, AssetRequest r, ClaimsPrincipal u, string why) { if (r.Kind == AssetKind.New) ReleaseAll(c, tx, r.Id, u, why); }

    private void Finish(SqliteConnection c, SqliteTransaction tx, AssetRequest r, ClaimsPrincipal? u, string action, string? remarks, string role)
    {
        Db.Exec(c, tx, "UPDATE AssetRequestAssets SET IsActive = 0, Done = 1 WHERE RequestId = @Id AND IsActive = 1", new { r.Id });
        Step(c, tx, r, action, AssetStep.Closed, u, remarks, role);
    }

    private void Reserve(SqliteConnection c, SqliteTransaction tx, AssetRequest r, List<long> ids, bool short_, ClaimsPrincipal u, string? rem)
    {
        ids = ids.Distinct().ToList();
        var need = repo.Outstanding(r);
        if (!short_ && ids.Count != need) throw new WorkflowException($"Tick exactly {need} asset(s), or send the shortfall for purchase.");
        if (short_ && ids.Count >= need) throw new WorkflowException("Enough assets are ticked: use \"Reserve\" instead.");
        var until = fmt.Today.AddDays(o.ReservationDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var aid in ids)
        {
            var a = Load(c, tx, aid);
            if (!a.Free) throw new WorkflowException($"Asset {a.Ref} is not free to issue ({a.NotFreeReason?.ToLowerInvariant()}).");
            if (a.TypeId != r.TypeId || a.OfficeId != r.OfficeId) throw new WorkflowException($"Asset {a.Ref} is not a {r.TypeName} at {r.OfficeName}.");
            Db.Exec(c, tx, "INSERT INTO AssetRequestAssets (RequestId, AssetId, Part, PrevStatus) VALUES (@Id, @aid, 'Reserved', 'InStock')", new { r.Id, aid });
            Change(c, tx, a, "Reserved", u, x => { x.Status = AssetStatus.Reserved; x.RequestId = r.Id; x.ReservedUntil = until; }, null, r.Id);
        }
        if (short_)
        {
            Db.Exec(c, tx, "UPDATE AssetRequests SET PurchaseQty = @q, ReceivedQty = 0, OrderRef = NULL, OrderVendor = NULL, OrderDate = NULL, OrderPaise = NULL WHERE Id = @Id", new { q = need - ids.Count, r.Id });
            Step(c, tx, r, "NotAvailable", AssetStep.Proposal, u, rem ?? $"{ids.Count} of {need} available in stock", "Custodian");
        }
        else Step(c, tx, r, "Reserve", AssetStep.IssueApproval, u, rem, "Custodian");
    }

    private void Sanctioned(SqliteConnection c, SqliteTransaction tx, AssetRequest r, ClaimsPrincipal u, string? rem)
    {
        Db.Exec(c, tx, "UPDATE AssetRequests SET SanctionedPaise = EstimatedPaise WHERE Id = @Id", new { r.Id });
        switch (r.Kind)
        {
            case AssetKind.New: Step(c, tx, r, "Sanction", AssetStep.Order, u, rem, "Sanctioning authority"); break;
            case AssetKind.Repair: StartRepair(c, tx, r, u, rem, "Sanction"); break;
            case AssetKind.Disposal: Step(c, tx, r, "Sanction", AssetStep.DisposalRecord, u, rem, "Sanctioning authority"); break;
            case AssetKind.Loss:
                foreach (var l in LinksOf(c, tx, r.Id)) Change(c, tx, Load(c, tx, l.AssetId), "Loss sanctioned", u, x => { x.Status = AssetStatus.Lost; ClearHolder(x); }, rem, r.Id);
                Finish(c, tx, r, u, "Sanction", rem, "Sanctioning authority");
                break;
        }
    }

    private void RecordOrder(SqliteConnection c, SqliteTransaction tx, AssetRequest r, AssetActInput i, ClaimsPrincipal u, string? rem)
    {
        if (r.ReceivedQty > 0) throw new WorkflowException("Units have already been received against this order.");
        var value = Amount(i.OrderValue, "Order value");
        var date = Day("Order date", i.OrderDate, true)!;
        if (string.CompareOrdinal(date, Today) > 0) throw new WorkflowException("The order date cannot be in the future.");
        var reference = T("PO / GeM order reference", i.OrderRef, 100, true); var vendor = T("Vendor", i.OrderVendor, 200, true);
        if (value > (r.SanctionedPaise ?? 0))
        {
            // above the sanction: no order is recorded; IT proposes again and a fresh sanction is needed
            Step(c, tx, r, "OrderAboveSanction", AssetStep.Proposal, u, $"Order value {Paise.Format(value)} ({reference}, {vendor}) is above the sanctioned {Paise.Format(r.SanctionedPaise)}. A fresh sanction is needed.", "IT / Custodian");
            return;
        }
        Db.Exec(c, tx, "UPDATE AssetRequests SET OrderRef = @reference, OrderVendor = @vendor, OrderDate = @date, OrderPaise = @value, InvoiceItemId = @inv WHERE Id = @Id",
            new { reference, vendor, date, value, inv = InvoiceId(c, tx, i.InvoiceNumber), r.Id });
        Note(c, tx, r, "RecordOrder", u, $"{reference}, {vendor}, {Paise.Format(value)}" + (rem == null ? "" : ". " + rem), "IT / Custodian");
    }

    /// <summary>Full or part receipt after inspection: each unit is registered and reserved for this request. Units that fail inspection are not entered.</summary>
    private void Receive(SqliteConnection c, SqliteTransaction tx, AssetRequest r, AssetActInput i, ClaimsPrincipal u, string? rem)
    {
        if (Db.Scalar<long>(c, tx, "SELECT COUNT(*) FROM AssetRequestActions WHERE RequestId = @Id AND ActorUserId = @uid AND Action = 'Sanction'", new { r.Id, uid = u.UserId() }) > 0)
            throw new WorkflowException("You sanctioned this purchase, so another person must receive the goods.");
        var t = TypeOf(r.TypeId ?? 0, false);
        var units = ParseUnits(new AssetInput { Units = i.Units ?? "" }, t).ToList();
        if (string.IsNullOrWhiteSpace(i.Units)) throw new WorkflowException("Enter one line for each unit received.");
        var bad = units.Where(x => x.Errors.Count > 0).Select(x => $"Line {x.Line}: " + string.Join("; ", x.Errors) + ".").ToList();
        if (bad.Count > 0) throw new WorkflowException(string.Join(" ", bad));
        var left = r.PurchaseQty - r.ReceivedQty;
        if (units.Count > left) throw new WorkflowException($"Only {left} unit(s) are still to be received.");
        var (make, model, place) = (T("Make", i.Make, 80, true), T("Model", i.Model, 120, true), T("Storage place", i.StoragePlace, 120, true));
        var value = Paise.Parse(i.UnitValue, "Value per unit"); var warranty = Day("Warranty end", i.WarrantyEnd);
        foreach (var x in units)
        {
            var aid = InsertAsset(c, tx, new Asset
            {
                Tag = x.Tag, TypeId = t.Id, Make = make, Model = model, SerialNo = x.Serial, Imei1 = x.Imei1, Imei2 = x.Imei2, OfficeId = r.OfficeId, StoragePlace = place, Vendor = r.OrderVendor, PoRef = r.OrderRef,
                InvoiceItemId = r.InvoiceItemId, PurchaseDate = Today, PurchasePaise = value, WarrantyEnd = warranty, Status = AssetStatus.Reserved, Condition = AssetCondition.Working, RequestId = r.Id, Source = "Purchase",
            }, u, "Received and inspected", $"Order {r.OrderRef}", r.Id);
            Db.Exec(c, tx, "INSERT INTO AssetRequestAssets (RequestId, AssetId, Part, PrevStatus) VALUES (@Id, @aid, 'Reserved', 'InStock')", new { r.Id, aid });
        }
        Db.Exec(c, tx, "UPDATE AssetRequests SET ReceivedQty = ReceivedQty + @n WHERE Id = @Id", new { n = units.Count, r.Id });
        r.ReceivedQty += units.Count;
        var text = $"{units.Count} unit(s) received, {r.PurchaseQty - r.ReceivedQty} to come" + (rem == null ? "" : ". " + rem);
        if (r.ReceivedQty >= r.PurchaseQty && LinksOf(c, tx, r.Id).Any(l => !l.Done && l.Part == "Reserved")) Step(c, tx, r, "Receive", AssetStep.Ready, u, text, "IT / Custodian");
        else Note(c, tx, r, "Receive", u, text, "IT / Custodian");
    }

    private void Issue(SqliteConnection c, SqliteTransaction tx, AssetRequest r, List<long> ids, ClaimsPrincipal u, string? rem)
    {
        var links = LinksOf(c, tx, r.Id, "Reserved").Where(l => !l.Done).ToList();
        ids = ids.Distinct().ToList();
        if (ids.Count == 0) throw new WorkflowException("Tick the asset(s) you are handing over.");
        var staff = repo.CurrentStaff().FirstOrDefault(s => s.StaffId == r.BeneficiaryStaffId) ?? throw new WorkflowException("The person this request is for is no longer in the staff directory. Cancel the request instead.");
        foreach (var aid in ids)
        {
            if (links.All(l => l.AssetId != aid)) throw new WorkflowException("Only assets reserved for this request can be issued.");
            var a = Load(c, tx, aid);
            if (a.Status == AssetStatus.PendingAck) throw new WorkflowException($"Asset {a.Ref} is already handed over.");
            if (a.Status != AssetStatus.Reserved || a.Condition != AssetCondition.Working) throw new WorkflowException($"Asset {a.Ref} cannot be issued.");
            Change(c, tx, a, "Issued", u, x =>
            {
                x.Status = AssetStatus.PendingAck; x.HolderStaffId = staff.StaffId; x.HolderText = null; x.HolderGroup = r.SharedGroup; x.ReservedUntil = null; x.ReturnDueOn = r.ReturnOn; x.StoragePlace = null;
            }, rem, r.Id);
        }
        // wait for the acknowledgement when nothing else is left to hand over or receive
        var waiting = LinksOf(c, tx, r.Id, "Reserved").Where(l => !l.Done).Select(l => Load(c, tx, l.AssetId)).Any(a => a.Status == AssetStatus.Reserved);
        if (r.Status == AssetStep.Ready && !waiting) Step(c, tx, r, "Issue", AssetStep.Ack, u, rem, "Custodian");
        else
        {
            Note(c, tx, r, "Issue", u, $"{ids.Count} asset(s) handed over" + (rem == null ? "" : ". " + rem), "Custodian");
            Notify(c, tx, new[] { UserOfStaff(c, tx, staff.StaffId) }, u, "Ack", $"{r.Number}: please acknowledge the asset(s) you received", null, "/Assets/Mine", "AssetRequest", r.Id);
        }
    }

    // ================================================================= acknowledgement by the holder

    /// <summary>The holder confirms (or disputes) one asset handed to them.</summary>
    public void HolderAck(long assetId, bool ok, string? remarks, long rv, ClaimsPrincipal u)
    {
        var a = InTx(db, (c, tx) =>
        {
            var x = LoadVisible(c, tx, assetId, u, rv);
            if (x.Status != AssetStatus.PendingAck || x.HolderStaffId == null || x.HolderStaffId != access.StaffIdOf(u) || x.RequestId is not long rid) throw new WorkflowException("There is nothing to acknowledge for this asset.");
            var r = LoadReq(c, tx, rid);
            if (ok) Acknowledge(c, tx, r, assetId, u, T("Remarks", remarks, 500), "Holder");
            else Dispute(c, tx, r, x, u, T("What is wrong", remarks, 500, true)!);
            return x;
        });
        Touch(); Audit(ok ? "Acknowledged" : "Disputed", a);
    }

    private void Acknowledge(SqliteConnection c, SqliteTransaction tx, AssetRequest r, long? onlyAsset, ClaimsPrincipal u, string? rem, string role)
    {
        if (onlyAsset == null && r.BeneficiaryStaffId != null && r.BeneficiaryStaffId == access.StaffIdOf(u)) throw new WorkflowException("Acknowledge your own asset on My assets.");
        var links = LinksOf(c, tx, r.Id).Where(l => !l.Done).ToList();
        var done = 0;
        foreach (var l in links.Where(l => onlyAsset == null || l.AssetId == onlyAsset))
        {
            var a = Load(c, tx, l.AssetId);
            if (a.Status != AssetStatus.PendingAck) continue;
            Change(c, tx, a, role == "Holder" ? "Acknowledged by holder" : "Acknowledged on paper", u, x => { x.Status = x.HolderGroup != null ? AssetStatus.Shared : AssetStatus.Issued; x.RequestId = null; }, rem, r.Id);
            Db.Exec(c, tx, "UPDATE AssetRequestAssets SET IsActive = 0, Done = 1 WHERE Id = @Id", new { l.Id });
            done++;
        }
        if (done == 0) throw new WorkflowException("There is nothing to acknowledge.");
        // finished when everything asked for has been acknowledged
        var issued = Db.Scalar<long>(c, tx, "SELECT COUNT(*) FROM AssetRequestAssets WHERE RequestId = @Id AND Done = 1", new { r.Id });
        if (r.Status != AssetStep.Ack || issued < r.Quantity) { Note(c, tx, r, "Acknowledged", u, rem, role); return; }
        if (r.ReplacesAssetId is long old && Load(c, tx, old) is var o1 && o1.HolderStaffId == r.BeneficiaryStaffId && !AssetStatus.Gone(o1.Status))
        {
            if (o1.ReturnRequestedAt == null) Change(c, tx, o1, "Return due (replaced)", u, x => x.ReturnRequestedAt = Db.Now(), r.Number, r.Id);
            Step(c, tx, r, "Acknowledged", AssetStep.OldReturn, u, rem, role);
        }
        else Finish(c, tx, r, u, "Acknowledged", rem, role);
    }

    private void Dispute(SqliteConnection c, SqliteTransaction tx, AssetRequest r, Asset a, ClaimsPrincipal u, string why)
    {
        Db.Exec(c, tx, "UPDATE AssetRequestAssets SET IsActive = 0 WHERE RequestId = @Id AND AssetId = @aid AND IsActive = 1", new { r.Id, aid = a.Id });
        if (r.Kind == AssetKind.Transfer)
        {
            // the asset goes back to the name of the person who had it
            var prev = Db.Query<TransferRow>(c, tx, "SELECT FromStaffId, FromStatus FROM AssetMovements WHERE AssetId = @aid AND RequestId = @rid AND Action = 'Transferred' ORDER BY Id DESC LIMIT 1", new { aid = a.Id, rid = r.Id }).First();
            Change(c, tx, a, "Transfer disputed", u, x => { x.HolderStaffId = prev.FromStaffId; x.Status = prev.FromStatus ?? AssetStatus.Issued; x.RequestId = null; }, why, r.Id);
            Step(c, tx, r, "Disputed", AssetStep.Rejected, u, why, "Holder");
            return;
        }
        Change(c, tx, a, "Disputed by holder", u, x => { ClearHolder(x); x.Status = AssetStatus.InStock; x.Condition = AssetCondition.NotRecorded; x.RequestId = null; }, why, r.Id);
        // the custodian finds another asset; other units on the request are kept
        ReleaseAll(c, tx, r.Id, u, "Issue disputed");
        Step(c, tx, r, "Disputed", AssetStep.StockCheck, u, why, "Holder");
    }

    private sealed class TransferRow { public long? FromStaffId { get; set; } public string? FromStatus { get; set; } }

    private void TransferNow(SqliteConnection c, SqliteTransaction tx, AssetRequest r, ClaimsPrincipal u, string? rem)
    {
        var a = Load(c, tx, LinksOf(c, tx, r.Id).Single().AssetId);
        if (a.Status is not (AssetStatus.Issued or AssetStatus.Shared)) throw new WorkflowException("The asset is no longer issued; reject this request.");
        CurrentStaff(r.BeneficiaryStaffId);
        Notify(c, tx, new[] { UserOfStaff(c, tx, a.HolderStaffId) }, u, "Transfer", $"Asset {a.Ref} is transferred to {r.BeneficiaryName}", null, "/Assets/Mine", "Asset", a.Id);
        Change(c, tx, a, "Transferred", u, x => { x.HolderStaffId = r.BeneficiaryStaffId; x.HolderText = null; x.HolderGroup = null; x.Status = AssetStatus.PendingAck; x.RequestId = r.Id; x.ReturnRequestedAt = null; }, rem, r.Id);
        Step(c, tx, r, "Recommend", AssetStep.Ack, u, rem, "Recommending officer");
    }

    // ================================================================= repair and disposal

    private void StartRepair(SqliteConnection c, SqliteTransaction tx, AssetRequest r, ClaimsPrincipal u, string? rem, string action)
    {
        var a = Load(c, tx, LinksOf(c, tx, r.Id).Single().AssetId);
        Change(c, tx, a, "Sent for repair", u, x => { x.Status = AssetStatus.UnderRepair; x.Condition = AssetCondition.NeedsRepair; x.RequestId = r.Id; }, rem, r.Id);
        Step(c, tx, r, action, AssetStep.InRepair, u, rem, action == "Sanction" ? "Sanctioning authority" : "IT Approver");
    }

    private void RepairDone(SqliteConnection c, SqliteTransaction tx, AssetRequest r, AssetActInput i, ClaimsPrincipal u, string? rem)
    {
        var l = LinksOf(c, tx, r.Id).Single();
        var a = Load(c, tx, l.AssetId);
        var result = OneOf(i.Result, new[] { "holder", "store", "failed" }, "Choose the result of the repair.");
        if (result == "holder" && a.HolderStaffId == null) throw new WorkflowException("This asset has no holder; choose \"to the store\".");
        Change(c, tx, a, result == "failed" ? "Repair not successful" : "Repaired", u, x =>
        {
            x.RequestId = null; x.Condition = result == "failed" ? AssetCondition.NotWorking : AssetCondition.Working;
            if (result == "holder") x.Status = x.HolderGroup != null ? AssetStatus.Shared : AssetStatus.Issued;
            else { ClearHolder(x); x.Status = result == "failed" ? AssetStatus.OutOfService : AssetStatus.InStock; }
        }, rem, r.Id);
        Db.Exec(c, tx, "UPDATE AssetRequests SET Outcome = @x WHERE Id = @Id", new { x = result switch { "holder" => "Repaired, back with the holder", "store" => "Repaired, returned to the store", _ => "Repair not successful" }, r.Id });
        Finish(c, tx, r, u, "RepairDone", rem, "IT Approver");
    }

    private void RecordDisposal(SqliteConnection c, SqliteTransaction tx, AssetRequest r, AssetActInput i, ClaimsPrincipal u, string? rem)
    {
        var assets = LinksOf(c, tx, r.Id).Select(l => Load(c, tx, l.AssetId)).ToList();
        var types = repo.Types(false).ToDictionary(t => t.Id);
        if (assets.Any(a => types[a.TypeId].HasStorage) && !i.DataWiped) throw new WorkflowException("Confirm that the data on every device with storage has been wiped (or the disk destroyed).");
        var date = Day("Disposal date", i.DisposalDate, true)!;
        if (string.CompareOrdinal(date, Today) > 0) throw new WorkflowException("The disposal date cannot be in the future.");
        Db.Exec(c, tx, "UPDATE AssetRequests SET DisposalMethod = @m, DisposalDate = @date, DisposalBuyer = @b, DisposalPaise = @p, DataWiped = @w WHERE Id = @Id", new
        {
            m = OneOf(i.DisposalMethod, new[] { "Sale", "Buyback", "E-waste recycler", "Write-off", "Returned to owner" }, "Choose the method of disposal."), date,
            b = T("Buyer / recycler", i.DisposalBuyer, 200), p = Paise.Parse(i.DisposalValue, "Value received"), w = i.DataWiped, r.Id,
        });
        foreach (var a in assets) Change(c, tx, a, "Disposed", u, x => { x.Status = AssetStatus.Disposed; ClearHolder(x); }, i.DisposalMethod, r.Id);
        Finish(c, tx, r, u, "RecordDisposal", rem, "Custodian");
    }

    /// <summary>Closes replacement requests that were only waiting for this old asset.</summary>
    private void CloseOldReturns(SqliteConnection c, SqliteTransaction tx, long assetId, ClaimsPrincipal u)
    {
        foreach (var r in Db.Query<AssetRequest>(c, tx, AssetRepository.ReqSelect + " WHERE r.ReplacesAssetId = @assetId AND r.Status = 'OldReturn'", new { assetId })) Finish(c, tx, r, u, "Old asset returned", null, "Custodian");
    }

    // ================================================================= attachments, reassignment, delegation

    public async Task<int> Attach(long id, List<IFormFile> uploads, ClaimsPrincipal u)
    {
        var r = repo.Request(id);
        if (r == null || !repo.CanSee(r, u)) throw new WorkflowException("Request not found.");
        if (!r.IsOpen) throw new WorkflowException("Files can be added only while the request is open.");
        var list = uploads.Where(f => f.Length > 0).ToList();
        if (list.Count is 0 or > 5) throw new WorkflowException("Choose 1 to 5 files.");
        var stored = await files.SaveAllAsync(list, "assets");
        try
        {
            foreach (var f in stored)
                db.Insert("""
                    INSERT INTO AssetRequestFiles (RequestId, StoredPath, OriginalFileName, ContentType, SizeBytes, Sha256, UploadedByName, UploadedAt) VALUES (@id, @StoredPath, @OriginalFileName, @ContentType, @SizeBytes, @Sha256, @name, @now)
                    """, new { id, f.StoredPath, f.OriginalFileName, f.ContentType, f.SizeBytes, f.Sha256, name = u.DisplayName(), now = Db.Now() });
        }
        catch { foreach (var f in stored) if (db.Scalar<long>("SELECT COUNT(*) FROM AssetRequestFiles WHERE StoredPath = @StoredPath", new { f.StoredPath }) == 0) files.Delete(f.StoredPath); throw; }
        foreach (var f in stored) audit.Log("Asset.FileAdded", "AssetRequest", id, $"{r.Number}: {f.OriginalFileName} (SHA-256 {f.Sha256})");
        return stored.Count;
    }

    /// <summary>The Administrator moves a step held by one officer (recommendation or sanction) to another eligible officer.</summary>
    public void Reassign(long id, long toUserId, string? reason, long rv, ClaimsPrincipal u)
    {
        if (!u.IsAdmin()) throw new WorkflowException("Only the Administrator can reassign a step.");
        var why = T("Reason", reason, 500, true);
        var number = InTx(db, (c, tx) =>
        {
            var r = LoadReq(c, tx, id);
            if (r.RowVersion != rv) throw new WorkflowException(Changed);
            var col = r.Status switch { AssetStep.Recommend => "RecommenderUserId", AssetStep.Sanction => "Sanction1UserId", AssetStep.Sanction2 => "Sanction2UserId", _ => throw new WorkflowException("Only a recommendation or a sanction is held by one officer. Other steps are done by anyone with the role (Assets → Access).") };
            if (toUserId == u.UserId()) throw new WorkflowException("You cannot reassign a step to yourself.");
            if (toUserId == r.CurrentUserId) throw new WorkflowException("The step is already with this officer.");
            CheckRecommender(c, tx, toUserId, r.RaisedByUserId, r.BeneficiaryStaffId);
            Db.Exec(c, tx, $"UPDATE AssetRequests SET {col} = @toUserId WHERE Id = @id", new { toUserId, id });
            var name = Db.Scalar<string>(c, tx, "SELECT DisplayName FROM Users WHERE Id = @toUserId", new { toUserId });
            var from = r.CurrentUserName;
            switch (r.Status) { case AssetStep.Recommend: r.RecommenderUserId = toUserId; break; case AssetStep.Sanction: r.Sanction1UserId = toUserId; break; default: r.Sanction2UserId = toUserId; break; }
            Step(c, tx, r, "Reassigned", r.Status, u, $"From {from} to {name}: {why}", "Administrator");
            return r.Number;
        });
        Touch();
        audit.Log("Asset.RequestReassigned", "AssetRequest", id, $"{number}: to user #{toUserId}; {why}");
    }

    public void SetDelegate(long delegateUserId, string? from, string? to, ClaimsPrincipal u)
    {
        if (!u.IsApprover()) throw new WorkflowException("Only officers with the Approver role can name a delegate.");
        var (f, t) = (Day("From", from, true)!, Day("To", to, true)!);
        if (string.CompareOrdinal(t, f) < 0 || string.CompareOrdinal(t, Today) < 0) throw new WorkflowException("Check the dates of the delegation.");
        if (DateOnly.ParseExact(t, "yyyy-MM-dd").DayNumber - DateOnly.ParseExact(f, "yyyy-MM-dd").DayNumber > 90) throw new WorkflowException("A delegation can last at most 90 days.");
        if (delegateUserId == u.UserId() || repo.Approvers().All(p => p.Id != delegateUserId)) throw new WorkflowException("Choose another officer with the Approver role.");
        InTx(db, (c, tx) =>
        {
            Db.Exec(c, tx, "INSERT INTO AssetDelegations (UserId, DelegateUserId, FromDate, ToDate, CreatedAt) VALUES (@uid, @delegateUserId, @f, @t, @now)", new { uid = u.UserId(), delegateUserId, f, t, now = Db.Now() });
            Notify(c, tx, new long?[] { delegateUserId }, u, "Delegate", $"You act for {u.DisplayName()} on asset requests from {fmt.DateDot(f)} to {fmt.DateDot(t)}", null, "/Assets/Requests", "User", u.UserId());
            return 0;
        });
        Touch();
        audit.Log("Asset.DelegateSet", "User", u.UserId(), $"to user #{delegateUserId}, {f} to {t}");
    }

    public void CancelDelegate(long id, ClaimsPrincipal u)
    {
        if (db.Exec("UPDATE AssetDelegations SET CancelledAt = @now WHERE Id = @id AND UserId = @uid AND CancelledAt IS NULL", new { now = Db.Now(), id, uid = u.UserId() }) == 0) throw new WorkflowException("Delegation not found.");
        Touch();
        audit.Log("Asset.DelegateCancelled", "User", u.UserId());
    }
}
