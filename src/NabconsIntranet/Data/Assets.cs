using System.Security.Claims;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Data;

// =====================================================================================================================
// Asset management (release 1.8.0) — design: docs/designs/DD-09-asset-management.md
// This file: fixed codes, settings, records and the access rules. Queries: AssetRepository.cs; register and custody:
// AssetRegister.cs; requests and approvals: AssetRequests.cs; import: AssetImport.cs; exports and slips: AssetReports.cs.
// =====================================================================================================================

public static class AssetStatus
{
    public const string InStock = "InStock", Reserved = "Reserved", PendingAck = "PendingAck", Issued = "Issued", Shared = "Shared", InTransit = "InTransit",
        UnderRepair = "UnderRepair", OutOfService = "OutOfService", ToVerify = "ToVerify", DisposalRequested = "DisposalRequested", Disposed = "Disposed",
        Lost = "Lost", Untraceable = "Untraceable", Cancelled = "Cancelled";
    public static readonly Dictionary<string, string> Labels = new()
    {
        [InStock] = "In stock", [Reserved] = "Reserved", [PendingAck] = "Issued, awaiting acknowledgement", [Issued] = "Issued", [Shared] = "Shared use",
        [InTransit] = "In transit", [UnderRepair] = "Under repair", [OutOfService] = "Out of service", [ToVerify] = "To verify",
        [DisposalRequested] = "Disposal requested", [Disposed] = "Disposed", [Lost] = "Lost", [Untraceable] = "Untraceable", [Cancelled] = "Cancelled (entered in error)",
    };
    public static string Label(string? s) => s != null && Labels.TryGetValue(s, out var l) ? l : s ?? "";
    public const string GoneSql = "('Disposed','Lost','Cancelled')";
    public static bool Gone(string s) => s is Disposed or Lost or Cancelled;
    public static string Css(string s) => s switch
    {
        InStock => "success", Issued or Shared => "info", ToVerify or PendingAck or DisposalRequested or UnderRepair => "warning",
        Lost or Untraceable => "danger", _ => "neutral",
    };
}

public static class AssetCondition
{
    public const string Working = "Working", NeedsRepair = "NeedsRepair", NotWorking = "NotWorking", NotRecorded = "NotRecorded";
    public static readonly Dictionary<string, string> Labels = new()
    {
        [Working] = "Working", [NeedsRepair] = "Needs repair", [NotWorking] = "Not working", [NotRecorded] = "Not recorded",
    };
    public static string Label(string? s) => s != null && Labels.TryGetValue(s, out var l) ? l : s ?? "";
}

public static class AssetSource
{
    public static string Label(string s) => s switch { "Added" => "Added by ITC", "Purchase" => "Purchased", "Import" => "Imported", _ => s };
}

public static class AssetRole
{
    public const string Custodian = "Custodian", It = "ItApprover", Finance = "Finance", Viewer = "Viewer";
    public static readonly Dictionary<string, string> Labels = new()
    {
        [Custodian] = "Asset Custodian (per office)", [It] = "IT Approver", [Finance] = "Asset Finance", [Viewer] = "Asset Viewer (read-only)",
    };
    public static string Label(string? r) => r != null && Labels.TryGetValue(r, out var l) ? l : r ?? "";
}

public static class AssetKind
{
    public const string New = "New", Transfer = "Transfer", Repair = "Repair", Loss = "Loss", Disposal = "Disposal", Purchase = "Purchase";
    /// <summary>Kinds of request a user can raise.</summary>
    public static readonly Dictionary<string, string> Labels = new()
    {
        [New] = "New asset", [Transfer] = "Transfer to another employee", [Repair] = "Repair", [Loss] = "Loss, theft or damage", [Disposal] = "Disposal, buyback or write-off",
    };
    /// <summary>What an approval rule can cover.</summary>
    public static readonly Dictionary<string, string> RuleLabels = new()
    {
        [Purchase] = "Purchase", [Repair] = "Paid repair", [Loss] = "Loss, theft or damage", [Disposal] = "Disposal, buyback or write-off",
    };
    public static string Label(string k) => Labels.GetValueOrDefault(k, k);
}

