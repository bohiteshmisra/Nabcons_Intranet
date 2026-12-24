using System.Security.Claims;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Data;

public sealed class AssetFilter
{
    public string? Q { get; set; }
    public string? Status { get; set; }
    public string? Condition { get; set; }
    public long? OfficeId { get; set; }
    public long? TypeId { get; set; }
    public string? Vertical { get; set; }
    public string? Free { get; set; }
    public string? AddedBy { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    /// <summary>review = has open review points; notag = tag pending; unmatched = holder name not matched to the directory; left = held by someone who has left.</summary>
    public string? Flag { get; set; }
    public long? StaffId { get; set; }
    public int Page { get; set; } = 1;
}

/// <summary>Read-only queries of the asset module (DD-09 §6). Lists take the caller's visibility from <see cref="AssetAccess"/>.</summary>
public sealed class AssetRepository(Db db, AssetAccess access, Fmt fmt)
{
    public const int PageSize = 50, MaxExport = 20000;

    private const string OpenReq = "(SELECT COUNT(*) FROM AssetRequestAssets l WHERE l.AssetId = a.Id AND l.IsActive = 1)";
    internal const string Select = $"""
        SELECT a.*, t.Name AS TypeName, COALESCE(m.Name, '?') AS OfficeName, s.FullName AS HolderName, s.EmployeeCode AS HolderCode, s.Vertical AS HolderVertical,
               r.Number AS RequestNumber, {OpenReq} AS OpenRequest
        """;
    internal const string From = """
         FROM Assets a JOIN AssetTypes t ON t.Id = a.TypeId LEFT JOIN MasterItems m ON m.Id = a.OfficeId
              LEFT JOIN Staff s ON s.StaffId = a.HolderStaffId LEFT JOIN AssetRequests r ON r.Id = a.RequestId
        """;
    /// <summary>The SQL form of <see cref="Asset.Free"/>.</summary>
    internal const string FreeSql = $"(a.Status = 'InStock' AND a.Condition = 'Working' AND {OpenReq} = 0)";

    private string Today => fmt.Today.ToString("yyyy-MM-dd");

    public Asset? Get(long id) => db.Single<Asset>(Select + From + " WHERE a.Id = @id", new { id });
    public Asset? Find(string? reference) => string.IsNullOrWhiteSpace(reference) ? null
        : db.Single<Asset>(Select + From + " WHERE a.Tag = @x COLLATE NOCASE OR a.TempRef = @x OR a.SerialKey = @k", new { x = reference.Trim(), k = AssetRegister.SerialKey(reference) });

