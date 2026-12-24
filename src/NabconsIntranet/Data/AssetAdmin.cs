using System.Globalization;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Data;

/// <summary>Access, settings, physical verification, exit clearance, consumables and the daily job (DD-09 §5, §7, §8).</summary>
public sealed partial class AssetRegister
{
    private static void RequireAdmin(ClaimsPrincipal u) { if (!u.IsAdmin()) throw new WorkflowException("Only the Administrator can do this."); }

    // ================================================================= access grants

    public void Grant(long userId, string? role, long officeId, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        if (userId == u.UserId()) throw new WorkflowException("You cannot grant asset access to yourself; ask another Administrator.");
        if (role == null || !AssetRole.Labels.ContainsKey(role)) throw new WorkflowException("Choose a role.");
        if (role != AssetRole.Custodian) officeId = 0;
        InTx(db, (c, tx) =>
        {
            if (officeId > 0) OfficeName(c, tx, officeId);
            var name = Db.Scalar<string>(c, tx, "SELECT DisplayName FROM Users WHERE Id = @userId AND IsActive = 1", new { userId }) ?? throw new WorkflowException("Choose an active user.");
            if (Db.Exec(c, tx, "INSERT OR IGNORE INTO AssetMembers (UserId, Role, OfficeId, GrantedByName, GrantedAt) VALUES (@userId, @role, @officeId, @by, @now)", new { userId, role, officeId, by = u.DisplayName(), now = Db.Now() }) == 0)
                throw new WorkflowException($"{name} already has this access.");
            Db.Exec(c, tx, "INSERT INTO AssetMemberHistory (UserId, Action, Role, OfficeId, ActorName, At) VALUES (@userId, 'Granted', @role, @officeId, @by, @now)", new { userId, role, officeId, by = u.DisplayName(), now = Db.Now() });
            Notify(c, tx, new long?[] { userId }, u, "Access", $"Asset access granted: {AssetRole.Label(role)}", null, "/Assets", "User", userId);
            return 0;
        });
        access.Invalidate(); Touch(); tracker.TouchUser(userId);
        audit.Log("Asset.AccessGranted", "User", userId, role + (officeId > 0 ? $" for office #{officeId}" : ""));
    }

    public void Revoke(long memberId, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        var m = db.Single<AssetMember>("SELECT * FROM AssetMembers WHERE Id = @memberId", new { memberId }) ?? throw new WorkflowException("This access has already been removed.");
        if (m.UserId == u.UserId()) throw new WorkflowException("You cannot change your own asset access.");
        InTx(db, (c, tx) =>
        {
            Db.Exec(c, tx, "DELETE FROM AssetMembers WHERE Id = @memberId", new { memberId });
            Db.Exec(c, tx, "INSERT INTO AssetMemberHistory (UserId, Action, Role, OfficeId, ActorName, At) VALUES (@UserId, 'Removed', @Role, @OfficeId, @by, @now)", new { m.UserId, m.Role, m.OfficeId, by = u.DisplayName(), now = Db.Now() });
            return 0;
        });
        access.Invalidate(); Touch(); tracker.TouchUser(m.UserId);
        audit.Log("Asset.AccessRemoved", "User", m.UserId, m.Role + (m.OfficeId > 0 ? $" for office #{m.OfficeId}" : ""));
    }

    /// <summary>Chooses the vertical whose members are "the ITC group" (0 = match by the name in the settings).</summary>
    public void SetItcVertical(long verticalId, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        var name = verticalId == 0 ? "(by name)" : db.Scalar<string>("SELECT Name FROM MasterItems WHERE Id = @verticalId AND Type = 'Vertical' AND IsActive = 1", new { verticalId }) ?? throw new WorkflowException("Choose a vertical from the list.");
        if (verticalId == 0) db.Exec("DELETE FROM AssetState WHERE Key = 'ItcVerticalId'");
        else db.Exec("INSERT INTO AssetState (Key, Value) VALUES ('ItcVerticalId', @v) ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value", new { v = verticalId.ToString(CultureInfo.InvariantCulture) });
        audit.Log("Asset.ItcGroupSet", "MasterItems", verticalId, name);
    }