/// <summary>Request steps (DD-09 §4). A step is held by one officer (CurrentUserId) or by a role's queue (CurrentRole).</summary>
public static class AssetStep
{
    public const string Recommend = "Recommend", StockCheck = "StockCheck", IssueApproval = "IssueApproval", Proposal = "Proposal", Budget = "Budget",
        Sanction = "Sanction", Sanction2 = "Sanction2", Order = "Order", Ready = "Ready", Ack = "Ack", OldReturn = "OldReturn", Assess = "Assess", InRepair = "InRepair",
        DisposalRecord = "DisposalRecord", Returned = "Returned", Closed = "Closed", Rejected = "Rejected", Withdrawn = "Withdrawn";
    public static readonly Dictionary<string, string> Labels = new()
    {
        [Recommend] = "With recommending officer", [StockCheck] = "Stock check (custodian)", [IssueApproval] = "Issue approval (IT)", [Proposal] = "Purchase proposal (IT)",
        [Budget] = "Budget check (Finance)", [Sanction] = "Sanction", [Sanction2] = "Second sanction", [Order] = "Order and receipt", [Ready] = "Ready to issue (custodian)",
        [Ack] = "Waiting for acknowledgement", [OldReturn] = "Waiting for the old asset", [Assess] = "Technical assessment (IT)", [InRepair] = "Under repair (IT)",
        [DisposalRecord] = "Sanctioned: disposal to be recorded", [Returned] = "Returned to raiser", [Closed] = "Closed", [Rejected] = "Rejected", [Withdrawn] = "Withdrawn / cancelled",
    };
    public static string Label(string? s) => s != null && Labels.TryGetValue(s, out var l) ? l : s ?? "";
    /// <summary>The label inside a sentence: only the first letter becomes small, so "IT" stays "IT".</summary>
    public static string InSentence(string s) => Label(s) is { Length: > 0 } l ? char.ToLowerInvariant(l[0]) + l[1..] : "";
    public const string FinalSql = "('Closed','Rejected','Withdrawn')";
    public static bool IsFinal(string s) => s is Closed or Rejected or Withdrawn;
    public static string Css(string s) => s switch { Closed => "success", Rejected or Withdrawn => "neutral", Returned => "warning", _ => "info" };
}

/// <summary>Settings from the "Assets" section of appsettings.json; every key is optional (DD-09 §9).</summary>
public sealed class AssetOptions
{
    public bool Enabled { get; set; } = true;
    public string NumberPrefix { get; set; } = "NCS/AST";
    /// <summary>ITC = Information Technology Group, the IT team of NABCONS. The full name is recognised as well as <see cref="ItcVerticalName"/>.</summary>
    public const string ItcFullName = "Information Technology Group";
    public static readonly string[] ItcOtherNames = { ItcFullName, ItcFullName + " (ITC)", "ITC - " + ItcFullName };
    /// <summary>The ITC group: its vertical in Master lists (id), or 0 to match by name. The choice on Assets → Access comes first.</summary>
    public long ItcVerticalId { get; set; }
    public string ItcVerticalName { get; set; } = "ITC";
    public int ReservationDays { get; set; } = 15;
    public int ReservationWarnDays { get; set; } = 3;
    public int AckReminderDays { get; set; } = 3;
    public int EscalateDays { get; set; } = 7;
    public int ExpirySoonDays { get; set; } = 60;
    public int ReminderHour { get; set; } = 9;
    public int MaxImportRows { get; set; } = 5000;
    public int MaxImportKB { get; set; } = 1900;

