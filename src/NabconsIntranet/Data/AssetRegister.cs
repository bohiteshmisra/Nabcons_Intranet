using System.Globalization;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Data;

/// <summary>The Add asset / Edit asset form (DD-09 §4.1). There is deliberately no holder field.</summary>
public sealed class AssetInput
{
    public long TypeId { get; set; }
    public string? Tag { get; set; }
    public string? Make { get; set; }
    public string? Model { get; set; }
    public string? Description { get; set; }
    public string? SerialNo { get; set; }
    public string? Imei1 { get; set; }
    public string? Imei2 { get; set; }
    public string? SimNo { get; set; }
    public string? OwnerOrg { get; set; }
    public long OfficeId { get; set; }
    public string? StoragePlace { get; set; }
    public string? Condition { get; set; }
    public string? Vendor { get; set; }
    public string? PoRef { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? PurchaseDate { get; set; }
    public string? PurchaseValue { get; set; }
    public string? WarrantyEnd { get; set; }
    public string? AmcEnd { get; set; }
    public string? Remarks { get; set; }
    /// <summary>Add several: one unit per line — "serial number, tag" (phones: "IMEI 1, IMEI 2, tag"); the tag is optional.</summary>
    public string? Units { get; set; }
}

public sealed record AssetUnit(int Line, string? Serial, string? Imei1, string? Imei2, string? Tag) { public List<string> Errors { get; } = new(); }

/// <summary>Several problems found together (batch add): shown as a list, nothing is saved.</summary>
public sealed class AssetErrorsException(List<string> errors) : Exception(string.Join(" ", errors)) { public List<string> Errors { get; } = errors; }

/// <summary>
/// Every change to an asset and its custody (DD-09 §3). Each action is one BEGIN IMMEDIATE transaction; the asset row is changed only
/// through <see cref="Change"/>, which checks and bumps RowVersion and writes the movement, so the row always equals its latest movement.
/// Requests and approvals are in AssetRequests.cs, the other half of this class.
/// </summary>
public sealed partial class AssetRegister(Db db, AssetAccess access, AssetRepository repo, AssetOptions o, AuditService audit,
    INotificationService notifications, ChangeTracker tracker, FileStore files, Fmt fmt)
{
    private const string Changed = "This was changed by someone else. Please reload the page and try again.";
    private const string NotFound = "Asset not found.";
    private static readonly NotificationActor SystemActor = new(0, "NABCONS Intranet");
    private string Today => fmt.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ================================================================= helpers
    private static string? T(string label, string? v, int max, bool required = false) => ComplianceText.Clean(label, v, max, required);
    private static string? Day(string label, string? v, bool required = false) => ComplianceWorkflow.ParseDate(label, v, required);
    /// <summary>Serial numbers compared without regard to case, spaces or punctuation.</summary>
    public static string? SerialKey(string? s) { var k = new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant(); return k.Length == 0 ? null : k; }

    private static T InTx<T>(Db db, Func<SqliteConnection, SqliteTransaction, T> f)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        try { var r = f(c, tx); tx.Commit(); return r; }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.Message.Contains("UNIQUE", StringComparison.Ordinal))
        {
            throw new WorkflowException(ex.Message.Contains("AssetRequestAssets", StringComparison.Ordinal) ? "This asset has just been taken by another request. Choose another."
                : "The asset tag, serial number or IMEI is already in the register.");
        }
    }

    private static Asset Load(SqliteConnection c, SqliteTransaction tx, long id) =>
        Db.Query<Asset>(c, tx, AssetRepository.Select + AssetRepository.From + " WHERE a.Id = @id", new { id }).FirstOrDefault() ?? throw new WorkflowException(NotFound);

    private Asset LoadVisible(SqliteConnection c, SqliteTransaction tx, long id, ClaimsPrincipal u, long? rv)
    {
        var a = Load(c, tx, id);
        if (!access.CanSee(a, u)) throw new WorkflowException(NotFound);
        if (rv != null && a.RowVersion != rv) throw new WorkflowException(Changed);
        return a;
    }

    /// <summary>The only place where status, condition, office or holder change. Writes one movement with the values before and after.</summary>
    private Asset Change(SqliteConnection c, SqliteTransaction tx, Asset a, string action, ClaimsPrincipal? u, Action<Asset> set, string? remarks = null, long? requestId = null)
    {
        var (st, cond, off, staff, holder) = (a.Status, a.Condition, a.OfficeId, a.HolderStaffId, a.HolderShown);
        set(a);
        var now = Db.Now();
        if (a.HolderStaffId != staff) { a.HolderName = null; a.HolderSince = a.HolderStaffId == null && a.HolderText == null ? null : now; }
        if (a.Status == AssetStatus.InStock && st != AssetStatus.InStock) a.StockSince = now;
        if (a.HolderStaffId is long s) a.HolderName = Db.Scalar<string>(c, tx, "SELECT FullName FROM Staff WHERE StaffId = @s", new { s });
        else a.HolderName = null;
        var n = Db.Exec(c, tx, """
            UPDATE Assets SET Status = @Status, Condition = @Condition, OfficeId = @OfficeId, HolderStaffId = @HolderStaffId, HolderText = @HolderText, HolderGroup = @HolderGroup,
                   HolderSince = @HolderSince, ReturnDueOn = @ReturnDueOn, RequestId = @RequestId, ReservedUntil = @ReservedUntil, TransitToOfficeId = @TransitToOfficeId,
                   ReturnRequestedAt = @ReturnRequestedAt, StockSince = @StockSince, StoragePlace = @StoragePlace, RowVersion = RowVersion + 1, UpdatedAt = @now
            WHERE Id = @Id AND RowVersion = @RowVersion
            """, new
        {
            a.Status, a.Condition, a.OfficeId, a.HolderStaffId, a.HolderText, a.HolderGroup, a.HolderSince, a.ReturnDueOn, a.RequestId, a.ReservedUntil,
            a.TransitToOfficeId, a.ReturnRequestedAt, a.StockSince, a.StoragePlace, now, a.Id, a.RowVersion,
        });
        if (n == 0) throw new WorkflowException(Changed);
        a.RowVersion++;
        Movement(c, tx, a, action, u, st, cond, off, staff, holder, remarks, requestId, now);
        return a;
    }

    private static void Movement(SqliteConnection c, SqliteTransaction tx, Asset a, string action, ClaimsPrincipal? u, string? st, string? cond, long? off, long? staff, string? holder, string? remarks, long? requestId, string now) =>
        Db.Exec(c, tx, """
            INSERT INTO AssetMovements (AssetId, At, ActorUserId, ActorName, Action, FromStatus, ToStatus, FromCondition, ToCondition, FromOfficeId, ToOfficeId, FromStaffId, ToStaffId, FromHolder, ToHolder, RequestId, Remarks)
            VALUES (@Id, @now, @uid, @name, @action, @st, @Status, @cond, @Condition, @off, @OfficeId, @staff, @HolderStaffId, @holder, @HolderShown, @requestId, @remarks)
            """, new { a.Id, now, uid = u?.UserId(), name = u?.DisplayName() ?? "system", action, st, a.Status, cond, a.Condition, off, a.OfficeId, staff, a.HolderStaffId, holder, a.HolderShown, requestId, remarks });

    private static void ClearHolder(Asset a) { a.HolderStaffId = null; a.HolderText = null; a.HolderGroup = null; a.ReturnDueOn = null; a.ReturnRequestedAt = null; }

    private string OfficeName(SqliteConnection c, SqliteTransaction tx, long id) =>
        Db.Scalar<string>(c, tx, "SELECT Name FROM MasterItems WHERE Id = @id AND Type = 'Location' AND IsActive = 1", new { id }) ?? throw new WorkflowException("Choose an office from the list.");
    private AssetType TypeOf(long id, bool activeOnly = true) => repo.Types(activeOnly).FirstOrDefault(t => t.Id == id) ?? throw new WorkflowException("Choose an asset type from the list.");
    private StaffMember CurrentStaff(long? id) => (id is > 0 ? repo.CurrentStaff().FirstOrDefault(s => s.StaffId == id) : null) ?? throw new WorkflowException("Choose an employee from the staff directory.");
    private static long? UserOfStaff(SqliteConnection c, SqliteTransaction tx, long? staffId) =>
        staffId == null ? null : Db.Scalar<long?>(c, tx, "SELECT Id FROM Users WHERE StaffId = @staffId AND IsActive = 1 ORDER BY Id LIMIT 1", new { staffId });

    private static string OneOf(string? v, IEnumerable<string> allowed, string message) => v != null && allowed.Contains(v) ? v : throw new WorkflowException(message);

    private void Notify(SqliteConnection c, SqliteTransaction tx, IEnumerable<long?> to, ClaimsPrincipal? u, string type, string title, string? text, string link, string entity, long id)
    {
        var ids = to.Where(x => x > 0).Select(x => x!.Value).Distinct().ToList();
        if (ids.Count > 0) notifications.Notify(c, tx, ids, u == null ? SystemActor : NotificationActor.From(u), new NotificationMessage("Asset." + type, title, text, link, entity, id));
    }

    private void Touch() => tracker.Touch(ChangeTracker.AssetQueue);
    private void Audit(string action, Asset a, string? detail = null) => audit.Log("Asset." + action, "Asset", a.Id, a.Ref + (detail == null ? "" : "; " + detail));

    private long? InvoiceId(SqliteConnection c, SqliteTransaction tx, string? number)
    {
        if (string.IsNullOrWhiteSpace(number)) return null;
        return Db.Scalar<long?>(c, tx, "SELECT Id FROM InwardItems WHERE Number = @n AND ItemType = 'Invoice'", new { n = number.Trim() })
            ?? throw new WorkflowException("No inward invoice has that number. Leave it blank if the invoice is not inwarded yet.");
    }

    // ================================================================= add to stock (ITC group)

    /// <summary>Splits "Add several" into units and checks them against each other and the register. A single unit comes from the form fields.</summary>
    public List<AssetUnit> ParseUnits(AssetInput i, AssetType t)
    {
        var units = new List<AssetUnit>();
        if (string.IsNullOrWhiteSpace(i.Units))
            units.Add(new AssetUnit(1, T("Serial number", i.SerialNo, 60), T("IMEI 1", i.Imei1, 20), T("IMEI 2", i.Imei2, 20), T("Asset tag", i.Tag, 40)));
        else
        {
            var lines = i.Units.Replace("\r", "").Split('\n');
            for (var n = 0; n < lines.Length; n++)
            {
                if (string.IsNullOrWhiteSpace(lines[n])) continue;
                var p = lines[n].Split(',', '\t').Select(x => x.Trim()).Select(x => x.Length == 0 ? null : x).ToList();
                string? At(int k) => k < p.Count ? p[k] : null;
                var unit = t.NeedsImei ? new AssetUnit(n + 1, null, At(0), At(1), At(2)) : new AssetUnit(n + 1, At(0), null, null, At(1));
                if (p.Count > (t.NeedsImei ? 3 : 2)) unit.Errors.Add("too many values on the line");
                if (new[] { unit.Serial, unit.Tag }.Any(x => x?.Length > 60)) unit.Errors.Add("a value is longer than 60 characters");
                units.Add(unit);
            }
            if (units.Count > 200) throw new WorkflowException("At most 200 assets can be added at a time.");
        }
        if (units.Count == 0) throw new WorkflowException("Enter at least one serial number.");
        var single = string.IsNullOrWhiteSpace(i.Units);
        foreach (var x in units)
        {
            if (t.NeedsSerial && SerialKey(x.Serial) == null) x.Errors.Add("serial number is required");
            if (t.NeedsImei && x.Imei1 == null) x.Errors.Add("IMEI 1 is required");
            foreach (var im in new[] { x.Imei1, x.Imei2 }.Where(v => v != null)) if (im!.Length != 15 || !im.All(char.IsAsciiDigit)) x.Errors.Add($"IMEI {im} must have 15 digits");
            foreach (var (what, value) in new[] { ("tag", x.Tag), ("serial number", x.Serial), ("IMEI", x.Imei1) })
            {
                if (value == null) continue;
                var key = what == "serial number" ? SerialKey(value) : value;
                if (!single && units.Any(y => y.Line < x.Line && string.Equals(what == "tag" ? y.Tag : what == "IMEI" ? y.Imei1 : SerialKey(y.Serial), key, StringComparison.OrdinalIgnoreCase)))
                    x.Errors.Add($"{what} {value} is repeated in this list");
                var col = what == "tag" ? "Tag" : what == "IMEI" ? "Imei1" : "SerialKey";
                var hit = db.Single<Asset>($"SELECT Id, Tag, TempRef, Status FROM Assets WHERE {col} = @key OR (@imei = 1 AND Imei2 = @key)", new { key, imei = what == "IMEI" });
                if (hit != null) x.Errors.Add($"{what} {value} is already in the register as {hit.Ref} ({AssetStatus.Label(hit.Status)})");
            }
        }
        return units;
    }

    private sealed class Clean
    {
        public string? Make, Model, Description, SimNo, StoragePlace, Vendor, PoRef, PurchaseDate, WarrantyEnd, AmcEnd, Remarks;
        public string OwnerOrg = "NABCONS";
        public long? PurchasePaise;
    }

    private Clean Validate(AssetInput i)
    {
        var r = new Clean
        {
            Make = T("Make", i.Make, 80, true), Model = T("Model", i.Model, 120, true), Description = T("Description", i.Description, 300), SimNo = T("SIM / mobile number", i.SimNo, 20),
            StoragePlace = T("Storage place", i.StoragePlace, 120), Vendor = T("Vendor", i.Vendor, 200), PoRef = T("PO / GeM reference", i.PoRef, 100),
            PurchaseDate = Day("Purchase date", i.PurchaseDate), WarrantyEnd = Day("Warranty end", i.WarrantyEnd), AmcEnd = Day("AMC end", i.AmcEnd),
            Remarks = T("Remarks", i.Remarks, 1000), PurchasePaise = Paise.Parse(i.PurchaseValue, "Purchase value"), OwnerOrg = T("Owner organisation", i.OwnerOrg, 80) ?? "NABCONS",
        };
        if (r.PurchaseDate != null && string.CompareOrdinal(r.PurchaseDate, Today) > 0) throw new WorkflowException("The purchase date cannot be in the future.");
        return r;
    }

    /// <summary>
    /// Adds one or several assets straight to stock, assigned to nobody (DD-09 §4.1). All units are saved or none. The assets are in
    /// the in-stock report at once; they are free to issue only when their condition is Working.
    /// </summary>
    public List<long> AddToStock(AssetInput i, ClaimsPrincipal u)
    {
        if (!access.CanAdd(u)) throw new WorkflowException("Only the Information Technology Group (ITC), IT Approvers and Asset Custodians can add assets.");
        if (!access.CanAddAt(u, i.OfficeId)) throw new WorkflowException("You can add assets only for your own office(s).");
        var t = TypeOf(i.TypeId);
        var f = Validate(i);
        if (f.StoragePlace == null) throw new WorkflowException("Storage place is required (where the asset is kept).");
        var cond = OneOf(i.Condition, AssetCondition.Labels.Keys, "Choose the condition.");
        var units = ParseUnits(i, t);
        var bad = units.Where(x => x.Errors.Count > 0).Select(x => (units.Count > 1 ? $"Line {x.Line}: " : "") + string.Join("; ", x.Errors) + ".").ToList();
        if (bad.Count > 0) throw new AssetErrorsException(bad);
        var ids = InTx(db, (c, tx) =>
        {
            OfficeName(c, tx, i.OfficeId);
            var inv = InvoiceId(c, tx, i.InvoiceNumber);
            return units.Select(x => InsertAsset(c, tx, new Asset
            {
                Tag = x.Tag, TypeId = t.Id, Make = f.Make, Model = f.Model, Description = f.Description, SerialNo = x.Serial, Imei1 = x.Imei1, Imei2 = x.Imei2, SimNo = f.SimNo, OwnerOrg = f.OwnerOrg,
                OfficeId = i.OfficeId, StoragePlace = f.StoragePlace, Vendor = f.Vendor, PoRef = f.PoRef, InvoiceItemId = inv, PurchaseDate = f.PurchaseDate, PurchasePaise = f.PurchasePaise,
                WarrantyEnd = f.WarrantyEnd, AmcEnd = f.AmcEnd, Remarks = f.Remarks, Status = AssetStatus.InStock, Condition = cond, Source = "Added",
            }, u, "Added to stock", null, null)).ToList();
        });
        Touch();
        audit.Log("Asset.AddedToStock", "Asset", ids[0], $"{ids.Count} × {t.Name} {f.Make} {f.Model}; office #{i.OfficeId}; not assigned");
        return ids;
    }

    /// <summary>Inserts the row, gives it a temporary reference when no tag is allotted, and writes the opening movement.</summary>
    private static long InsertAsset(SqliteConnection c, SqliteTransaction tx, Asset a, ClaimsPrincipal u, string action, string? remarks, long? requestId)
    {
        var now = Db.Now();
        a.Tag = string.IsNullOrWhiteSpace(a.Tag) ? null : a.Tag.Trim().ToUpperInvariant();
        a.SerialKey ??= SerialKey(a.SerialNo);
        a.AddedByUserId = u.UserId(); a.AddedByName = u.DisplayName(); a.AddedAt = now; a.UpdatedAt = now;
        a.StockSince = a.Status == AssetStatus.InStock ? now : null;
        a.HolderSince = a.HolderText != null || a.HolderStaffId != null ? now : null;
        a.Id = Db.Insert(c, tx, """
            INSERT INTO Assets (Tag, TypeId, Make, Model, Description, SerialNo, SerialKey, Imei1, Imei2, SimNo, OwnerOrg, OfficeId, StoragePlace, Vendor, PoRef, InvoiceItemId, PurchaseDate, PurchasePaise,
                                NetPaise, NetAsOn, WarrantyEnd, AmcEnd, Status, Condition, HolderStaffId, HolderText, HolderGroup, HolderSince, RequestId, StockSince, Remarks, SiteCode, SourceRef, ReviewNeeded,
                                Source, AddedByUserId, AddedByName, AddedAt, UpdatedAt)
            VALUES (@Tag, @TypeId, @Make, @Model, @Description, @SerialNo, @SerialKey, @Imei1, @Imei2, @SimNo, @OwnerOrg, @OfficeId, @StoragePlace, @Vendor, @PoRef, @InvoiceItemId, @PurchaseDate, @PurchasePaise,
                    @NetPaise, @NetAsOn, @WarrantyEnd, @AmcEnd, @Status, @Condition, @HolderStaffId, @HolderText, @HolderGroup, @HolderSince, @RequestId, @StockSince, @Remarks, @SiteCode, @SourceRef, @ReviewNeeded,
                    @Source, @AddedByUserId, @AddedByName, @AddedAt, @UpdatedAt)
            """, new
        {
            a.Tag, a.TypeId, a.Make, a.Model, a.Description, a.SerialNo, a.SerialKey, a.Imei1, a.Imei2, a.SimNo, a.OwnerOrg, a.OfficeId, a.StoragePlace, a.Vendor, a.PoRef, a.InvoiceItemId, a.PurchaseDate,
            a.PurchasePaise, a.NetPaise, a.NetAsOn, a.WarrantyEnd, a.AmcEnd, a.Status, a.Condition, a.HolderStaffId, a.HolderText, a.HolderGroup, a.HolderSince, a.RequestId, a.StockSince, a.Remarks, a.SiteCode,
            a.SourceRef, a.ReviewNeeded, a.Source, a.AddedByUserId, a.AddedByName, a.AddedAt, a.UpdatedAt,
        });
        a.TempRef = $"TMP-{a.Id:D5}";
        Db.Exec(c, tx, "UPDATE Assets SET TempRef = @TempRef WHERE Id = @Id", new { a.TempRef, a.Id });
        Movement(c, tx, a, action, u, null, null, null, null, null, remarks, requestId, now);
        return a.Id;
    }

    /// <summary>An ITC member may correct or cancel what they added until its first movement; after that the IT Approver.</summary>
    public bool CanEdit(Asset a, ClaimsPrincipal u) => !AssetStatus.Gone(a.Status) && (access.IsIt(u) || (access.IsItc(u) && OwnUntouched(a, u)));
    private bool OwnUntouched(Asset a, ClaimsPrincipal u) => a.AddedByUserId == u.UserId() && a.Source == "Added" && a.Status == AssetStatus.InStock && a.OpenRequest == 0
        && db.Scalar<long>("SELECT COUNT(*) FROM AssetMovements WHERE AssetId = @Id AND Action NOT IN ('Added to stock','Corrected')", new { a.Id }) == 0;

    public void Edit(long id, AssetInput i, long rv, ClaimsPrincipal u)
    {
        var f = Validate(i);
        var t = TypeOf(i.TypeId, false);
        var a = InTx(db, (c, tx) =>
        {
            var x = LoadVisible(c, tx, id, u, rv);
            if (!CanEdit(x, u)) throw new WorkflowException("Only the IT Approver can correct this asset now.");
            var tag = T("Asset tag", i.Tag, 40)?.ToUpperInvariant();
            if (tag == null && x.Tag != null) throw new WorkflowException("An allotted asset tag cannot be removed.");
            var serial = T("Serial number", i.SerialNo, 60);
            var (im1, im2) = (T("IMEI 1", i.Imei1, 20), T("IMEI 2", i.Imei2, 20));
            foreach (var im in new[] { im1, im2 }.Where(v => v != null)) if (im!.Length != 15 || !im.All(char.IsAsciiDigit)) throw new WorkflowException("An IMEI has 15 digits.");
            var changes = new List<string>();
            void D(string what, string? was, string? now2) { if ((was ?? "") != (now2 ?? "")) changes.Add($"{what}: {was ?? "—"} → {now2 ?? "—"}"); }
            D("tag", x.Tag, tag); D("type", x.TypeName, t.Name); D("make", x.Make, f.Make); D("model", x.Model, f.Model); D("serial", x.SerialNo, serial); D("IMEI", x.Imei1, im1); D("owner", x.OwnerOrg, f.OwnerOrg);
            D("purchase value", Paise.Plain(x.PurchasePaise), Paise.Plain(f.PurchasePaise)); D("purchase date", x.PurchaseDate, f.PurchaseDate); D("storage place", x.StoragePlace, f.StoragePlace);
            Db.Exec(c, tx, """
                UPDATE Assets SET Tag = @tag, TypeId = @TypeId, Make = @Make, Model = @Model, Description = @Description, SerialNo = @serial, SerialKey = @key, Imei1 = @im1, Imei2 = @im2, SimNo = @SimNo, OwnerOrg = @OwnerOrg,
                       Vendor = @Vendor, PoRef = @PoRef, InvoiceItemId = @inv, PurchaseDate = @PurchaseDate, PurchasePaise = @PurchasePaise, WarrantyEnd = @WarrantyEnd, AmcEnd = @AmcEnd, Remarks = @Remarks WHERE Id = @id
                """, new { tag, TypeId = t.Id, f.Make, f.Model, f.Description, serial, key = SerialKey(serial), im1, im2, f.SimNo, f.OwnerOrg, f.Vendor, f.PoRef, inv = InvoiceId(c, tx, i.InvoiceNumber),
                f.PurchaseDate, f.PurchasePaise, f.WarrantyEnd, f.AmcEnd, f.Remarks, id });
            return Change(c, tx, x, "Corrected", u, y => y.StoragePlace = f.StoragePlace, changes.Count == 0 ? "Other details" : string.Join("; ", changes) is { Length: > 900 } l ? l[..900] : string.Join("; ", changes));
        });
        Audit("Corrected", a);
    }

    public void Cancel(long id, string? reason, long rv, ClaimsPrincipal u)
    {
        var why = T("Reason", reason, 500, true);
        var a = InTx(db, (c, tx) =>
        {
            var x = LoadVisible(c, tx, id, u, rv);
            if (!CanEdit(x, u)) throw new WorkflowException("Only the IT Approver can cancel this entry now.");
            if (x.Status is not (AssetStatus.InStock or AssetStatus.OutOfService or AssetStatus.ToVerify) || x.OpenRequest > 0) throw new WorkflowException("Only an asset in stock, out of service or to be verified, with no open request, can be cancelled.");
            var y = Change(c, tx, x, "Entry cancelled", u, z => { z.Status = AssetStatus.Cancelled; ClearHolder(z); }, why);
            // the tag, serial number and IMEI become free again for the correct entry; the cancelled row keeps them as text
            Db.Exec(c, tx, "UPDATE Assets SET Remarks = TRIM(COALESCE(Remarks, '') || ' [Cancelled entry; tag ' || COALESCE(Tag, '-') || ', IMEI ' || COALESCE(Imei1, '-') || ']'), Tag = NULL, SerialKey = NULL, Imei1 = NULL WHERE Id = @id", new { id });
            return y;
        });
        Touch(); Audit("Cancelled", a, why);
    }

    // ================================================================= custody (custodian of the office)

    private Asset Custody(long id, long rv, ClaimsPrincipal u, string auditAction, Func<SqliteConnection, SqliteTransaction, Asset, Asset> f, Func<Asset, long>? office = null)
    {
        var a = InTx(db, (c, tx) =>
        {
            var x = LoadVisible(c, tx, id, u, rv);
            if (!access.IsCustodianOf(u, (office ?? (y => y.OfficeId))(x))) throw new WorkflowException("Only the Asset Custodian of the office can do this.");
            return f(c, tx, x);
        });
        Touch(); Audit(auditAction, a, AssetStatus.Label(a.Status));
        return a;
    }

    private static void NoOpenRequest(Asset a) { if (a.OpenRequest > 0) throw new WorkflowException("This asset is on an open request; finish or withdraw that first."); }

    /// <summary>Records the condition of an asset in the store after looking at it. Only Working assets go back to "free to issue".</summary>
    public void Inspect(long id, string? condition, string? place, bool outOfService, string? remarks, long rv, ClaimsPrincipal u) => Custody(id, rv, u, "Inspected", (c, tx, a) =>
    {
        if (a.Status is not (AssetStatus.InStock or AssetStatus.OutOfService)) throw new WorkflowException("Only assets in the store are inspected here.");
        var cond = OneOf(condition, AssetCondition.Labels.Keys, "Choose the condition.");
        if (cond == AssetCondition.Working && outOfService) throw new WorkflowException("A working asset cannot be out of service.");
        return Change(c, tx, a, "Inspected", u, x => { x.Condition = cond; x.Status = outOfService ? AssetStatus.OutOfService : AssetStatus.InStock; x.StoragePlace = T("Storage place", place, 120) ?? x.StoragePlace; }, T("Remarks", remarks, 500));
    });

    /// <summary>Holder says "I want to return this": it goes to the custodian's queue; custody changes only on receipt.</summary>
    public void StartReturn(long id, string? remarks, long rv, ClaimsPrincipal u)
    {
        var a = InTx(db, (c, tx) =>
        {
            var x = LoadVisible(c, tx, id, u, rv);
            if (x.HolderStaffId == null || x.HolderStaffId != access.StaffIdOf(u)) throw new WorkflowException("Only the holder can start a return.");
            if (x.Status is not (AssetStatus.Issued or AssetStatus.Shared)) throw new WorkflowException("This asset is not issued to you.");
            NoOpenRequest(x);
            Notify(c, tx, access.Ids(AssetRole.Custodian, x.OfficeId).Select(i => (long?)i), u, "Return", $"Asset {x.Ref}: return started by {u.DisplayName()}", x.Title, $"/Assets/Item/{x.Id}", "Asset", x.Id);
            return Change(c, tx, x, "Return started", u, y => y.ReturnRequestedAt = Db.Now(), T("Remarks", remarks, 500));
        });
        Touch(); Audit("ReturnStarted", a);
    }

    public Asset ReceiveReturn(long id, string? condition, string? place, string? remarks, long rv, ClaimsPrincipal u) => Custody(id, rv, u, "Returned", (c, tx, a) =>
    {
        if (a.Status is not (AssetStatus.Issued or AssetStatus.Shared)) throw new WorkflowException("Only an issued or shared asset can be received back.");
        NoOpenRequest(a);
        if (a.HolderStaffId is long hs && hs == access.StaffIdOf(u)) throw new WorkflowException("Another custodian must receive an asset that you hold yourself.");
        var cond = OneOf(condition, new[] { AssetCondition.Working, AssetCondition.NeedsRepair, AssetCondition.NotWorking }, "Record the condition of the returned asset.");
        var holder = UserOfStaff(c, tx, a.HolderStaffId);
        var r = Change(c, tx, a, "Returned to store", u, x =>
        {
            ClearHolder(x); x.Condition = cond; x.StoragePlace = T("Storage place", place, 120) ?? x.StoragePlace;
            x.Status = cond == AssetCondition.Working ? AssetStatus.InStock : AssetStatus.OutOfService;
        }, T("Remarks", remarks, 500));
        Notify(c, tx, new[] { holder }, u, "Returned", $"Asset {a.Ref}: return received", a.Title, "/Assets/Mine", "Asset", a.Id);
        CloseOldReturns(c, tx, a.Id, u);
        return r;
    });

    public void Dispatch(long id, long toOfficeId, string? remarks, long rv, ClaimsPrincipal u) => Custody(id, rv, u, "Dispatched", (c, tx, a) =>
    {
        if (a.Status is not (AssetStatus.InStock or AssetStatus.OutOfService)) throw new WorkflowException("Only an asset in the store can be sent to another office.");
        NoOpenRequest(a);
        var name = OfficeName(c, tx, toOfficeId);
        if (toOfficeId == a.OfficeId) throw new WorkflowException("Choose a different office.");
        Notify(c, tx, access.Ids(AssetRole.Custodian, toOfficeId).Select(i => (long?)i), u, "Transit", $"Asset {a.Ref} is on its way to {name}", a.Title, $"/Assets/Item/{a.Id}", "Asset", a.Id);
        return Change(c, tx, a, "Sent to " + name, u, x => { x.Status = AssetStatus.InTransit; x.TransitToOfficeId = toOfficeId; }, T("Remarks", remarks, 500));
    });

    public void ReceiveTransit(long id, bool arrived, string? condition, string? place, string? remarks, long rv, ClaimsPrincipal u) => Custody(id, rv, u, arrived ? "TransitReceived" : "TransitDifference", (c, tx, a) =>
    {
        if (a.Status != AssetStatus.InTransit || a.TransitToOfficeId is not long to) throw new WorkflowException("This asset is not in transit.");
        var why = T("Remarks", remarks, 500, !arrived);
        if (!arrived)
        {
            Notify(c, tx, access.Ids(AssetRole.Custodian, a.OfficeId).Concat(access.Ids(AssetRole.It)).Select(i => (long?)i), u, "Difference", $"Asset {a.Ref}: difference reported on receipt", why, $"/Assets/Item/{a.Id}", "Asset", a.Id);
            return Change(c, tx, a, "Difference reported on receipt", u, x => { x.Status = AssetStatus.ToVerify; x.TransitToOfficeId = null; }, why);
        }
        var cond = OneOf(condition, new[] { AssetCondition.Working, AssetCondition.NeedsRepair, AssetCondition.NotWorking }, "Record the condition on receipt.");
        return Change(c, tx, a, "Received at office", u, x =>
        {
            x.OfficeId = to; x.TransitToOfficeId = null; x.Condition = cond; x.StoragePlace = T("Storage place", place, 120);
            x.Status = cond == AssetCondition.Working ? AssetStatus.InStock : AssetStatus.OutOfService;
        }, why);
    }, a => a.TransitToOfficeId ?? 0);

    /// <summary>
    /// Records what was found for an asset marked To verify or Untraceable: with an employee, in shared use (named responsible person), in the store, or untraceable.
    /// This regularises existing custody; it is not a way to issue: the custodian can use it only for those two statuses, the IT Approver to correct others.
    /// </summary>
    public void Verify(long id, string? found, long? staffId, string? group, string? condition, string? place, long? officeId, string? remarks, long rv, ClaimsPrincipal u)
    {
        var a = InTx(db, (c, tx) =>
        {
            var x = LoadVisible(c, tx, id, u, rv);
            var it = access.IsIt(u);
            if (!it && !(access.IsCustodianOf(u, x.OfficeId) && x.Status is AssetStatus.ToVerify or AssetStatus.Untraceable)) throw new WorkflowException("Only the custodian (assets to verify) or the IT Approver (corrections) can do this.");
            if (AssetStatus.Gone(x.Status) || x.Status is AssetStatus.InTransit or AssetStatus.Reserved or AssetStatus.PendingAck or AssetStatus.UnderRepair) throw new WorkflowException("This asset is in another process; complete that first.");
            NoOpenRequest(x);
            // an asset in the store reaches a person only through an approved request
            if (x.Status is (AssetStatus.InStock or AssetStatus.OutOfService) && found is ("employee" or "shared")) throw new WorkflowException("This asset is in the store. Raise a request to issue it.");
            var why = T("Remarks", remarks, 500, x.Status is not (AssetStatus.ToVerify or AssetStatus.Untraceable));
            var cond = OneOf(condition, AssetCondition.Labels.Keys, "Choose the condition.");
            var office = officeId is > 0 ? officeId.Value : x.OfficeId;
            OfficeName(c, tx, office);
            if (!it && !access.IsCustodianOf(u, office)) throw new WorkflowException("You can record an asset only at your own office(s); the IT Approver can move it to another office.");
            var staff = found is "employee" or "shared" ? CurrentStaff(staffId) : null;
            if (staff != null && staff.StaffId == access.StaffIdOf(u)) throw new WorkflowException("Another custodian or the IT Approver must record an asset that you hold yourself.");
            var grp = T("Team or use", group, 100, found == "shared");
            Notify(c, tx, new[] { UserOfStaff(c, tx, staff?.StaffId) }, u, "Recorded", $"Asset {x.Ref} is recorded in your name", x.Title, "/Assets/Mine", "Asset", x.Id);
            ConfirmInCycle(c, tx, id, u, found != "missing", why);
            return Change(c, tx, x, "Verified", u, y =>
            {
                ClearHolder(y); y.OfficeId = office; y.Condition = cond; y.StoragePlace = T("Storage place", place, 120) ?? y.StoragePlace;
                switch (found)
                {
                    case "employee": y.Status = AssetStatus.Issued; y.HolderStaffId = staff!.StaffId; break;
                    case "shared": y.Status = AssetStatus.Shared; y.HolderStaffId = staff!.StaffId; y.HolderGroup = grp; break;
                    case "store": y.Status = cond is AssetCondition.NotWorking or AssetCondition.NeedsRepair ? AssetStatus.OutOfService : AssetStatus.InStock; break;
                    case "missing": y.Status = AssetStatus.Untraceable; break;
                    default: throw new WorkflowException("Choose what was found.");
                }
            }, why);
        });
        Touch(); Audit("Verified", a, AssetStatus.Label(a.Status));
    }

    public void ClearReview(long id, long rv, ClaimsPrincipal u)
    {
        var a = InTx(db, (c, tx) =>
        {
            var x = LoadVisible(c, tx, id, u, rv);
            if (!access.IsIt(u) && !access.IsCustodianOf(u, x.OfficeId)) throw new WorkflowException("Only the custodian or the IT Approver can clear review points.");
            Db.Exec(c, tx, "UPDATE Assets SET ReviewClearedByName = @n, ReviewClearedAt = @now, RowVersion = RowVersion + 1 WHERE Id = @id", new { n = u.DisplayName(), now = Db.Now(), id });
            return x;
        });
        Audit("ReviewCleared", a, a.ReviewNeeded);
    }

    // ================================================================= holder names → staff directory

    public static string NormName(string? s)
    {
        var t = System.Text.RegularExpressions.Regex.Replace((s ?? "").ToLowerInvariant(), @"\b(shri|smt|mr|mrs|ms|dr|kum)\b\.?", " ");
        return new string(t.Where(char.IsLetter).ToArray());
    }

    public sealed record HolderMatch(string Name, string Offices, long Assets, List<StaffMember> Exact, List<StaffMember> Close);

    /// <summary>Suggestions only: names are never linked without a person confirming them.</summary>
    public List<HolderMatch> HolderMatches()
    {
        var staff = repo.CurrentStaff().Select(s => (s, n: NormName(s.FullName))).ToList();
        return repo.HoldersToMatch().Select(h =>
        {
            var n = NormName(h.Name);
            var exact = staff.Where(x => x.n == n && n.Length > 0).Select(x => x.s).ToList();
            var close = exact.Count > 0 || n.Length < 4 ? new() : staff.Where(x => Distance(x.n, n) <= (n.Length > 10 ? 2 : 1) || (n.Length >= 5 && x.n.StartsWith(n, StringComparison.Ordinal))).Select(x => x.s).Take(5).ToList();
            return new HolderMatch(h.Name!, h.Name2 ?? "", h.N, exact, close);
        }).ToList();
    }

    private static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 2) return 99;
        var p = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var d = new int[b.Length + 1]; d[0] = i;
            for (var j = 1; j <= b.Length; j++) d[j] = Math.Min(Math.Min(d[j - 1], p[j]) + 1, p[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            p = d;
        }
        return p[b.Length];
    }

    public int ConfirmHolders(IEnumerable<(string name, long staffId)> pairs, ClaimsPrincipal u)
    {
        if (!u.IsAdmin() && !access.IsIt(u)) throw new WorkflowException("Only the Administrator or an IT Approver can match holders.");
        var n = InTx(db, (c, tx) =>
        {
            var k = 0;
            foreach (var (name, staffId) in pairs)
            {
                var s = CurrentStaff(staffId);
                foreach (var a in Db.Query<Asset>(c, tx, AssetRepository.Select + AssetRepository.From + $" WHERE a.HolderStaffId IS NULL AND a.HolderText = @name COLLATE NOCASE AND a.Status NOT IN {AssetStatus.GoneSql}", new { name }))
                {
                    Change(c, tx, a, "Holder matched to directory", u, x => { x.HolderStaffId = s.StaffId; x.HolderText = null; }, $"\"{name}\" = {s.FullName} ({s.EmployeeCode})");
                    k++;
                }
            }
            return k;
        });
        Touch();
        audit.Log("Asset.HoldersMatched", "Asset", null, $"{n} asset(s)");
        return n;
    }
}