    private (string where, Dictionary<string, object?> args) Where(AssetFilter f, string visible)
    {
        var w = new List<string> { visible };
        var a = new Dictionary<string, object?> { ["today"] = Today };
        void Add(string sql, string k, object? v) { w.Add(sql); a[k] = v; }
        if (!string.IsNullOrWhiteSpace(f.Q))
            Add(@"(a.Tag LIKE @q ESCAPE '\' OR a.TempRef LIKE @q ESCAPE '\' OR a.SerialNo LIKE @q ESCAPE '\' OR a.Imei1 LIKE @q ESCAPE '\' OR a.Imei2 LIKE @q ESCAPE '\' OR a.Description LIKE @q ESCAPE '\'
                 OR a.Make LIKE @q ESCAPE '\' OR a.Model LIKE @q ESCAPE '\' OR a.HolderText LIKE @q ESCAPE '\' OR a.HolderGroup LIKE @q ESCAPE '\' OR s.FullName LIKE @q ESCAPE '\' OR s.EmployeeCode LIKE @q ESCAPE '\')", "q", SearchText.Like(f.Q));
        if (f.Status == "active") w.Add($"a.Status NOT IN {AssetStatus.GoneSql}");
        else if (!string.IsNullOrEmpty(f.Status)) Add("a.Status = @status", "status", f.Status);
        if (!string.IsNullOrEmpty(f.Condition)) Add("a.Condition = @condition", "condition", f.Condition);
        if (f.OfficeId is long o) Add("a.OfficeId = @office", "office", o);
        if (f.TypeId is long t) Add("a.TypeId = @type", "type", t);
        if (!string.IsNullOrEmpty(f.Vertical)) Add("s.Vertical = @vertical", "vertical", f.Vertical);
        if (f.StaffId is long st) Add("a.HolderStaffId = @staff", "staff", st);
        if (f.Free == "yes") w.Add(FreeSql); else if (f.Free == "no") w.Add("NOT " + FreeSql);
        if (!string.IsNullOrWhiteSpace(f.AddedBy)) Add("a.AddedByName = @addedBy", "addedBy", f.AddedBy);
        if (!string.IsNullOrEmpty(f.From)) Add("a.AddedAt >= @from", "from", DayStartUtc(f.From));
        if (!string.IsNullOrEmpty(f.To)) Add("a.AddedAt < @to", "to", DayStartUtc(f.To, 1));
        switch (f.Flag)
        {
            case "review": w.Add("a.ReviewNeeded IS NOT NULL AND a.ReviewClearedAt IS NULL"); break;
            case "notag": w.Add($"a.Tag IS NULL AND a.Status NOT IN {AssetStatus.GoneSql}"); break;
            case "unmatched": w.Add("a.HolderStaffId IS NULL AND a.HolderText IS NOT NULL"); break;
            case "left": w.Add("s.ActiveTo IS NOT NULL AND s.ActiveTo <> '' AND s.ActiveTo < @today"); break;
        }
        return (" WHERE " + string.Join(" AND ", w), a);
    }

    /// <summary>The UTC instant at which an office (IST) day starts.</summary>
    public string DayStartUtc(string day, int addDays = 0) =>
        DateTime.SpecifyKind(DateOnly.ParseExact(day, "yyyy-MM-dd").AddDays(addDays).ToDateTime(TimeOnly.MinValue).AddMinutes(-fmt.OffsetMinutes), DateTimeKind.Utc).ToString("o");

    public Paged<Asset> Register(ClaimsPrincipal u, AssetFilter f) => Page(f, access.RegisterSql(u), "a.Tag IS NULL, a.Tag, a.Id");
    public List<Asset> RegisterRows(ClaimsPrincipal u, AssetFilter f, string order = "a.Tag IS NULL, a.Tag, a.Id") => Rows(f, access.RegisterSql(u), order);

    /// <summary>In-stock report: every asset with status In stock, whatever its source. The ITC group and asset roles see all offices they may see.</summary>
    private string StockVisible(ClaimsPrincipal u) => access.IsItc(u) ? "1 = 1" : access.RegisterSql(u);
    public Paged<Asset> Stock(ClaimsPrincipal u, AssetFilter f) { f.Status = AssetStatus.InStock; return Page(f, StockVisible(u), "a.StockSince DESC, a.Id DESC"); }
    public List<Asset> StockRows(ClaimsPrincipal u, AssetFilter f) { f.Status = AssetStatus.InStock; return Rows(f, StockVisible(u), "m.Name, t.Name, a.Id"); }

    private Paged<Asset> Page(AssetFilter f, string visible, string order)
    {
        var (w, a) = Where(f, visible);
        a["take"] = PageSize; a["skip"] = (Math.Max(1, f.Page) - 1) * PageSize;
        return new Paged<Asset>
        {
            Total = db.Scalar<long>("SELECT COUNT(*)" + From + w, a), Items = db.Query<Asset>($"{Select}{From}{w} ORDER BY {order} LIMIT @take OFFSET @skip", a),
            Page = Math.Max(1, f.Page), PageSize = PageSize,
        };
    }

    private List<Asset> Rows(AssetFilter f, string visible, string order)
    {
        var (w, a) = Where(f, visible);
        return db.Query<Asset>($"{Select}{From}{w} ORDER BY {order} LIMIT {MaxExport}", a);
    }

    /// <summary>Office × type totals: N free, N2 in stock but not free, N3 reserved (kept apart from the in-stock count).</summary>
    public List<NameCount> StockTotals(ClaimsPrincipal u, AssetFilter f)
    {
        var g = new AssetFilter { Q = f.Q, OfficeId = f.OfficeId, TypeId = f.TypeId, Condition = f.Condition, AddedBy = f.AddedBy, From = f.From, To = f.To };
        var (w, a) = Where(g, StockVisible(u));
        return db.Query<NameCount>($"""
            SELECT COALESCE(m.Name, '?') AS Name, t.Name AS Name2, SUM({FreeSql}) AS N, SUM(a.Status = 'InStock' AND NOT {FreeSql}) AS N2, SUM(a.Status = 'Reserved') AS N3
            {From}{w} AND a.Status IN ('InStock','Reserved') GROUP BY m.Name, t.Name ORDER BY m.Name, t.Name
            """, a);
    }

    public List<string> AddedByNames() => db.Strings("SELECT DISTINCT AddedByName FROM Assets WHERE Status = 'InStock' ORDER BY AddedByName");

    /// <summary>Free assets per office for one type: a count only, shown to anyone raising a request.</summary>
    public List<NameCount> FreeByOffice(long typeId) => db.Query<NameCount>(
        $"SELECT m.Name, COUNT(*) AS N {From} WHERE a.TypeId = @typeId AND {FreeSql} GROUP BY m.Name ORDER BY m.Name", new { typeId });
    public List<Asset> FreeAt(long typeId, long officeId) => db.Query<Asset>(
        Select + From + $" WHERE a.TypeId = @typeId AND a.OfficeId = @officeId AND {FreeSql} ORDER BY a.StockSince LIMIT 200", new { typeId, officeId });

    public List<Asset> HeldBy(long staffId) => db.Query<Asset>(
        Select + From + $" WHERE a.HolderStaffId = @staffId AND a.Status NOT IN {AssetStatus.GoneSql} ORDER BY t.SortOrder, a.Id", new { staffId });
    public List<Asset> OfRequest(long requestId) => db.Query<Asset>(
        Select + From + " WHERE a.Id IN (SELECT AssetId FROM AssetRequestAssets WHERE RequestId = @requestId) ORDER BY a.Id", new { requestId });
    public List<Asset> ReturnsWaiting(ClaimsPrincipal u) => db.Query<Asset>(
        Select + From + $" WHERE a.ReturnRequestedAt IS NOT NULL AND {access.CustodianSql(u, "a.OfficeId")} ORDER BY a.ReturnRequestedAt LIMIT 100");
    public List<Asset> TransitTo(ClaimsPrincipal u) => db.Query<Asset>(
        Select + From + $" WHERE a.Status = 'InTransit' AND {access.CustodianSql(u, "a.TransitToOfficeId")} ORDER BY a.UpdatedAt LIMIT 100");
    /// <summary>Assets that can go into a disposal request: in the user's offices, not issued, no open request.</summary>
    public List<Asset> Disposable(ClaimsPrincipal u, long? officeId) => db.Query<Asset>(
        Select + From + $" WHERE {access.CustodianSql(u, "a.OfficeId")} AND (@officeId IS NULL OR a.OfficeId = @officeId) AND a.Status IN ('DisposalRequested','OutOfService','InStock','ToVerify') AND {OpenReq} = 0 " +
        "ORDER BY a.Status <> 'DisposalRequested', a.Status, a.Id LIMIT 500", new { officeId });

    public List<AssetMovement> Movements(long assetId) => db.Query<AssetMovement>("""
        SELECT v.*, f.Name AS FromOffice, o.Name AS ToOffice, r.Number AS RequestNumber FROM AssetMovements v LEFT JOIN MasterItems f ON f.Id = v.FromOfficeId
        LEFT JOIN MasterItems o ON o.Id = v.ToOfficeId LEFT JOIN AssetRequests r ON r.Id = v.RequestId WHERE v.AssetId = @assetId ORDER BY v.Id DESC
        """, new { assetId });
    public List<AssetMovement> MovementsBetween(ClaimsPrincipal u, string from, string to) => db.Query<AssetMovement>($"""
        SELECT v.*, f.Name AS FromOffice, o.Name AS ToOffice, r.Number AS RequestNumber, COALESCE(a.Tag, a.TempRef) AS AssetRef FROM AssetMovements v JOIN Assets a ON a.Id = v.AssetId
        LEFT JOIN MasterItems f ON f.Id = v.FromOfficeId LEFT JOIN MasterItems o ON o.Id = v.ToOfficeId LEFT JOIN AssetRequests r ON r.Id = v.RequestId
        WHERE v.At >= @a AND v.At < @b AND {access.RegisterSql(u)} ORDER BY v.Id LIMIT {MaxExport}
        """, new { a = DayStartUtc(from), b = DayStartUtc(to, 1) });

    // ------------------------------------------------------------------ requests
    internal const string ReqSelect = """
        SELECT r.*, t.Name AS TypeName, COALESCE(m.Name, '?') AS OfficeName, cu.DisplayName AS CurrentUserName, ru.DisplayName AS RecommenderName,
               s1.DisplayName AS Sanction1Name, s2.DisplayName AS Sanction2Name, i.Number AS InvoiceNumber
        FROM AssetRequests r LEFT JOIN AssetTypes t ON t.Id = r.TypeId LEFT JOIN MasterItems m ON m.Id = r.OfficeId LEFT JOIN Users cu ON cu.Id = r.CurrentUserId
             LEFT JOIN Users ru ON ru.Id = r.RecommenderUserId LEFT JOIN Users s1 ON s1.Id = r.Sanction1UserId LEFT JOIN Users s2 ON s2.Id = r.Sanction2UserId
             LEFT JOIN InwardItems i ON i.Id = r.InvoiceItemId
        """;
    public AssetRequest? Request(long id) => db.Single<AssetRequest>(ReqSelect + " WHERE r.Id = @id", new { id });
    public List<AssetRequest> RequestsWaiting(ClaimsPrincipal u, int take = 200) => db.Query<AssetRequest>(ReqSelect + $" WHERE {access.QueueSql(u)} ORDER BY r.StepSince LIMIT {take}");
    public List<AssetRequest> RequestsMine(ClaimsPrincipal u) => db.Query<AssetRequest>(ReqSelect +
        " WHERE r.RaisedByUserId = @uid OR r.BeneficiaryStaffId = (SELECT StaffId FROM Users WHERE Id = @uid) ORDER BY r.Id DESC LIMIT 200", new { uid = u.UserId() });
    public bool SeesAllRequests(ClaimsPrincipal u) => access.SeesRegister(u);
    public List<AssetRequest> RequestsAll(ClaimsPrincipal u, string? status, string? kind, int take = 500)
    {
        var vis = access.RegisterSql(u, "r.OfficeId");
        var st = status == "open" || string.IsNullOrEmpty(status) ? $"r.Status NOT IN {AssetStep.FinalSql}" : status == "all" ? "1 = 1" : "r.Status = @status";
        return db.Query<AssetRequest>(ReqSelect + $" WHERE {vis} AND {st}" + (string.IsNullOrEmpty(kind) ? "" : " AND r.Kind = @kind") + $" ORDER BY r.Id DESC LIMIT {take}", new { status, kind });
    }
    public List<AssetRequestAction> Actions(long requestId) => db.Query<AssetRequestAction>("SELECT * FROM AssetRequestActions WHERE RequestId = @requestId ORDER BY Id", new { requestId });
    public List<AssetRequestLink> Links(long requestId) => db.Query<AssetRequestLink>("SELECT * FROM AssetRequestAssets WHERE RequestId = @requestId ORDER BY Id", new { requestId });
    public List<AssetFile> Files(long requestId) => db.Query<AssetFile>("SELECT * FROM AssetRequestFiles WHERE RequestId = @requestId ORDER BY Id", new { requestId });
    public AssetFile? FileOf(long id) => db.Single<AssetFile>("SELECT * FROM AssetRequestFiles WHERE Id = @id", new { id });

    /// <summary>Units still to be found: the quantity less those acknowledged or already handed over.</summary>
    public long Outstanding(AssetRequest r) => Math.Max(0, r.Quantity - db.Scalar<long>("""
        SELECT COUNT(*) FROM AssetRequestAssets l JOIN Assets a ON a.Id = l.AssetId WHERE l.RequestId = @Id AND (l.Done = 1 OR (l.IsActive = 1 AND a.Status = 'PendingAck'))
        """, new { r.Id }));

    public bool CanSee(AssetRequest r, ClaimsPrincipal u)
    {
        if (access.SeesAll(u) || access.IsCustodianOf(u, r.OfficeId)) return true;
        var ids = access.DelegatorsOf(u.UserId()).Append(u.UserId()).ToHashSet();
        if (new[] { r.RaisedByUserId, r.RecommenderUserId ?? 0, r.CurrentUserId ?? 0 }.Any(ids.Contains)) return true;
        if (r.BeneficiaryStaffId is long b && b == access.StaffIdOf(u)) return true;
        return db.Scalar<long>("SELECT COUNT(*) FROM AssetRequestActions WHERE RequestId = @Id AND ActorUserId = @uid", new { r.Id, uid = u.UserId() }) > 0;
    }

    // ------------------------------------------------------------------ masters
    public List<AssetType> Types(bool activeOnly = true) => db.Query<AssetType>("SELECT * FROM AssetTypes" + (activeOnly ? " WHERE IsActive = 1" : "") + " ORDER BY SortOrder, Name");
    public List<AssetSite> Sites() => db.Query<AssetSite>("SELECT s.*, m.Name AS OfficeName FROM AssetSites s LEFT JOIN MasterItems m ON m.Id = s.OfficeId ORDER BY s.SiteCode");
    public List<OfficeOption> Offices(bool activeOnly = true) => db.Query<OfficeOption>(
        "SELECT Id, Name, Code, IsActive FROM MasterItems WHERE Type = 'Location'" + (activeOnly ? " AND IsActive = 1" : "") + " ORDER BY SortOrder, Name");
    public List<PersonOption> Approvers() => db.Query<PersonOption>("SELECT Id, DisplayName, Username FROM Users WHERE IsActive = 1 AND (',' || Roles || ',') LIKE '%,Approver,%' ORDER BY DisplayName");
    public List<PersonOption> ActiveUsers() => db.Query<PersonOption>("SELECT Id, DisplayName, Username FROM Users WHERE IsActive = 1 ORDER BY DisplayName");
    /// <summary>Current staff for the "employee" lists: name, code and office.</summary>
    public List<StaffMember> CurrentStaff() => db.Query<StaffMember>("SELECT * FROM Staff WHERE ActiveTo IS NULL OR ActiveTo = '' OR ActiveTo >= @today ORDER BY FullName", new { today = Today });
    public StaffMember? Staff(long id) => db.Single<StaffMember>("SELECT * FROM Staff WHERE StaffId = @id", new { id });
    public OfficeOption? OfficeOf(StaffMember? s) => s?.Location == null ? null : Offices().FirstOrDefault(o => o.Name.Equals(s.Location, StringComparison.OrdinalIgnoreCase));
    public List<AssetRule> Rules(bool activeOnly = true) => db.Query<AssetRule>("""
        SELECT x.*, t.Name AS TypeName, a.DisplayName AS Sanction1Name, b.DisplayName AS Sanction2Name FROM AssetRules x LEFT JOIN AssetTypes t ON t.Id = x.TypeId
        LEFT JOIN Users a ON a.Id = x.Sanction1UserId LEFT JOIN Users b ON b.Id = x.Sanction2UserId
        """ + (activeOnly ? " WHERE x.IsActive = 1" : "") + " ORDER BY x.IsActive DESC, x.Kind, x.TypeId, x.MinPaise");
    public List<AssetMember> Members() => db.Query<AssetMember>("""
        SELECT m.*, u.DisplayName, u.Username, u.IsActive, CASE WHEN m.OfficeId = 0 THEN CASE WHEN m.Role = 'Custodian' THEN 'All offices' ELSE '' END ELSE o.Name END AS OfficeName
        FROM AssetMembers m JOIN Users u ON u.Id = m.UserId LEFT JOIN MasterItems o ON o.Id = m.OfficeId ORDER BY m.Role, o.Name, u.DisplayName
        """);
    public List<AssetMemberChange> MemberHistory() => db.Query<AssetMemberChange>("""
        SELECT h.*, u.DisplayName, o.Name AS OfficeName FROM AssetMemberHistory h JOIN Users u ON u.Id = h.UserId LEFT JOIN MasterItems o ON o.Id = h.OfficeId ORDER BY h.Id DESC LIMIT 100
        """);
    public List<string> OfficesWithoutCustodian() => access.Ids(AssetRole.Custodian, 0).Count > 0 ? new()   // someone covers all offices
         : db.Strings("""
        SELECT DISTINCT m.Name FROM Assets a JOIN MasterItems m ON m.Id = a.OfficeId WHERE a.Status NOT IN ('Disposed','Lost','Cancelled')
        AND NOT EXISTS (SELECT 1 FROM AssetMembers x JOIN Users u ON u.Id = x.UserId AND u.IsActive = 1 WHERE x.Role = 'Custodian' AND x.OfficeId = a.OfficeId) ORDER BY m.Name
        """);
    public List<AssetDelegation> Delegations(long userId) => db.Query<AssetDelegation>("""
        SELECT d.*, u.DisplayName AS DelegateName FROM AssetDelegations d JOIN Users u ON u.Id = d.DelegateUserId WHERE d.UserId = @userId AND d.CancelledAt IS NULL AND d.ToDate >= @today ORDER BY d.FromDate
        """, new { userId, today = Today });

    // ------------------------------------------------------------------ dashboard
    public List<NameCount> ByStatus(ClaimsPrincipal u) => db.Query<NameCount>($"SELECT a.Status AS Name, COUNT(*) AS N FROM Assets a WHERE {access.RegisterSql(u)} GROUP BY a.Status ORDER BY N DESC");
    public List<NameCount> ByType(ClaimsPrincipal u) => db.Query<NameCount>(
        $"SELECT t.Name, COUNT(*) AS N, SUM({FreeSql}) AS N2, SUM(a.Status = 'ToVerify') AS N3 {From} WHERE {access.RegisterSql(u)} AND a.Status NOT IN {AssetStatus.GoneSql} GROUP BY t.Name ORDER BY N DESC");
    public List<NameCount> ByOffice(ClaimsPrincipal u) => db.Query<NameCount>(
        $"SELECT m.Name, COUNT(*) AS N, SUM({FreeSql}) AS N2, SUM(a.Status = 'ToVerify') AS N3 {From} WHERE {access.RegisterSql(u)} AND a.Status NOT IN {AssetStatus.GoneSql} GROUP BY m.Name ORDER BY N DESC");
    public List<NameCount> ByVertical(ClaimsPrincipal u) => db.Query<NameCount>(
        $"SELECT COALESCE(s.Vertical, '(no vertical)') AS Name, COUNT(*) AS N {From} WHERE {access.RegisterSql(u)} AND a.HolderStaffId IS NOT NULL AND a.Status NOT IN {AssetStatus.GoneSql} GROUP BY s.Vertical ORDER BY N DESC");
    public List<NameCount> RequestsByStep(ClaimsPrincipal u) => db.Query<NameCount>(
        $"SELECT r.Status AS Name, COUNT(*) AS N, SUM(r.StepSince < @old) AS N2 FROM AssetRequests r WHERE {access.RegisterSql(u, "r.OfficeId")} AND r.Status NOT IN {AssetStep.FinalSql} GROUP BY r.Status ORDER BY N DESC",
        new { old = DayStartUtc(Today, -access.Options.EscalateDays) });
    private long Count(ClaimsPrincipal u, string where) => db.Scalar<long>($"SELECT COUNT(*){From} WHERE {access.RegisterSql(u)} AND a.Status NOT IN {AssetStatus.GoneSql} AND {where}",
        new { today = Today, soon = fmt.Today.AddDays(access.Options.ExpirySoonDays).ToString("yyyy-MM-dd") });
    public long OverdueReturns(ClaimsPrincipal u) => Count(u, "a.HolderStaffId IS NOT NULL AND a.ReturnDueOn < @today");
    public long HeldByLeavers(ClaimsPrincipal u) => Count(u, "s.ActiveTo IS NOT NULL AND s.ActiveTo <> '' AND s.ActiveTo < @today");
    public long ExpiringCover(ClaimsPrincipal u) => Count(u, "((a.WarrantyEnd BETWEEN @today AND @soon) OR (a.AmcEnd BETWEEN @today AND @soon))");
    public long PastReplacement(ClaimsPrincipal u) => Count(u, "t.ReplacementYears IS NOT NULL AND a.PurchaseDate IS NOT NULL AND date(a.PurchaseDate, '+' || t.ReplacementYears || ' years') <= @today");
    public long Unmatched() => db.Scalar<long>($"SELECT COUNT(*) FROM Assets WHERE HolderStaffId IS NULL AND HolderText IS NOT NULL AND Status NOT IN {AssetStatus.GoneSql}");
    /// <summary>Offices that stock a type below its minimum (only offices that hold that type at all): N free, N2 minimum.</summary>
    public List<NameCount> LowStock(ClaimsPrincipal u) => db.Query<NameCount>($"""
        SELECT m.Name, t.Name AS Name2, SUM({FreeSql}) AS N, t.MinStock AS N2 {From} WHERE {access.RegisterSql(u)} AND t.MinStock > 0 AND a.Status NOT IN {AssetStatus.GoneSql}
        GROUP BY m.Name, t.Id HAVING SUM({FreeSql}) < t.MinStock ORDER BY m.Name
        """);

    // ------------------------------------------------------------------ holders to match, exits, verification, consumables
    public List<NameCount> HoldersToMatch() => db.Query<NameCount>($"""
        SELECT a.HolderText AS Name, GROUP_CONCAT(DISTINCT m.Name) AS Name2, COUNT(*) AS N FROM Assets a LEFT JOIN MasterItems m ON m.Id = a.OfficeId
        WHERE a.HolderStaffId IS NULL AND a.HolderText IS NOT NULL AND a.Status NOT IN {AssetStatus.GoneSql} GROUP BY a.HolderText COLLATE NOCASE ORDER BY a.HolderText COLLATE NOCASE
        """);
    public List<AssetExit> Exits() => db.Query<AssetExit>($"""
        SELECT e.*, (SELECT COUNT(*) FROM Assets a WHERE a.HolderStaffId = e.StaffId AND a.Status NOT IN {AssetStatus.GoneSql}) AS Held FROM AssetExits e ORDER BY e.Status = 'Open' DESC, e.Id DESC LIMIT 200
        """);
    private const string CycleSelect = """
        SELECT c.*, COUNT(i.Id) AS Total, COALESCE(SUM(i.Result = 'Confirmed'), 0) AS Confirmed, COALESCE(SUM(i.Result = 'Different'), 0) AS Different,
               COALESCE(SUM(i.Result = 'Different' AND i.ResolvedAt IS NULL), 0) AS Unresolved FROM AssetVerifications c LEFT JOIN AssetVerificationItems i ON i.CycleId = c.Id
        """;
    public List<AssetCycle> Cycles() => db.Query<AssetCycle>(CycleSelect + " GROUP BY c.Id ORDER BY c.Id DESC");
    public AssetCycle? Cycle(long id) => db.Single<AssetCycle>(CycleSelect + " WHERE c.Id = @id GROUP BY c.Id", new { id });
    private const string CycleItemSelect = """
        SELECT i.*, COALESCE(a.Tag, a.TempRef) AS AssetRef, COALESCE(NULLIF(TRIM(COALESCE(a.Make,'') || ' ' || COALESCE(a.Model,'')), ''), a.Description, t.Name) AS AssetTitle, a.SerialNo, m.Name AS OfficeName, c.Title AS CycleTitle
        FROM AssetVerificationItems i JOIN AssetVerifications c ON c.Id = i.CycleId JOIN Assets a ON a.Id = i.AssetId JOIN AssetTypes t ON t.Id = a.TypeId LEFT JOIN MasterItems m ON m.Id = i.OfficeId
        """;
    public List<AssetCycleItem> CycleItems(ClaimsPrincipal u, long cycleId, string? show, long? officeId, int take = 500) => db.Query<AssetCycleItem>(CycleItemSelect +
        $" WHERE i.CycleId = @cycleId AND {access.RegisterSql(u, "i.OfficeId")}" + (officeId != null ? " AND i.OfficeId = @officeId" : "") +
        (show switch { "pending" => " AND i.Result IS NULL", "different" => " AND i.Result = 'Different'", "confirmed" => " AND i.Result = 'Confirmed'", _ => "" }) +
        $" ORDER BY m.Name, a.Tag LIMIT {take}", new { cycleId, officeId });
    /// <summary>Open verification lines for assets this person holds.</summary>
    public List<AssetCycleItem> CycleItemsHeld(long staffId) => db.Query<AssetCycleItem>(CycleItemSelect +
        " WHERE c.Status = 'Open' AND i.Result IS NULL AND a.HolderStaffId = @staffId ORDER BY i.Id", new { staffId });
    public List<AssetConsumable> Consumables(ClaimsPrincipal u) => db.Query<AssetConsumable>($"""
        SELECT c.*, m.Name AS OfficeName, COALESCE((SELECT SUM(e.Qty) FROM AssetConsumableEntries e WHERE e.ConsumableId = c.Id), 0) AS Qty
        FROM AssetConsumables c LEFT JOIN MasterItems m ON m.Id = c.OfficeId WHERE {access.RegisterSql(u, "c.OfficeId")} ORDER BY m.Name, c.Name
        """);

    // ------------------------------------------------------------------ My Desk
    public (long Approvals, long Acks, long Custody) DeskCounts(ClaimsPrincipal u)
    {
        if (!access.Options.Enabled) return (0, 0, 0);
        var cust = access.IsCustodian(u);
        // requests waiting for an acknowledgement by this user are counted under "to acknowledge", not under approvals
        var a = db.Scalar<long>($"SELECT COUNT(*) FROM AssetRequests r WHERE {access.QueueSql(u)} AND NOT (r.Status = 'Ack' AND r.CurrentUserId = @uid)", new { uid = u.UserId() });
        var k = db.Scalar<long>("SELECT COUNT(*) FROM Assets WHERE Status = 'PendingAck' AND HolderStaffId = (SELECT StaffId FROM Users WHERE Id = @uid)", new { uid = u.UserId() });
        var q = !cust ? 0 : db.Scalar<long>($"SELECT (SELECT COUNT(*) FROM Assets a WHERE a.ReturnRequestedAt IS NOT NULL AND {access.CustodianSql(u, "a.OfficeId")}) + (SELECT COUNT(*) FROM Assets a WHERE a.Status = 'InTransit' AND {access.CustodianSql(u, "a.TransitToOfficeId")})");
        return (a, k, q);
    }
}