    public void Resolve()
    {
        if (string.IsNullOrWhiteSpace(NumberPrefix)) NumberPrefix = "NCS/AST";
        ReservationDays = Math.Clamp(ReservationDays, 1, 365);
        ReservationWarnDays = Math.Clamp(ReservationWarnDays, 0, ReservationDays);
        AckReminderDays = Math.Clamp(AckReminderDays, 1, 90);
        EscalateDays = Math.Clamp(EscalateDays, 1, 90);
        ExpirySoonDays = Math.Clamp(ExpirySoonDays, 1, 365);
        ReminderHour = Math.Clamp(ReminderHour, 0, 23);
        MaxImportRows = Math.Clamp(MaxImportRows, 1, 20000);
        MaxImportKB = Math.Clamp(MaxImportKB, 16, 1900);
    }
}

// ------------------------------------------------------------------------------------------------- records

public sealed class AssetType
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool NeedsSerial { get; set; }
    public bool NeedsImei { get; set; }
    public bool HasStorage { get; set; }
    public string? TagPrefix { get; set; }
    public long? ReplacementYears { get; set; }
    public long MinStock { get; set; }
    public long SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class Asset
{
    public long Id { get; set; }
    public string? TempRef { get; set; }
    public string? Tag { get; set; }
    public long TypeId { get; set; }
    public string? Make { get; set; }
    public string? Model { get; set; }
    public string? Description { get; set; }
    public string? SerialNo { get; set; }
    public string? SerialKey { get; set; }
    public string? Imei1 { get; set; }
    public string? Imei2 { get; set; }
    public string? SimNo { get; set; }
    public string OwnerOrg { get; set; } = "NABCONS";
    public long OfficeId { get; set; }
    public string? StoragePlace { get; set; }
    public string? Vendor { get; set; }
    public string? PoRef { get; set; }
    public long? InvoiceItemId { get; set; }
    public string? PurchaseDate { get; set; }
    public long? PurchasePaise { get; set; }
    public long? NetPaise { get; set; }
    public string? NetAsOn { get; set; }
    public string? WarrantyEnd { get; set; }
    public string? AmcEnd { get; set; }
    public string Status { get; set; } = "";
    public string Condition { get; set; } = "";
    public long? HolderStaffId { get; set; }
    public string? HolderText { get; set; }
    public string? HolderGroup { get; set; }
    public string? HolderSince { get; set; }
    public string? ReturnDueOn { get; set; }
    public long? RequestId { get; set; }
    public string? ReservedUntil { get; set; }
    public long? TransitToOfficeId { get; set; }
    public string? ReturnRequestedAt { get; set; }
    public string? StockSince { get; set; }
    public string? Remarks { get; set; }
    public string? SiteCode { get; set; }
    public string? SourceRef { get; set; }
    public string? ReviewNeeded { get; set; }
    public string? ReviewClearedByName { get; set; }
    public string? ReviewClearedAt { get; set; }
    public string Source { get; set; } = "";
    public long? AddedByUserId { get; set; }
    public string AddedByName { get; set; } = "";
    public string AddedAt { get; set; } = "";
    public long RowVersion { get; set; }
    public string UpdatedAt { get; set; } = "";
    // joined
    public string TypeName { get; set; } = "";
    public string OfficeName { get; set; } = "";
    public string? HolderName { get; set; }
    public string? HolderCode { get; set; }
    public string? HolderVertical { get; set; }
    public string? RequestNumber { get; set; }
    public long OpenRequest { get; set; }

    public string Ref => Tag ?? TempRef ?? "#" + Id;
    public string Title => string.Join(" ", new[] { Make, Model }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } t ? t : Description ?? TypeName;
    /// <summary>The person (directory entry, else the name in the imported list) or team that holds it.</summary>
    public string? Holder => HolderName ?? HolderText;
    public string? HolderShown => (Holder, HolderGroup) switch { (null, null) => null, (null, var g) => g, (var h, null) => h, var (h, g) => $"{h} ({g})" };
    /// <summary>Free to issue (DD-09 §3): in stock, working, no reservation and no open request. The one definition used everywhere.</summary>
    public bool Free => Status == AssetStatus.InStock && Condition == AssetCondition.Working && OpenRequest == 0;
    public string? NotFreeReason => Free ? null : Status != AssetStatus.InStock ? AssetStatus.Label(Status) : Condition != AssetCondition.Working ? "Condition: " + AssetCondition.Label(Condition).ToLowerInvariant() : "Has an open request";
}