    // ================================================================= settings: types, site codes, approval rules

    public void SaveType(AssetType t, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        t.Name = T("Name", t.Name, 60, true)!; t.TagPrefix = T("Tag prefix", t.TagPrefix, 10)?.ToUpperInvariant();
        if (t.ReplacementYears is < 1 or > 30) throw new WorkflowException("Replacement age must be 1 to 30 years, or blank.");
        if (t.MinStock is < 0 or > 1000) throw new WorkflowException("Minimum stock must be 0 to 1000.");
        if (db.Scalar<long>("SELECT COUNT(*) FROM AssetTypes WHERE Name = @Name COLLATE NOCASE AND Id <> @Id", new { t.Name, t.Id }) > 0) throw new WorkflowException("There is already a type with this name.");
        var v = new { t.Id, t.Name, t.NeedsSerial, t.NeedsImei, t.HasStorage, t.TagPrefix, t.ReplacementYears, t.MinStock, t.IsActive };
        if (t.Id == 0) t.Id = db.Insert("INSERT INTO AssetTypes (Name, NeedsSerial, NeedsImei, HasStorage, TagPrefix, ReplacementYears, MinStock, SortOrder, IsActive) VALUES (@Name, @NeedsSerial, @NeedsImei, @HasStorage, @TagPrefix, @ReplacementYears, @MinStock, 15, 1)", v);
        else if (db.Exec("UPDATE AssetTypes SET Name = @Name, NeedsSerial = @NeedsSerial, NeedsImei = @NeedsImei, HasStorage = @HasStorage, TagPrefix = @TagPrefix, ReplacementYears = @ReplacementYears, MinStock = @MinStock, IsActive = @IsActive WHERE Id = @Id", v) == 0) throw new WorkflowException("Type not found.");
        audit.Log("Asset.TypeSaved", "AssetType", t.Id, $"{t.Name}; serial={t.NeedsSerial}; imei={t.NeedsImei}; storage={t.HasStorage}; replace={t.ReplacementYears}; min={t.MinStock}; active={t.IsActive}");
    }