public sealed class AssetMovement
{
    public long Id { get; set; }
    public long AssetId { get; set; }
    public string At { get; set; } = "";
    public string ActorName { get; set; } = "";
    public string Action { get; set; } = "";
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = "";
    public string? FromCondition { get; set; }
    public string ToCondition { get; set; } = "";
    public string? FromHolder { get; set; }
    public string? ToHolder { get; set; }
    public long? RequestId { get; set; }
    public string? Remarks { get; set; }
    public string? FromOffice { get; set; }
    public string? ToOffice { get; set; }
    public string? RequestNumber { get; set; }
    public string? AssetRef { get; set; }
}

public sealed class AssetRequest
{
    public long Id { get; set; }
    public string Number { get; set; } = "";
    public string Kind { get; set; } = "";
    public long OfficeId { get; set; }
    public long? TypeId { get; set; }
    public long? BeneficiaryStaffId { get; set; }
    public string? BeneficiaryName { get; set; }
    public string? SharedGroup { get; set; }
    public long Quantity { get; set; } = 1;
    public string Purpose { get; set; } = "";
    public string? RequiredBy { get; set; }
    public string? ReturnOn { get; set; }
    public long? ReplacesAssetId { get; set; }
    public string? Specification { get; set; }
    public long RaisedByUserId { get; set; }
    public string RaisedByName { get; set; } = "";
    public long? RecommenderUserId { get; set; }
    public string Status { get; set; } = "";
    public long? CurrentUserId { get; set; }
    public string? CurrentRole { get; set; }
    public string StepSince { get; set; } = "";
    public long? RuleId { get; set; }
    public bool NeedsFinance { get; set; }
    public long? Sanction1UserId { get; set; }
    public long? Sanction2UserId { get; set; }
    public long? EstimatedPaise { get; set; }
    public string? Proposal { get; set; }
    public string? BudgetHead { get; set; }
    public long? SanctionedPaise { get; set; }
    public string? OrderRef { get; set; }
    public string? OrderVendor { get; set; }
    public string? OrderDate { get; set; }
    public long? OrderPaise { get; set; }
    public long? InvoiceItemId { get; set; }
    public long ReceivedQty { get; set; }
    public long PurchaseQty { get; set; }
    public string? IncidentDate { get; set; }
    public string? PoliceRef { get; set; }
    public string? Outcome { get; set; }
    public string? DisposalMethod { get; set; }
    public string? DisposalDate { get; set; }
    public string? DisposalBuyer { get; set; }
    public long? DisposalPaise { get; set; }
    public bool DataWiped { get; set; }
    public long RowVersion { get; set; }
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string? ClosedAt { get; set; }
    // joined
    public string? TypeName { get; set; }
    public string OfficeName { get; set; } = "";
    public string? CurrentUserName { get; set; }
    public string? RecommenderName { get; set; }
    public string? Sanction1Name { get; set; }
    public string? Sanction2Name { get; set; }
    public string? InvoiceNumber { get; set; }

    public bool IsOpen => !AssetStep.IsFinal(Status);
    public string With => !IsOpen ? "" : CurrentUserName ?? (CurrentRole == null ? "" : AssetRole.Label(CurrentRole));
    public string What => Kind == AssetKind.New ? $"{Quantity} × {TypeName}" + (ReplacesAssetId != null ? " (replacement)" : "") : AssetKind.Label(Kind);
}

public sealed class AssetRequestAction
{
    public long Id { get; set; }
    public string At { get; set; } = "";
    public long ActorUserId { get; set; }
    public string ActorName { get; set; } = "";
    public string? ActorRole { get; set; }
    public string Action { get; set; } = "";
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = "";
    public string? Remarks { get; set; }
}

public sealed class AssetRequestLink
{
    public long Id { get; set; }
    public long RequestId { get; set; }
    public long AssetId { get; set; }
    public string Part { get; set; } = "";
    public string? PrevStatus { get; set; }
    public bool IsActive { get; set; }
    public bool Done { get; set; }
}

public sealed class AssetFile
{
    public long Id { get; set; }
    public long RequestId { get; set; }
    public string StoredPath { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string UploadedByName { get; set; } = "";
    public string UploadedAt { get; set; } = "";
}

public sealed class AssetRule
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public long? TypeId { get; set; }
    public long MinPaise { get; set; }
    public long? MaxPaise { get; set; }
    public long Sanction1UserId { get; set; }
    public long? Sanction2UserId { get; set; }
    public bool NeedsFinance { get; set; }
    public bool IsActive { get; set; }
    public string CreatedByName { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string? RetiredByName { get; set; }
    public string? RetiredAt { get; set; }
    public string? TypeName { get; set; }
    public string? Sanction1Name { get; set; }
    public string? Sanction2Name { get; set; }
}

public sealed class AssetMember
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public string Role { get; set; } = "";
    public long OfficeId { get; set; }
    public string GrantedByName { get; set; } = "";
    public string GrantedAt { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Username { get; set; } = "";
    public bool IsActive { get; set; }
    public string? OfficeName { get; set; }
}

public sealed class AssetMemberChange
{
    public string Action { get; set; } = "";
    public string? Role { get; set; }
    public string? OfficeName { get; set; }
    public string ActorName { get; set; } = "";
    public string At { get; set; } = "";
    public string DisplayName { get; set; } = "";
}

public sealed class AssetDelegation
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public long DelegateUserId { get; set; }
    public string FromDate { get; set; } = "";
    public string ToDate { get; set; } = "";
    public string? UserName { get; set; }
    public string? DelegateName { get; set; }
}

public sealed class AssetSite
{
    public string SiteCode { get; set; } = "";
    public long OfficeId { get; set; }
    public string? OfficeName { get; set; }
    public string UpdatedByName { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public sealed class AssetExit
{
    public long Id { get; set; }
    public long StaffId { get; set; }
    public string StaffName { get; set; } = "";
    public string? LeavingOn { get; set; }
    public string Status { get; set; } = "";
    public string OpenedAt { get; set; } = "";
    public string? SignedOffByName { get; set; }
    public string? SignedOffAt { get; set; }
    public string? Remarks { get; set; }
    public long Held { get; set; }
}

public sealed class AssetCycle
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string CutOff { get; set; } = "";
    public string Status { get; set; } = "";
    public string OpenedByName { get; set; } = "";
    public string OpenedAt { get; set; } = "";
    public string? ClosedByName { get; set; }
    public string? ClosedAt { get; set; }
    public long Total { get; set; }
    public long Confirmed { get; set; }
    public long Different { get; set; }
    public long Unresolved { get; set; }
    public bool IsOpen => Status == "Open";
}

public sealed class AssetCycleItem
{
    public long Id { get; set; }
    public long CycleId { get; set; }
    public long AssetId { get; set; }
    public long OfficeId { get; set; }
    public string ExpectedStatus { get; set; } = "";
    public string? ExpectedHolder { get; set; }
    public string? Result { get; set; }
    public string? Remarks { get; set; }
    public string? ByName { get; set; }
    public string? At { get; set; }
    public string? ResolvedByName { get; set; }
    public string? ResolvedAt { get; set; }
    public string? AssetRef { get; set; }
    public string? AssetTitle { get; set; }
    public string? SerialNo { get; set; }
    public string? OfficeName { get; set; }
    public string? CycleTitle { get; set; }
}

public sealed class AssetConsumable
{
    public long Id { get; set; }
    public long OfficeId { get; set; }
    public string OfficeName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public long MinQty { get; set; }
    public long Qty { get; set; }
}

public sealed class NameCount
{
    public string? Name { get; set; }
    public string? Name2 { get; set; }
    public long N { get; set; }
    public long N2 { get; set; }
    public long N3 { get; set; }
}

// ------------------------------------------------------------------------------------------------- access rules

/// <summary>Who may see and do what (DD-09 §5). Grants are cached for at most 30 seconds and reloaded after every change.</summary>
public sealed class AssetAccess(Db db, AssetOptions o, MasterRepository masters, Fmt fmt)
{
    private sealed record Grant(string Role, long OfficeId);
    private volatile Dictionary<long, List<Grant>>? _grants;
    private long _loaded;
    private static readonly long Ttl = TimeSpan.FromSeconds(30).Ticks;