    /// <summary>The office proposed for each ERP site code. JNK is left open: it can mean Jammu or Srinagar.</summary>
    public static readonly Dictionary<string, string?> ProposedSites = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DEL"] = "New Delhi", ["MUM"] = "Mumbai (Head Office)", ["ODS"] = "Bhubaneswar", ["KER"] = "Thiruvananthapuram", ["PUN"] = "Pune", ["JNK"] = null, ["ASM"] = "Guwahati", ["UTP"] = "Lucknow",
        ["RAJ"] = "Jaipur", ["KAR"] = "Bengaluru", ["TEL"] = "Hyderabad", ["ARN"] = "Itanagar", ["TPR"] = "Agartala", ["PNB"] = "Chandigarh", ["HRN"] = "Chandigarh", ["MDP"] = "Bhopal", ["GOA"] = "Panaji",
        ["UTK"] = "Dehradun", ["CHG"] = "Raipur", ["NGL"] = "Kohima", ["MNP"] = "Imphal", ["HMP"] = "Shimla", ["MIZ"] = "Aizawl", ["WEB"] = "Kolkata", ["LEH"] = "Leh",
    };

    /// <summary>Saved mapping; proposed offices for codes not saved yet (null = the administrator must choose).</summary>
    public List<(string Code, long? OfficeId, bool Saved)> SiteMapping()
    {
        var offices = repo.Offices(); var saved = repo.Sites().ToDictionary(s => s.SiteCode, StringComparer.OrdinalIgnoreCase);
        long? Find(string? n) => n == null ? null : offices.FirstOrDefault(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase) || n.StartsWith(x.Name + " (", StringComparison.OrdinalIgnoreCase))?.Id;
        return ProposedSites.Keys.Union(saved.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(k => saved.TryGetValue(k, out var s) ? (s.SiteCode, (long?)s.OfficeId, true) : (k.ToUpperInvariant(), Find(ProposedSites.GetValueOrDefault(k)), false)).ToList();
    }

    public void SaveSites(IEnumerable<(string code, long officeId)> sites, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        var n = InTx(db, (c, tx) =>
        {
            var k = 0;
            foreach (var (code0, officeId) in sites.Where(s => !string.IsNullOrWhiteSpace(s.code)))
            {
                var code = T("Site code", code0, 10, true)!.ToUpperInvariant();
                if (officeId <= 0) continue;
                OfficeName(c, tx, officeId);
                Db.Exec(c, tx, "INSERT INTO AssetSites (SiteCode, OfficeId, UpdatedByName, UpdatedAt) VALUES (@code, @officeId, @by, @now) ON CONFLICT(SiteCode) DO UPDATE SET OfficeId = excluded.OfficeId, UpdatedByName = excluded.UpdatedByName, UpdatedAt = excluded.UpdatedAt",
                    new { code, officeId, by = u.DisplayName(), now = Db.Now() });
                k++;
            }
            return k;
        });
        audit.Log("Asset.SitesSaved", "AssetSites", null, $"{n} site code(s)");
    }

    /// <summary>Rules are never edited: a change is a new rule and the old one is retired, so every past sanction can be traced to the rule in force.</summary>
    public void AddRule(string? kind, long? typeId, string? min, string? max, long s1, long? s2, bool needsFinance, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        OneOf(kind, AssetKind.RuleLabels.Keys, "Choose what the rule covers.");
        var lo = Paise.Parse(min, "From amount") ?? 0; var hi = Paise.Parse(max, "Up to amount");
        if (hi < lo) throw new WorkflowException("\"Up to\" must not be below \"From\".");
        var approvers = repo.Approvers().Select(a => a.Id).ToHashSet();
        if (!approvers.Contains(s1) || (s2 is > 0 && !approvers.Contains(s2.Value))) throw new WorkflowException("Sanctioning authorities must be active users with the Approver role.");
        if (s2 is not > 0) s2 = null;
        if (s1 == s2) throw new WorkflowException("The two sanctioning authorities must be different people.");
        if (typeId is > 0) TypeOf(typeId.Value); else typeId = null;
        var clash = repo.Rules().FirstOrDefault(r => r.Kind == kind && r.TypeId == typeId && r.MinPaise <= (hi ?? long.MaxValue) && (r.MaxPaise ?? long.MaxValue) >= lo);
        if (clash != null) throw new WorkflowException($"This overlaps the rule {Paise.Format(clash.MinPaise)} to {(clash.MaxPaise == null ? "no limit" : Paise.Format(clash.MaxPaise))}. Retire that rule first, or change the amounts.");
        var id = db.Insert("INSERT INTO AssetRules (Kind, TypeId, MinPaise, MaxPaise, Sanction1UserId, Sanction2UserId, NeedsFinance, CreatedByName, CreatedAt) VALUES (@kind, @typeId, @lo, @hi, @s1, @s2, @needsFinance, @by, @now)",
            new { kind, typeId, lo, hi, s1, s2, needsFinance, by = u.DisplayName(), now = Db.Now() });
        audit.Log("Asset.RuleAdded", "AssetRule", id, $"{kind}; type #{typeId}; {Paise.Plain(lo)}–{Paise.Plain(hi)}; users {s1}/{s2}; finance={needsFinance}");
    }

    public void RetireRule(long id, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        if (db.Exec("UPDATE AssetRules SET IsActive = 0, RetiredByName = @by, RetiredAt = @now WHERE Id = @id AND IsActive = 1", new { by = u.DisplayName(), now = Db.Now(), id }) == 0) throw new WorkflowException("This rule has already been retired.");
        audit.Log("Asset.RuleRetired", "AssetRule", id);
    }

    // ================================================================= physical verification

    /// <summary>Opens a cycle over all assets held by NABCONS, or only those marked To verify or Untraceable.</summary>
    public long OpenCycle(string? title, string? cutOff, bool toVerifyOnly, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        var (t, d) = (T("Title", title, 120, true), Day("Complete by", cutOff, true));
        var id = InTx(db, (c, tx) =>
        {
            if (Db.Scalar<long>(c, tx, "SELECT COUNT(*) FROM AssetVerifications WHERE Status = 'Open'") > 0) throw new WorkflowException("A verification cycle is already open. Close it first.");
            var cid = Db.Insert(c, tx, "INSERT INTO AssetVerifications (Title, CutOff, Status, OpenedByName, OpenedAt) VALUES (@t, @d, 'Open', @by, @now)", new { t, d, by = u.DisplayName(), now = Db.Now() });
            var n = Db.Exec(c, tx, $"""
                INSERT INTO AssetVerificationItems (CycleId, AssetId, OfficeId, ExpectedStatus, ExpectedHolder)
                SELECT @cid, a.Id, a.OfficeId, a.Status, COALESCE(s.FullName, a.HolderText, a.HolderGroup) FROM Assets a LEFT JOIN Staff s ON s.StaffId = a.HolderStaffId
                WHERE a.Status NOT IN {AssetStatus.GoneSql} AND (@only = 0 OR a.Status IN ('ToVerify','Untraceable'))
                """, new { cid, only = toVerifyOnly });
            if (n == 0) throw new WorkflowException("There are no assets to verify.");
            Notify(c, tx, access.Ids(AssetRole.Custodian).Select(x => (long?)x), u, "Verification", $"Physical verification opened: {t}", $"{n} asset(s), to be completed by {fmt.DateDot(d)}", $"/Assets/Cycle/{cid}", "AssetVerification", cid);
            return cid;
        });
        audit.Log("Asset.VerificationOpened", "AssetVerification", id, t);
        return id;
    }

    /// <summary>The holder confirms an asset in their name; the custodian confirms stock, shared and all other assets of the office. A difference needs remarks.</summary>
    public void Respond(IEnumerable<long> itemIds, bool ok, string? remarks, ClaimsPrincipal u)
    {
        var why = T("What is different", remarks, 500, !ok);
        var staff = access.StaffIdOf(u);
        var n = InTx(db, (c, tx) =>
        {
            var k = 0;
            foreach (var id in itemIds.Distinct())
            {
                var it = Db.Query<AssetCycleItem>(c, tx, "SELECT i.* FROM AssetVerificationItems i JOIN AssetVerifications v ON v.Id = i.CycleId WHERE i.Id = @id AND v.Status = 'Open'", new { id }).FirstOrDefault() ?? throw new WorkflowException("This verification is closed.");
                var a = Load(c, tx, it.AssetId);
                if (!(staff != null && a.HolderStaffId == staff) && !access.IsCustodianOf(u, a.OfficeId)) throw new WorkflowException("Only the holder or the custodian of the office can verify this asset.");
                if (it.Result != null && !access.IsCustodianOf(u, a.OfficeId)) throw new WorkflowException("This asset has already been verified.");
                if (ok && a.Status is AssetStatus.ToVerify or AssetStatus.Untraceable) throw new WorkflowException($"Asset {a.Ref} is still \"{AssetStatus.Label(a.Status)}\": open it and record what was found; it is then confirmed automatically.");
                Db.Exec(c, tx, "UPDATE AssetVerificationItems SET Result = @r, Remarks = @why, ByName = @by, At = @now, ResolvedByName = NULL, ResolvedAt = NULL WHERE Id = @id", new { r = ok ? "Confirmed" : "Different", why, by = u.DisplayName(), now = Db.Now(), id });
                k++;
            }
            return k == 0 ? throw new WorkflowException("Tick at least one asset.") : k;
        });
        audit.Log(ok ? "Asset.VerificationConfirmed" : "Asset.VerificationDifference", "AssetVerificationItem", itemIds.First(), $"{n} asset(s)");
    }

    /// <summary>IT Approver marks a difference as settled after correcting the register (or finding it correct).</summary>
    public void ResolveDifference(long itemId, ClaimsPrincipal u)
    {
        if (!access.IsIt(u)) throw new WorkflowException("Only the IT Approver can settle a difference.");
        if (db.Exec("UPDATE AssetVerificationItems SET ResolvedByName = @by, ResolvedAt = @now WHERE Id = @itemId AND Result = 'Different' AND ResolvedAt IS NULL AND (SELECT Status FROM AssetVerifications v WHERE v.Id = CycleId) = 'Open'",
            new { by = u.DisplayName(), now = Db.Now(), itemId }) == 0) throw new WorkflowException("This difference is already settled.");
        audit.Log("Asset.VerificationSettled", "AssetVerificationItem", itemId);
    }

    public void CloseCycle(long id, ClaimsPrincipal u)
    {
        RequireAdmin(u);
        var c0 = repo.Cycle(id) ?? throw new WorkflowException("Not found.");
        if (!c0.IsOpen) throw new WorkflowException("This cycle is already closed.");
        if (c0.Total - c0.Confirmed - c0.Different > 0 || c0.Unresolved > 0) throw new WorkflowException($"{c0.Total - c0.Confirmed - c0.Different} asset(s) are not verified and {c0.Unresolved} difference(s) are not settled yet.");
        db.Exec("UPDATE AssetVerifications SET Status = 'Closed', ClosedByName = @by, ClosedAt = @now WHERE Id = @id AND Status = 'Open'", new { by = u.DisplayName(), now = Db.Now(), id });
        audit.Log("Asset.VerificationClosed", "AssetVerification", id, c0.Title);
    }

    /// <summary>Recording what was found (Verify) also confirms the asset in the open cycle.</summary>
    private static void ConfirmInCycle(SqliteConnection c, SqliteTransaction tx, long assetId, ClaimsPrincipal u, bool found, string? remarks) => Db.Exec(c, tx, """
        UPDATE AssetVerificationItems SET Result = @r, Remarks = @remarks, ByName = @by, At = @now, ResolvedByName = NULL, ResolvedAt = NULL
        WHERE AssetId = @assetId AND Result IS NOT 'Confirmed' AND CycleId IN (SELECT Id FROM AssetVerifications WHERE Status = 'Open')
        """, new { r = found ? "Confirmed" : "Different", remarks = found ? remarks : remarks ?? "Not found", by = u.DisplayName(), now = Db.Now(), assetId });

    // ================================================================= exit clearance

    /// <summary>Opens a clearance for everyone with a leaving date (or whose entry has ended) who still holds assets. Safe to repeat.</summary>
    public int SyncExits()
    {
        var n = InTx(db, (c, tx) =>
        {
            var k = 0;
            foreach (var s in Db.Query<StaffMember>(c, tx, $"""
                SELECT s.* FROM Staff s WHERE s.ActiveTo IS NOT NULL AND s.ActiveTo <> '' AND EXISTS (SELECT 1 FROM Assets a WHERE a.HolderStaffId = s.StaffId AND a.Status NOT IN {AssetStatus.GoneSql})
                AND NOT EXISTS (SELECT 1 FROM AssetExits e WHERE e.StaffId = s.StaffId AND e.Status = 'Open')
                """))
            {
                var id = Db.Insert(c, tx, "INSERT INTO AssetExits (StaffId, StaffName, LeavingOn, Status, OpenedAt) VALUES (@StaffId, @FullName, @ActiveTo, 'Open', @now)", new { s.StaffId, s.FullName, s.ActiveTo, now = Db.Now() });
                var offices = Db.Query<Asset>(c, tx, $"SELECT DISTINCT OfficeId FROM Assets WHERE HolderStaffId = @StaffId AND Status NOT IN {AssetStatus.GoneSql}", new { s.StaffId }).Select(a => a.OfficeId);
                Notify(c, tx, offices.SelectMany(x => access.Ids(AssetRole.Custodian, x)).Select(x => (long?)x).Append(UserOfStaff(c, tx, s.StaffId)), null, "Exit", $"Exit clearance: assets held by {s.FullName}", $"Leaving on {fmt.DateDot(s.ActiveTo)}", "/Assets/Exits", "AssetExit", id);
                k++;
            }
            // the leaving date was moved or removed before clearance was finished
            Db.Exec(c, tx, "UPDATE AssetExits SET LeavingOn = (SELECT ActiveTo FROM Staff s WHERE s.StaffId = AssetExits.StaffId) WHERE Status = 'Open'");
            Db.Exec(c, tx, "UPDATE AssetExits SET Status = 'Cancelled', Remarks = 'Leaving date removed' WHERE Status = 'Open' AND (LeavingOn IS NULL OR LeavingOn = '')");
            return k;
        });
        if (n > 0) Touch();
        return n;
    }

    public void SignOffExit(long id, string? remarks, ClaimsPrincipal u)
    {
        var rem = T("Remarks", remarks, 500);
        var name = InTx(db, (c, tx) =>
        {
            var e = Db.Query<AssetExit>(c, tx, $"SELECT e.*, (SELECT COUNT(*) FROM Assets a WHERE a.HolderStaffId = e.StaffId AND a.Status NOT IN {AssetStatus.GoneSql}) AS Held FROM AssetExits e WHERE e.Id = @id", new { id }).FirstOrDefault() ?? throw new WorkflowException("Clearance not found.");
            if (!access.IsCustodian(u) && !access.IsIt(u)) throw new WorkflowException("Only a custodian or the IT Approver can sign off a clearance.");
            if (e.StaffId == access.StaffIdOf(u)) throw new WorkflowException("Another custodian must sign off your own clearance.");
            if (e.Status != "Open") throw new WorkflowException("This clearance is already finished.");
            if (e.Held > 0) throw new WorkflowException($"{e.StaffName} still holds {e.Held} asset(s). Each must be returned, transferred or settled as lost first.");
            Db.Exec(c, tx, "UPDATE AssetExits SET Status = 'Cleared', SignedOffByName = @by, SignedOffAt = @now, Remarks = @rem WHERE Id = @id", new { by = u.DisplayName(), now = Db.Now(), rem, id });
            return e.StaffName;
        });
        audit.Log("Asset.ExitCleared", "AssetExit", id, name);
    }

    /// <summary>Called after a directory entry is saved: opens a clearance, or asks the custodians whether the assets move with the person.</summary>
    public string? StaffSaved(long staffId, string? oldLocation, string? newLocation, ClaimsPrincipal u)
    {
        if (!o.Enabled) return null;
        var held = repo.HeldBy(staffId);
        if (held.Count == 0) return null;
        SyncExits();
        var s = repo.Staff(staffId)!;
        if (!string.IsNullOrEmpty(s.ActiveTo)) return $"{s.FullName} holds {held.Count} asset(s): an exit clearance is open under Assets → Exit clearance.";
        if (string.Equals(oldLocation ?? "", newLocation ?? "", StringComparison.OrdinalIgnoreCase)) return null;
        InTx(db, (c, tx) =>
        {
            Notify(c, tx, held.SelectMany(a => access.Ids(AssetRole.Custodian, a.OfficeId)).Select(x => (long?)x), u, "Moved", $"{s.FullName} has moved to {newLocation}: do the {held.Count} asset(s) move too?", "If they do, ask the IT Approver to record the new office.", $"/Assets/Employee/{staffId}", "Staff", staffId);
            return 0;
        });
        return $"{s.FullName} holds {held.Count} asset(s); the custodian has been asked whether they move to {newLocation}.";
    }

    // ================================================================= consumables (quantity only)

    public void SaveConsumable(long officeId, string? name, string? unit, long minQty, ClaimsPrincipal u)
    {
        if (!access.IsCustodianOf(u, officeId)) throw new WorkflowException("Only the custodian of the office can do this.");
        InTx(db, (c, tx) =>
        {
            OfficeName(c, tx, officeId);
            Db.Exec(c, tx, "INSERT INTO AssetConsumables (OfficeId, Name, Unit, MinQty) VALUES (@officeId, @n, @un, @minQty) ON CONFLICT(OfficeId, Name) DO UPDATE SET Unit = excluded.Unit, MinQty = excluded.MinQty",
                new { officeId, n = T("Item", name, 80, true), un = T("Unit", unit, 20) ?? "nos", minQty = Math.Clamp(minQty, 0, 100000) });
            return 0;
        });
        audit.Log("Asset.ConsumableSaved", "AssetConsumable", null, $"{name} at office #{officeId}");
    }

    public void ConsumableEntry(long id, long qty, bool issue, string? reference, ClaimsPrincipal u)
    {
        var r = T(issue ? "Issued to" : "Received from / reference", reference, 200, true);
        if (qty is < 1 or > 100000) throw new WorkflowException("Enter a quantity of 1 or more.");
        InTx(db, (c, tx) =>
        {
            var x = Db.Query<AssetConsumable>(c, tx, "SELECT c.*, COALESCE((SELECT SUM(Qty) FROM AssetConsumableEntries e WHERE e.ConsumableId = c.Id), 0) AS Qty FROM AssetConsumables c WHERE c.Id = @id", new { id }).FirstOrDefault() ?? throw new WorkflowException("Item not found.");
            if (!access.IsCustodianOf(u, x.OfficeId)) throw new WorkflowException("Only the custodian of the office can do this.");
            if (issue && qty > x.Qty) throw new WorkflowException($"Only {x.Qty} {x.Unit} of {x.Name} are in stock.");
            Db.Exec(c, tx, "INSERT INTO AssetConsumableEntries (ConsumableId, Qty, Reference, ByName, At) VALUES (@id, @q, @r, @by, @now)", new { id, q = issue ? -qty : qty, r, by = u.DisplayName(), now = Db.Now() });
            return 0;
        });
        audit.Log(issue ? "Asset.ConsumableIssued" : "Asset.ConsumableReceived", "AssetConsumable", id, $"{qty}; {r}");
    }

    // ================================================================= daily job

    public List<string>? RunDailyIfDue()
    {
        if (!o.Enabled || fmt.LocalNow.Hour < o.ReminderHour) return null;
        if (db.Scalar<string>("SELECT Value FROM AssetState WHERE Key = 'LastReminderRun'") == Today) return null;
        var r = Daily(fmt.Today);
        db.Exec("INSERT INTO AssetState (Key, Value) VALUES ('LastReminderRun', @Today) ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value", new { Today });
        return r;
    }

    /// <summary>Exit tasks, reservations that lapse, one digest per officer, reminders to acknowledge and to return, and escalation (DD-09 §7).</summary>
    public List<string> Daily(DateOnly today)
    {
        string D(int add) => today.AddDays(add).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var result = new List<string>();
        void Add(int n, string what) { if (n > 0) result.Add($"{what}: {n}"); }
        Add(SyncExits(), "exit clearances opened");

        // reservations from stock lapse only while waiting for issue approval or hand-over; those of a running purchase are kept
        var lapsed = 0;
        foreach (var id in db.Query<AssetRequest>("""
            SELECT DISTINCT r.Id FROM AssetRequests r JOIN Assets a ON a.RequestId = r.Id AND a.Status = 'Reserved' WHERE r.Status IN ('IssueApproval','Ready') AND r.PurchaseQty = 0 AND a.ReservedUntil < @t
            """, new { t = D(0) }).Select(r => r.Id))
        {
            InTx(db, (c, tx) =>
            {
                var r = LoadReq(c, tx, id);
                if (r.Status is not (AssetStep.IssueApproval or AssetStep.Ready)) return 0;
                ReleaseAll(c, tx, id, null, "Reservation lapsed");
                Step(c, tx, r, "ReservationLapsed", AssetStep.StockCheck, null, $"The reservation was not used within {o.ReservationDays} days.", "system");
                return 1;
            });
            lapsed++;
        }
        Add(lapsed, "reservations lapsed");

        InTx(db, (c, tx) =>
        {
            var warn = Db.Query<AssetRequest>(c, tx, AssetRepository.ReqSelect + " WHERE r.Status IN ('IssueApproval','Ready') AND r.PurchaseQty = 0 AND EXISTS (SELECT 1 FROM Assets a WHERE a.RequestId = r.Id AND a.Status = 'Reserved' AND a.ReservedUntil = @w)", new { w = D(o.ReservationWarnDays) });
            foreach (var r in warn) Notify(c, tx, access.Ids(r.CurrentRole!, r.CurrentRole == AssetRole.Custodian ? r.OfficeId : null).Select(x => (long?)x), null, "Lapse", $"{r.Number}: the reservation lapses in {o.ReservationWarnDays} days", null, $"/Assets/Request/{r.Id}", "AssetRequest", r.Id);
            Add(warn.Count, "reservation warnings");

            // one digest a day for each officer with work waiting since before today
            var per = new Dictionary<long, int>();
            var open = Db.Query<AssetRequest>(c, tx, AssetRepository.ReqSelect + $" WHERE r.Status NOT IN {AssetStep.FinalSql} AND r.StepSince < @start", new { start = repo.DayStartUtc(D(0)) });
            foreach (var r in open)
                foreach (var x in r.CurrentUserId != null ? new[] { r.CurrentUserId.Value } : r.CurrentRole != null ? access.Ids(r.CurrentRole, r.CurrentRole == AssetRole.Custodian ? r.OfficeId : null).ToArray() : Array.Empty<long>())
                    per[x] = per.GetValueOrDefault(x) + 1;
            foreach (var (uid, n) in per) Notify(c, tx, new long?[] { uid }, null, "Digest", $"{n} asset request(s) are waiting for you", null, "/Assets/Requests?view=waiting", "AssetRequest", 0);
            Add(per.Count, "digests");

            var late = open.Where(r => string.CompareOrdinal(r.StepSince, repo.DayStartUtc(D(-o.EscalateDays))) < 0).ToList();
            var esc = 0;
            foreach (var r in late)
            {
                if (Db.Exec(c, tx, "UPDATE AssetRequests SET LastEscalatedOn = @t WHERE Id = @Id AND (LastEscalatedOn IS NULL OR LastEscalatedOn <= @again)", new { t = D(0), again = D(-o.EscalateDays), r.Id }) == 0) continue;
                esc++;
                Notify(c, tx, access.Ids(AssetRole.Viewer).Concat(access.Ids(AssetRole.It)).Select(x => (long?)x), null, "Escalated", $"{r.Number} has waited more than {o.EscalateDays} days: {AssetStep.Label(r.Status)}", $"With {r.With}", $"/Assets/Request/{r.Id}", "AssetRequest", r.Id);
            }
            Add(esc, "escalations");

            var acks = Db.Query<Asset>(c, tx, "SELECT HolderStaffId, COUNT(*) AS Id FROM Assets WHERE Status = 'PendingAck' AND HolderSince < @cut GROUP BY HolderStaffId", new { cut = repo.DayStartUtc(D(-o.AckReminderDays + 1)) });
            foreach (var a in acks) Notify(c, tx, new[] { UserOfStaff(c, tx, a.HolderStaffId) }, null, "Ack", "Please acknowledge the asset(s) you received", null, "/Assets/Mine", "Asset", 0);
            Add(acks.Count, "acknowledgement reminders");

            var due = Db.Query<Asset>(c, tx, $"{AssetRepository.Select}{AssetRepository.From} WHERE a.Status IN ('Issued','Shared') AND a.ReturnDueOn IN (@soon, @yesterday)", new { soon = D(3), yesterday = D(-1) });
            foreach (var a in due) Notify(c, tx, access.Ids(AssetRole.Custodian, a.OfficeId).Select(x => (long?)x).Append(UserOfStaff(c, tx, a.HolderStaffId)), null, "Due", $"Asset {a.Ref} is due back on {fmt.DateDot(a.ReturnDueOn)}", a.HolderShown, $"/Assets/Item/{a.Id}", "Asset", a.Id);
            Add(due.Count, "temporary issues due");
            return 0;
        });
        Touch();
        return result;
    }
}