    public AssetOptions Options => o;

    private Dictionary<long, List<Grant>> Grants
    {
        get
        {
            var g = _grants;
            if (g != null && DateTime.UtcNow.Ticks - Interlocked.Read(ref _loaded) < Ttl) return g;
            g = db.Query<AssetMember>("SELECT m.UserId, m.Role, m.OfficeId FROM AssetMembers m JOIN Users u ON u.Id = m.UserId WHERE u.IsActive = 1")
                .GroupBy(m => m.UserId).ToDictionary(x => x.Key, x => x.Select(m => new Grant(m.Role, m.OfficeId)).ToList());
            Interlocked.Exchange(ref _loaded, DateTime.UtcNow.Ticks);
            _grants = g;
            return g;
        }
    }

    public void Invalidate() => _grants = null;

    private List<Grant> Of(ClaimsPrincipal u) => o.Enabled && Grants.TryGetValue(u.UserId(), out var l) ? l : new();
    private bool Has(ClaimsPrincipal u, string role) => Of(u).Any(g => g.Role == role);
    public bool IsIt(ClaimsPrincipal u) => Has(u, AssetRole.It);
    public bool IsFinance(ClaimsPrincipal u) => Has(u, AssetRole.Finance);
    public bool IsViewer(ClaimsPrincipal u) => Has(u, AssetRole.Viewer);
    public bool IsCustodian(ClaimsPrincipal u) => Has(u, AssetRole.Custodian);
    /// <summary>A custodian of this office; office 0 in a grant means every office.</summary>
    public bool IsCustodianOf(ClaimsPrincipal u, long officeId) => Of(u).Any(g => g.Role == AssetRole.Custodian && (g.OfficeId == 0 || g.OfficeId == officeId));

    /// <summary>The ITC group's vertical: chosen on Assets → Access, else the setting, else matched by name. Null when no active vertical matches.</summary>
    public string? ItcVertical
    {
        get
        {
            var all = masters.List(MasterTypes.Vertical);
            var chosen = long.TryParse(db.Scalar<string>("SELECT Value FROM AssetState WHERE Key = 'ItcVerticalId'"), out var id) ? id : o.ItcVerticalId;
            if (chosen > 0) return all.FirstOrDefault(v => v.Id == chosen)?.Name;
            return AssetOptions.ItcOtherNames.Prepend(o.ItcVerticalName).Select(n => all.FirstOrDefault(v => string.Equals(v.Name.Trim(), n, StringComparison.OrdinalIgnoreCase))?.Name).FirstOrDefault(n => n != null);
        }
    }

    public bool IsItc(ClaimsPrincipal u) =>
        o.Enabled && u.UserId() > 0 && !string.IsNullOrEmpty(u.Vertical()) && string.Equals(u.Vertical(), ItcVertical, StringComparison.OrdinalIgnoreCase);

    /// <summary>May add assets to stock without a request: the ITC group, IT Approvers, and custodians (own offices).</summary>
    public bool CanAdd(ClaimsPrincipal u) => IsItc(u) || IsIt(u) || IsCustodian(u);
    public bool CanAddAt(ClaimsPrincipal u, long officeId) => IsItc(u) || IsIt(u) || IsCustodianOf(u, officeId);

    /// <summary>Sees every asset and request.</summary>
    public bool SeesAll(ClaimsPrincipal u) => o.Enabled && (IsIt(u) || IsFinance(u) || IsViewer(u) || u.IsAuditor() || u.IsAdmin());
    public bool SeesRegister(ClaimsPrincipal u) => SeesAll(u) || IsCustodian(u);
    public bool SeesStock(ClaimsPrincipal u) => SeesRegister(u) || IsItc(u);
    public bool SeesValues(ClaimsPrincipal u) => SeesRegister(u);

    /// <summary>SQL: the user may see assets (alias a) in the register. Office ids are numbers from the grants table, never user text.</summary>
    public string RegisterSql(ClaimsPrincipal u, string office = "a.OfficeId")
    {
        if (SeesAll(u)) return "1 = 1";
        var c = CustodianSql(u, office);
        return c;
    }

    public string CustodianSql(ClaimsPrincipal u, string office)
    {
        var g = Of(u).Where(x => x.Role == AssetRole.Custodian).Select(x => x.OfficeId).ToList();
        return g.Count == 0 ? "1 = 0" : g.Contains(0) ? "1 = 1" : $"{office} IN ({string.Join(",", g)})";
    }

    public long? StaffIdOf(ClaimsPrincipal u) => db.Scalar<long?>("SELECT StaffId FROM Users WHERE Id = @id", new { id = u.UserId() });

    public bool CanSee(Asset a, ClaimsPrincipal u) =>
        SeesAll(u) || IsCustodianOf(u, a.OfficeId) || (a.TransitToOfficeId is long t && IsCustodianOf(u, t))
        || (IsItc(u) && (a.Status == AssetStatus.InStock || a.AddedByUserId == u.UserId()))
        || (a.HolderStaffId is long s && s == StaffIdOf(u));

    /// <summary>Users who have named this user as their delegate for today.</summary>
    public List<long> DelegatorsOf(long userId)
    {
        var today = fmt.Today.ToString("yyyy-MM-dd");
        return db.Query<AssetDelegation>("SELECT UserId FROM AssetDelegations WHERE DelegateUserId = @userId AND CancelledAt IS NULL AND FromDate <= @today AND ToDate >= @today",
            new { userId, today }).Select(d => d.UserId).Distinct().ToList();
    }

    /// <summary>SQL: the request (alias r) is waiting for this user — personally, through a delegation, or in the queue of a role they hold.</summary>
    public string QueueSql(ClaimsPrincipal u)
    {
        var ids = DelegatorsOf(u.UserId()).Append(u.UserId());
        var parts = new List<string> { $"r.CurrentUserId IN ({string.Join(",", ids)})" };
        if (IsIt(u)) parts.Add("r.CurrentRole = 'ItApprover' OR r.Status = 'Order'");
        if (IsFinance(u)) parts.Add("r.CurrentRole = 'Finance'");
        if (IsCustodian(u)) parts.Add($"(r.CurrentRole = 'Custodian' AND {CustodianSql(u, "r.OfficeId")})");
        return $"(r.Status NOT IN {AssetStep.FinalSql} AND ({string.Join(" OR ", parts)}))";
    }

    public IReadOnlyList<long> Ids(string role, long? officeId = null) => Grants
        .Where(g => g.Value.Any(x => x.Role == role && (officeId == null || x.OfficeId == 0 || x.OfficeId == officeId))).Select(g => g.Key).ToList();

    public string RoleKey(ClaimsPrincipal u) => string.Join(",", Of(u).Select(g => g.Role + ":" + g.OfficeId).OrderBy(x => x, StringComparer.Ordinal))
        + "|" + string.Join(",", DelegatorsOf(u.UserId()));
}
