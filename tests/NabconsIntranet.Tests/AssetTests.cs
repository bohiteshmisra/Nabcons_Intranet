using System.Net;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using NabconsIntranet.Data;
using NabconsIntranet.Infrastructure;

namespace NabconsIntranet.Tests;

/// <summary>Asset management (release 1.8.0), test plan of DD-09 §10. Demo roles: itc = ITC group, publisher = custodian (all offices), ithead = IT Approver, cs = Finance, coo = Viewer.</summary>
public class AssetTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();
    private AssetRegister W => _app.Get<AssetRegister>();
    private AssetRepository R => _app.Get<AssetRepository>();
    private AssetAccess X => _app.Get<AssetAccess>();
    private Db Db => _app.Get<Db>();
    private ClaimsPrincipal P(string u) => _app.Principal(u);
    private long Uid(string u) => _app.User(u).Id;
    private string D(int days) => _app.Get<Fmt>().Today.AddDays(days).ToString("yyyy-MM-dd");
    private long Type(string n) => R.Types(false).First(t => t.Name == n).Id;
    private long Office(string n) => R.Offices().First(o => o.Name == n).Id;
    private long Ho => Office("Mumbai (Head Office)");
    private long Staff(string name) => R.CurrentStaff().First(s => s.FullName == name).StaffId;
    private Asset A(long id) => R.Get(id)!;
    private AssetRequest Q(long id) => R.Request(id)!;

    private AssetInput Input(string units, string type = "Laptop", string condition = AssetCondition.Working, string office = "Mumbai (Head Office)") => new()
    { TypeId = Type(type), Make = "Test", Model = "Model", OfficeId = Office(office), StoragePlace = "Store", Condition = condition, Units = units };
    private long Add(string serial, string condition = AssetCondition.Working, string office = "Mumbai (Head Office)") => W.AddToStock(Input(serial, condition: condition, office: office), P("itc"))[0];
    private bool InReport(long id, string user = "itc") => R.StockRows(P(user), new AssetFilter()).Any(a => a.Id == id);

    private long Request(string by = "staff", string forWhom = "Vikram Singh", long qty = 1, string type = "Laptop", long? replaces = null, string recommender = "approver1", string? returnOn = null) => W.Submit(new AssetRequestInput
    { Kind = AssetKind.New, BeneficiaryStaffId = Staff(forWhom), TypeId = Type(type), Quantity = qty, Purpose = "Test", RecommenderUserId = Uid(recommender), OfficeId = Ho, ReplacesAssetId = replaces, ReturnOn = returnOn }, P(by));
    private void Act(long id, string action, string user, AssetActInput? i = null) => W.Act(id, action, i ?? new() { Remarks = "ok" }, Q(id).RowVersion, P(user));
    private string Refused(Action a) => Assert.Throws<WorkflowException>(a).Message;
    private long Raise(string kind, long asset, string by, string? to = null) => W.Submit(new AssetRequestInput
    { Kind = kind, AssetId = asset, Purpose = "Test", RecommenderUserId = Uid("approver1"), BeneficiaryStaffId = to == null ? null : Staff(to), IncidentDate = kind == AssetKind.Loss ? D(-1) : null }, P(by));

    /// <summary>An asset issued to a person by an ordinary request and acknowledged.</summary>
    private long Issued(string serial, string user = "staff", string name = "Vikram Singh")
    {
        var a = Add(serial); var q = Request(user, name);
        Act(q, "Recommend", "approver1"); Act(q, "Reserve", "publisher", new() { AssetIds = { a } }); Act(q, "ApproveIssue", "ithead"); Act(q, "Issue", "publisher", new() { AssetIds = { a } });
        W.HolderAck(a, true, null, A(a).RowVersion, P(user));
        Assert.Equal(AssetStep.Closed, Q(q).Status);
        return a;
    }

    /// <summary>The asset row always equals its latest movement (acceptance 8).</summary>
    private void CheckTrail() => Assert.Equal(0, Db.Scalar<long>("""
        SELECT COUNT(*) FROM Assets a JOIN AssetMovements m ON m.Id = (SELECT MAX(Id) FROM AssetMovements x WHERE x.AssetId = a.Id)
        WHERE a.Status <> m.ToStatus OR a.Condition <> m.ToCondition OR a.OfficeId <> m.ToOfficeId OR a.HolderStaffId IS NOT m.ToStaffId
        """));

    // ------------------------------------------------------------------ ITC add to stock

    [Fact]
    public void Itc_member_adds_unassigned_asset_and_it_is_in_the_stock_report_at_once()
    {
        var id = Add("UNIT-1");
        var a = A(id);
        Assert.Null(a.Holder); Assert.Null(a.HolderStaffId); Assert.Equal(AssetStatus.InStock, a.Status); Assert.True(a.Free); Assert.StartsWith("TMP-", a.Ref);
        Assert.True(InReport(id)); Assert.True(InReport(id, "publisher")); Assert.True(InReport(id, "coo"));
        var bad = Add("UNIT-2", AssetCondition.NotWorking);
        Assert.True(InReport(bad)); Assert.False(A(bad).Free);
        Assert.Contains(R.StockRows(P("itc"), new AssetFilter { Free = "yes" }), x => x.Id == id);
        Assert.DoesNotContain(R.StockRows(P("itc"), new AssetFilter { Free = "yes" }), x => x.Id == bad);
        CheckTrail();
    }

    [Fact]
    public void Batch_is_all_or_nothing_and_duplicates_are_named()
    {
        Add("DUP-1");
        var before = Db.Scalar<long>("SELECT COUNT(*) FROM Assets");
        var e = Assert.Throws<AssetErrorsException>(() => W.AddToStock(Input("N-1\nN-2\ndup 1\nN-2"), P("itc")));
        Assert.Equal(2, e.Errors.Count); Assert.Contains("already in the register", e.Errors[0]); Assert.Contains("repeated", e.Errors[1]);
        Assert.Equal(before, Db.Scalar<long>("SELECT COUNT(*) FROM Assets"));
        Assert.Equal(10, W.AddToStock(Input(string.Join("\n", Enumerable.Range(1, 10).Select(i => $"OK-{i}, TAG{i}"))), P("itc")).Count);
        Assert.Throws<AssetErrorsException>(() => W.AddToStock(Input("12345", "Mobile phone"), P("itc")));       // IMEI needs 15 digits
        Assert.Single(W.AddToStock(Input("350000000000025", "Mobile phone"), P("itc")));
    }

    [Fact]
    public void Only_itc_it_and_custodians_can_add_and_itc_cannot_issue_or_approve()
    {
        foreach (var u in new[] { "staff", "approver1", "cs", "coo", "auditor", "bdu" }) Refused(() => W.AddToStock(Input("NO-" + u), P(u)));
        var a = Add("ITC-1"); var q = Request();
        foreach (var act in new[] { "Recommend", "Reserve", "ApproveIssue", "Issue" }) Refused(() => Act(q, act, "itc", new() { AssetIds = { a } }));
        // the right follows the vertical
        W.SetItcVertical(Db.Scalar<long>("SELECT Id FROM MasterItems WHERE Type = 'Vertical' AND Name = 'BDU'"), P("admin"));
        Refused(() => Add("ITC-2")); Assert.Single(W.AddToStock(Input("ITC-3"), P("bdu")));
        W.SetItcVertical(0, P("admin")); Assert.Null(X.ItcVertical); Assert.False(X.IsItc(P("itc")));       // no vertical is called "ITC": nobody has the right
    }

    [Theory]
    [InlineData("ITC")]
    [InlineData("Information Technology Group")]
    [InlineData("information technology group (ITC)")]
    public void Itc_is_recognised_by_short_or_full_name_and_a_chosen_vertical_comes_first(string name)
    {
        W.SetItcVertical(0, P("admin")); Assert.Null(X.ItcVertical);
        _app.Get<MasterRepository>().Add(MasterTypes.Vertical, name);
        Assert.Equal(name, X.ItcVertical); Assert.False(X.IsItc(P("itc")));
        Db.Exec("UPDATE Users SET Vertical = @name WHERE Username = 'itc'", new { name });
        Assert.True(X.IsItc(P("itc"))); Assert.True(InReport(Add("FULL-1")));
        W.SetItcVertical(Db.Scalar<long>("SELECT Id FROM MasterItems WHERE Type = 'Vertical' AND Name = 'BDU'"), P("admin"));
        Assert.Equal("BDU", X.ItcVertical); Assert.False(X.IsItc(P("itc")));
    }

    [Fact]
    public void Texts_are_in_plain_words()
    {
        foreach (var a in new[] { "OrderAboveSanction", "ReservationLapsed" }) Assert.Contains(" ", AssetRegister.HistoryLabel(a));
        Assert.Equal("issue approval (IT)", AssetStep.InSentence(AssetStep.IssueApproval)); Assert.Equal("Added by ITC", AssetSource.Label("Added"));
    }

    [Fact]
    public void Itc_corrects_own_entry_until_it_moves_then_only_it()
    {
        var id = Add("ED-1");
        var i = Input(""); i.Units = null; i.SerialNo = "ED-1A"; i.Tag = "TAG-ED";
        W.Edit(id, i, A(id).RowVersion, P("itc")); Assert.Equal("TAG-ED", A(id).Tag);
        W.Inspect(id, AssetCondition.Working, "Shelf", false, null, A(id).RowVersion, P("publisher"));
        Refused(() => W.Edit(id, i, A(id).RowVersion, P("itc")));
        i.Make = "Corrected"; W.Edit(id, i, A(id).RowVersion, P("ithead")); Assert.Equal("Corrected", A(id).Make);
        // not even the IT Approver can hand out stock without a request
        Assert.Contains("Raise a request", Refused(() => W.Verify(id, "employee", Staff("Neha Joshi"), null, AssetCondition.Working, null, null, "x", A(id).RowVersion, P("ithead"))));
        W.Cancel(id, "Wrong entry", A(id).RowVersion, P("ithead")); Assert.False(InReport(id));
        Add("ED-1A");                                                                                   // the serial number can be used again
        Assert.Throws<SqliteException>(() => Db.Exec("DELETE FROM Assets WHERE Id = @id", new { id }));
        CheckTrail();
    }

    // ------------------------------------------------------------------ request from stock

    [Fact]
    public void Request_from_stock_runs_end_to_end()
    {
        var a = Add("E2E-1"); var q = Request();
        Assert.Equal(AssetStep.Recommend, Q(q).Status); Assert.Equal(Uid("approver1"), Q(q).CurrentUserId);
        Act(q, "Recommend", "approver1");
        Act(q, "Reserve", "publisher", new() { AssetIds = { a } });
        Assert.Equal(AssetStatus.Reserved, A(a).Status); Assert.False(InReport(a));
        Act(q, "ApproveIssue", "ithead"); Act(q, "Issue", "publisher", new() { AssetIds = { a } });
        Assert.Equal(AssetStatus.PendingAck, A(a).Status); Assert.Equal(1, R.DeskCounts(P("staff")).Acks);
        W.HolderAck(a, true, null, A(a).RowVersion, P("staff"));
        Assert.Equal(AssetStatus.Issued, A(a).Status); Assert.Equal("Vikram Singh", A(a).HolderName); Assert.Equal(AssetStep.Closed, Q(q).Status);
        CheckTrail();
    }

    [Fact]
    public void Segregation_of_duties()
    {
        Refused(() => Request("approver1", recommender: "approver1"));                                     // recommending your own request
        Refused(() => Request("staff", "Rajesh Iyer", recommender: "approver1"));                          // the beneficiary as recommending officer
        // IT Approver raises for a colleague, and may not approve
        var a = Add("SOD-1"); var q = Request("ithead");
        Act(q, "Recommend", "approver1"); Act(q, "Reserve", "publisher", new() { AssetIds = { a } });
        Assert.Contains("You raised", Refused(() => Act(q, "ApproveIssue", "ithead")));
        // the beneficiary is the IT Approver
        var b = Add("SOD-2"); var q2 = Request("staff", "Farah Khan");
        Act(q2, "Recommend", "approver1"); Act(q2, "Reserve", "publisher", new() { AssetIds = { b } });
        Assert.Contains("for you", Refused(() => Act(q2, "ApproveIssue", "ithead")));
        // one person, two steps: approver1 also becomes an IT Approver
        W.Grant(Uid("approver1"), AssetRole.It, 0, P("admin"));
        Assert.Contains("another step", Refused(() => Act(q2, "ApproveIssue", "approver1")));
        W.Act(q, "Reject", new() { Remarks = "no" }, Q(q).RowVersion, P("ithead"));                         // refusing is not a decision in one's own favour
        Assert.Equal(AssetStatus.InStock, A(a).Status);
        CheckTrail();
    }

    [Fact]
    public void Unfit_or_taken_assets_cannot_be_reserved_and_the_database_stops_a_double_reservation()
    {
        var good = Add("RES-1"); var broken = Add("RES-2", AssetCondition.NotWorking); var unknown = Add("RES-3", AssetCondition.NotRecorded);
        var (q1, q2) = (Request(), Request());
        Act(q1, "Recommend", "approver1"); Act(q2, "Recommend", "approver1");
        Refused(() => Act(q1, "Reserve", "publisher", new() { AssetIds = { broken } })); Refused(() => Act(q1, "Reserve", "publisher", new() { AssetIds = { unknown } }));
        var ok = 0; var no = 0;
        Parallel.ForEach(new[] { q1, q2 }, q => { try { Act(q, "Reserve", "publisher", new() { AssetIds = { good } }); Interlocked.Increment(ref ok); } catch (WorkflowException) { Interlocked.Increment(ref no); } });
        Assert.Equal((1, 1), (ok, no));
        Assert.Throws<SqliteException>(() => Db.Exec("INSERT INTO AssetRequestAssets (RequestId, AssetId, Part) VALUES (@q2, @good, 'Reserved')", new { q2, good }));
        CheckTrail();
    }

    [Fact]
    public void Stale_page_wrong_role_and_missing_remarks_are_refused()
    {
        var q = Request(); var rv = Q(q).RowVersion;
        Refused(() => Act(q, "Return", "approver1", new()));
        foreach (var u in new[] { "approver2", "publisher", "ithead", "cs", "staff", "coo", "admin" }) Refused(() => Act(q, "Recommend", u));
        Act(q, "Recommend", "approver1");
        Refused(() => W.Act(q, "Return", new() { Remarks = "x" }, rv, P("publisher")));
        Act(q, "Return", "publisher", new() { Remarks = "Which office?" });
        Assert.Equal(AssetStep.Returned, Q(q).Status);
        W.Submit(new AssetRequestInput { Kind = AssetKind.New, BeneficiaryStaffId = Staff("Vikram Singh"), TypeId = Type("Laptop"), Quantity = 1, Purpose = "Again", RecommenderUserId = Uid("approver1"), OfficeId = Ho }, P("staff"), q, Q(q).RowVersion);
        Assert.Equal(AssetStep.Recommend, Q(q).Status);
        Act(q, "Withdraw", "staff"); Assert.Equal(AssetStep.Withdrawn, Q(q).Status);
        Assert.Throws<SqliteException>(() => Db.Exec("UPDATE AssetRequestActions SET Remarks = 'x'")); Assert.Throws<SqliteException>(() => Db.Exec("DELETE FROM AssetMovements"));
    }

    [Fact]
    public void Dispute_goes_back_to_the_custodian_and_keeps_other_units()
    {
        var (a, b, c) = (Add("DIS-1"), Add("DIS-2"), Add("DIS-3")); var q = Request(qty: 2);
        Act(q, "Recommend", "approver1"); Act(q, "Reserve", "publisher", new() { AssetIds = { a, b } }); Act(q, "ApproveIssue", "ithead"); Act(q, "Issue", "publisher", new() { AssetIds = { a, b } });
        W.HolderAck(a, false, "Broken screen", A(a).RowVersion, P("staff"));
        Assert.Equal(AssetStatus.InStock, A(a).Status); Assert.False(A(a).Free); Assert.Equal(AssetStatus.PendingAck, A(b).Status); Assert.Equal(AssetStep.StockCheck, Q(q).Status); Assert.Equal(1, R.Outstanding(Q(q)));
        W.HolderAck(b, true, null, A(b).RowVersion, P("staff"));
        Act(q, "Reserve", "publisher", new() { AssetIds = { c } }); Act(q, "ApproveIssue", "ithead"); Act(q, "Issue", "publisher", new() { AssetIds = { c } });
        W.HolderAck(c, true, null, A(c).RowVersion, P("staff"));
        Assert.Equal(AssetStep.Closed, Q(q).Status); CheckTrail();
    }

    [Fact]
    public void Paper_acknowledgement_for_a_holder_without_an_account_and_shared_use()
    {
        var a = Add("PAP-1");
        var q = W.Submit(new AssetRequestInput { Kind = AssetKind.New, BeneficiaryStaffId = Staff("Neha Joshi"), SharedGroup = "PMU", TypeId = Type("Laptop"), Purpose = "PMU", RecommenderUserId = Uid("approver1"), OfficeId = Ho }, P("staff"));
        Act(q, "Recommend", "approver1"); Act(q, "Reserve", "publisher", new() { AssetIds = { a } }); Act(q, "ApproveIssue", "ithead"); Act(q, "Issue", "publisher", new() { AssetIds = { a } });
        Act(q, "AcknowledgePaper", "publisher");
        Assert.Equal(AssetStatus.Shared, A(a).Status); Assert.Equal("Neha Joshi (PMU)", A(a).HolderShown); Assert.Equal(AssetStep.Closed, Q(q).Status);
    }

    // ------------------------------------------------------------------ purchase

    [Fact]
    public void Purchase_needs_a_rule_and_a_fresh_sanction_above_the_amount()
    {
        var q = Request(type: "Projector", qty: 2);
        Act(q, "Recommend", "approver1"); Act(q, "NotAvailable", "publisher");
        Assert.Contains("No approval rule", Refused(() => Act(q, "Propose", "ithead", new() { Estimate = "6,00,000", Proposal = "x" })));
        Assert.Equal(AssetStep.Proposal, Q(q).Status);
        void Cycle(string v) { Act(q, "Propose", "ithead", new() { Estimate = v, Proposal = "x" }); Act(q, "ConfirmBudget", "cs", new() { BudgetHead = "IT" }); Act(q, "Sanction", "approver2"); }
        AssetActInput Order(string v) => new() { OrderRef = "GEM-1", OrderVendor = "V", OrderDate = D(0), OrderValue = v };
        Cycle("80,000"); Act(q, "RecordOrder", "ithead", Order("90,000"));
        Assert.Equal(AssetStep.Proposal, Q(q).Status); Assert.Null(Q(q).OrderRef);
        Cycle("90,000"); Act(q, "RecordOrder", "ithead", Order("90,000"));
        AssetActInput Got(string s) => new() { Make = "Epson", Model = "X", StoragePlace = "Store", Units = s };
        W.Grant(Uid("approver2"), AssetRole.Custodian, 0, P("admin"));
        Assert.Contains("sanctioned this purchase", Refused(() => Act(q, "Receive", "approver2", Got("PJ-1"))));
        Act(q, "Receive", "publisher", Got("PJ-1")); Assert.Equal(AssetStep.Order, Q(q).Status);
        var first = R.OfRequest(q).Single().Id; Act(q, "Issue", "publisher", new() { AssetIds = { first } }); W.HolderAck(first, true, null, A(first).RowVersion, P("staff"));
        Refused(() => Act(q, "Receive", "publisher", Got("PJ-2\nPJ-3")));
        Act(q, "Receive", "publisher", Got("PJ-2")); Assert.Equal(AssetStep.Ready, Q(q).Status);
        var second = R.OfRequest(q).Single(x => x.SerialNo == "PJ-2").Id; Act(q, "Issue", "publisher", new() { AssetIds = { second } }); W.HolderAck(second, true, null, A(second).RowVersion, P("staff"));
        Assert.Equal(AssetStep.Closed, Q(q).Status); CheckTrail();
    }

    [Fact]
    public void Rules_cannot_overlap_and_two_sanctions_are_two_people()
    {
        Refused(() => W.AddRule(AssetKind.Purchase, null, "1,00,000", null, Uid("approver1"), null, true, P("admin")));
        W.AddRule(AssetKind.Purchase, null, "5,00,000.01", null, Uid("approver2"), Uid("approver1"), false, P("admin"));
        Refused(() => W.AddRule(AssetKind.Repair, Type("Laptop"), "0", null, Uid("staff"), null, true, P("admin")));
        Refused(() => W.AddRule(AssetKind.Repair, Type("Laptop"), "0", null, Uid("approver1"), null, true, P("staff")));
        var q = Request("staff", recommender: "approver1", type: "Projector");
        Act(q, "Recommend", "approver1"); Act(q, "NotAvailable", "publisher"); Act(q, "Propose", "ithead", new() { Estimate = "7,00,000", Proposal = "x" });
        Act(q, "Sanction", "approver2"); Assert.Equal(AssetStep.Sanction2, Q(q).Status);
        Refused(() => Act(q, "Sanction", "approver1"));                                                     // recommended it earlier
        var third = _app.Get<UserRepository>().Create(new AppUser { Username = "approver3", DisplayName = "Third Officer", Roles = "Staff,Approver", PasswordHash = "x" }, "test");
        W.Reassign(q, third, "Recommended it", Q(q).RowVersion, P("admin"));
        Act(q, "Sanction", "approver3"); Assert.Equal(AssetStep.Order, Q(q).Status);
    }

    [Fact]
    public void Delegate_acts_in_the_period_only()
    {
        var q = Request();
        Refused(() => Act(q, "Recommend", "approver2"));
        W.SetDelegate(Uid("approver2"), D(1), D(5), P("approver1")); Refused(() => Act(q, "Recommend", "approver2"));
        W.SetDelegate(Uid("approver2"), D(0), D(5), P("approver1")); Act(q, "Recommend", "approver2");
        Assert.Contains(R.Actions(q), h => h.Action == "Recommend" && h.ActorName == "Anita Deshmukh");
    }

    // ------------------------------------------------------------------ custody

    [Fact]
    public void Return_transit_and_replacement()
    {
        var a = Issued("CUS-1");
        W.StartReturn(a, null, A(a).RowVersion, P("staff")); Assert.Equal(1, R.DeskCounts(P("publisher")).Custody);
        Refused(() => W.ReceiveReturn(a, null, null, null, A(a).RowVersion, P("publisher")));
        W.ReceiveReturn(a, AssetCondition.Working, "Shelf", null, A(a).RowVersion, P("publisher")); Assert.True(A(a).Free); Assert.Null(A(a).Holder);
        W.Dispatch(a, Office("Pune"), null, A(a).RowVersion, P("publisher")); Assert.False(InReport(a));
        W.ReceiveTransit(a, true, AssetCondition.Working, null, null, A(a).RowVersion, P("publisher")); Assert.Equal("Pune", A(a).OfficeName);
        var old = Issued("CUS-2"); var fresh = Add("CUS-3"); var q = Request(replaces: old);
        Act(q, "Recommend", "approver1"); Act(q, "Reserve", "publisher", new() { AssetIds = { fresh } }); Act(q, "ApproveIssue", "ithead"); Act(q, "Issue", "publisher", new() { AssetIds = { fresh } });
        W.HolderAck(fresh, true, null, A(fresh).RowVersion, P("staff")); Assert.Equal(AssetStep.OldReturn, Q(q).Status);
        W.ReceiveReturn(old, AssetCondition.NotWorking, null, null, A(old).RowVersion, P("publisher")); Assert.Equal(AssetStep.Closed, Q(q).Status); Assert.Equal(AssetStatus.OutOfService, A(old).Status);
        CheckTrail();
    }

    [Fact]
    public void Transfer_repair_loss_and_disposal()
    {
        var t = Issued("TR-1"); var q = Raise(AssetKind.Transfer, t, "staff", "Naveen Kumar"); Act(q, "Recommend", "approver1");
        W.HolderAck(t, false, "Not received", A(t).RowVersion, P("itc")); Assert.Equal("Vikram Singh", A(t).HolderName); Assert.Equal(AssetStep.Rejected, Q(q).Status);
        q = Raise(AssetKind.Transfer, t, "staff", "Naveen Kumar"); Act(q, "Recommend", "approver1"); W.HolderAck(t, true, null, A(t).RowVersion, P("itc")); Assert.Equal("Naveen Kumar", A(t).HolderName);

        var r = Issued("RP-1"); q = Raise(AssetKind.Repair, r, "staff"); Refused(() => Raise(AssetKind.Loss, r, "staff"));           // one open request per asset
        Act(q, "AssessPaid", "ithead", new() { Estimate = "9,000", Proposal = "New screen" }); Act(q, "Sanction", "approver2"); Assert.Equal(AssetStatus.UnderRepair, A(r).Status);
        Act(q, "RepairDone", "ithead", new() { Result = "holder" }); Assert.Equal(AssetStatus.Issued, A(r).Status);

        q = Raise(AssetKind.Loss, r, "staff"); Act(q, "Recommend", "approver1"); Act(q, "AssessForward", "ithead", new() { Proposal = "Theft" }); Act(q, "Sanction", "approver2");
        Assert.Equal(AssetStatus.Lost, A(r).Status); Assert.Null(A(r).HolderStaffId);

        var (x, y) = (Add("DP-1", AssetCondition.NotWorking), Add("DP-2", AssetCondition.NotWorking));
        var input = new AssetRequestInput { Kind = AssetKind.Disposal, AssetIds = { x, y }, Purpose = "Old" };
        Refused(() => W.Submit(input, P("itc")));
        q = W.Submit(input, P("publisher")); Assert.Equal(AssetStatus.DisposalRequested, A(x).Status);
        Act(q, "Reject", "ithead"); Assert.Equal(AssetStatus.InStock, A(x).Status);
        q = W.Submit(input, P("publisher")); Act(q, "AssessForward", "ithead", new() { Proposal = "Beyond repair" }); Act(q, "Sanction", "approver2");
        Assert.Contains("wiped", Refused(() => Act(q, "RecordDisposal", "publisher", new() { DisposalMethod = "Sale", DisposalDate = D(0) })));
        Act(q, "RecordDisposal", "publisher", new() { DisposalMethod = "Sale", DisposalDate = D(0), DisposalValue = "500", DataWiped = true }); Assert.Equal(AssetStatus.Disposed, A(y).Status);
        CheckTrail();
    }

    [Fact]
    public void Exit_clearance_is_blocked_until_every_asset_is_settled()
    {
        var a = Issued("EX-1");                                                                             // Vikram Singh also holds the demo laptop: two assets
        Db.Exec("UPDATE Staff SET ActiveTo = @d WHERE FullName = 'Vikram Singh'", new { d = D(5) });
        Assert.Equal(1, W.SyncExits()); Assert.Equal(0, W.SyncExits());
        var e = R.Exits().Single(); Assert.Equal(2, e.Held);
        Refused(() => W.SignOffExit(e.Id, null, P("publisher")));
        foreach (var h in R.HeldBy(e.StaffId)) W.ReceiveReturn(h.Id, AssetCondition.Working, null, null, h.RowVersion, P("publisher"));
        W.SignOffExit(e.Id, null, P("publisher")); Assert.Equal("Cleared", R.Exits().Single().Status); Assert.True(A(a).Free);
    }

    // ------------------------------------------------------------------ import, matching, verification

    private const string Head = "AssetTag,AssetType,Description,SerialNoSuggested,OwnerOrg,SiteCode,SiteName,HolderType,HolderName,HolderGroup,Status,Condition,Vendor,PurchaseDate,PurchaseValue,NetValue,FullyDepreciated,Remarks,SourceRef,ReviewNeeded\n";
    private const string Rows = Head +
        "TST1,Laptop,One,SERA1,NABCONS,DEL,Delhi,Employee,Mr. Arjun  mehta,,Issued,Working,V,2024-01-05,60000,20000.555,False,,row 2,\n" +
        "TST2,Desktop,Two,SERB2,NABARD,leh,Leh,Unknown,,,To verify,Untraceable,V,,,,,Remarks,row 3,Holder not recorded\n" +
        ",All-in-one,Three,SERB2,NABCONS,DEL,Delhi,Stock,,,In stock,Not recorded,,,,,,,row 4,No asset tag\n";

    [Fact]
    public void Import_is_repeatable_and_never_overwrites_custody()
    {
        Assert.All(W.PreviewImport(Rows), r => Assert.Equal("Rejected", r.Result));                          // no site codes saved yet
        W.SaveSites(new[] { ("DEL", Office("New Delhi")), ("LEH", Office("Leh")) }, P("admin"));
        Refused(() => W.Import(Rows, P("publisher")));
        Assert.Equal((3, 0), W.Import(Rows, P("admin")));
        var n = Db.Scalar<long>("SELECT COUNT(*) FROM Assets"); Assert.Equal((0, 0), W.Import(Rows, P("admin"))); Assert.Equal(n, Db.Scalar<long>("SELECT COUNT(*) FROM Assets"));
        var one = R.Find("TST1")!; Assert.Equal(6_000_000, one.PurchasePaise); Assert.Null(one.HolderStaffId);
        var three = R.Register(P("coo"), new AssetFilter { Q = "Three" }).Items.Single(); Assert.StartsWith("TMP-", three.Ref); Assert.Contains("TST2", three.ReviewNeeded); Assert.True(InReport(three.Id));

        var m = W.HolderMatches().Single(h => h.Name.Contains("mehta")); Assert.Equal("Arjun Mehta", m.Exact.Single().FullName);
        W.ConfirmHolders(new[] { (m.Name, m.Exact[0].StaffId) }, P("admin")); Assert.Equal("Arjun Mehta", R.Find("TST1")!.HolderName);
        W.ReceiveReturn(one.Id, AssetCondition.Working, null, null, A(one.Id).RowVersion, P("publisher"));
        var again = W.PreviewImport(Rows.Replace("60000", "61000")).First(r => r.Ref == "TST1"); Assert.Equal("Changed", again.Result); Assert.Equal(2, again.Differences.Count);
        Assert.Equal((0, 1), W.Import(Rows.Replace("60000", "61000"), P("admin"))); Assert.Equal(AssetStatus.InStock, A(one.Id).Status); Assert.Equal(6_100_000, A(one.Id).PurchasePaise);

        Assert.Equal(1, W.ImportValues("AssetTag,PurchaseValue,NetValue,NetValueAsOn\nTST1,,15000,2026-03-31\n", P("cs"))); Assert.Equal(1_500_000, A(one.Id).NetPaise);
        Assert.Equal("Rejected", W.PreviewValues("AssetTag,PurchaseValue,NetValue,NetValueAsOn\nNOPE,,1,2026-03-31\n").Single().Result);
        CheckTrail();
    }

    [Fact]
    public void First_verification_covers_what_is_to_verify_and_closes_when_settled()
    {
        W.SaveSites(new[] { ("DEL", Office("New Delhi")), ("LEH", Office("Leh")) }, P("admin")); W.Import(Rows, P("admin"));
        var c = W.OpenCycle("First", D(30), true, P("admin")); Refused(() => W.OpenCycle("Second", D(30), true, P("admin")));
        Assert.Equal(1, R.Cycle(c)!.Total); Refused(() => W.CloseCycle(c, P("admin")));
        var two = R.Find("TST2")!;
        Refused(() => W.Verify(two.Id, "store", null, null, AssetCondition.Working, null, null, null, two.RowVersion, P("itc")));
        W.Verify(two.Id, "employee", Staff("Neha Joshi"), null, AssetCondition.Working, null, null, null, two.RowVersion, P("publisher"));
        Assert.Equal("Neha Joshi", A(two.Id).HolderName); Assert.Equal(1, R.Cycle(c)!.Confirmed); W.CloseCycle(c, P("admin")); Assert.False(R.Cycle(c)!.IsOpen);
    }

    [Fact]
    public void Daily_job_releases_lapsed_reservations_and_is_quiet_when_repeated()
    {
        var a = Add("LAP-1"); var q = Request(); Act(q, "Recommend", "approver1"); Act(q, "Reserve", "publisher", new() { AssetIds = { a } });
        var today = _app.Get<Fmt>().Today;
        W.Daily(today); Assert.Equal(AssetStatus.Reserved, A(a).Status);
        W.Daily(today.AddDays(16)); Assert.True(A(a).Free); Assert.Equal(AssetStep.StockCheck, Q(q).Status);
        Db.Exec("UPDATE AssetRequests SET StepSince = @old, LastEscalatedOn = NULL WHERE Id = @q", new { old = DateTime.UtcNow.AddDays(-20).ToString("o"), q });
        Assert.Contains(W.Daily(today), r => r.StartsWith("escalations")); Assert.DoesNotContain(W.Daily(today), r => r.StartsWith("escalations"));
        CheckTrail();
    }

    // ------------------------------------------------------------------ pages, access, migration

    [Fact]
    public async Task Page_access_by_role()
    {
        var q = Request(); var asset = Add("PG-1");
        var pages = new Dictionary<string, string[]>
        {
            ["/Assets/Add"] = new[] { "itc", "ithead", "publisher", "admin" }, ["/Assets/Stock"] = new[] { "itc", "ithead", "publisher", "admin", "coo", "cs", "auditor" }, ["/Assets/Stock?handler=Export"] = new[] { "itc", "ithead", "publisher", "admin", "coo", "cs", "auditor" },
            ["/Assets/Register"] = new[] { "ithead", "publisher", "admin", "coo", "cs", "auditor" }, ["/Assets/Register?handler=Export"] = new[] { "ithead", "publisher", "admin", "coo", "cs", "auditor" }, ["/Assets/Reports?handler=Requests"] = new[] { "ithead", "publisher", "admin", "coo", "cs", "auditor" },
            ["/Assets/Exits"] = new[] { "ithead", "publisher", "admin", "coo", "cs", "auditor" }, ["/Assets/Verification"] = new[] { "ithead", "publisher", "admin", "coo", "cs", "auditor" }, ["/Assets/Consumables"] = new[] { "ithead", "publisher", "admin", "coo", "cs", "auditor" },
            ["/Assets/Access"] = new[] { "admin" }, ["/Assets/Settings"] = new[] { "admin" }, ["/Assets/Import"] = new[] { "admin", "cs" }, ["/Assets/Match"] = new[] { "admin", "ithead" }, ["/Assets/Disposal"] = new[] { "publisher" },
            [$"/Assets/Request/{q}"] = new[] { "staff", "approver1", "ithead", "publisher", "admin", "coo", "cs", "auditor" }, [$"/Assets/Item/{asset}"] = new[] { "itc", "ithead", "publisher", "admin", "coo", "cs", "auditor" },
            ["/Assets/Mine"] = TestUsers, ["/Assets/New"] = TestUsers, ["/Assets/Requests"] = TestUsers,
        };
        foreach (var u in TestUsers)
        {
            var c = await _app.SignIn(u);
            foreach (var (url, allowed) in pages) Assert.True((allowed.Contains(u) ? HttpStatusCode.OK : HttpStatusCode.NotFound) == (await c.GetAsync(url)).StatusCode, $"{u} {url}");
        }
    }
    private static readonly string[] TestUsers = { "admin", "publisher", "approver1", "approver2", "staff", "auditor", "bdu", "coo", "cs", "itc", "ithead" };

    [Fact]
    public async Task Posts_are_refused_for_other_roles_and_slips_are_pdf()
    {
        var c = await _app.SignIn("staff"); var token = await TestApp.Token(c, "/Assets/New");
        var n = Db.Scalar<long>("SELECT COUNT(*) FROM Assets");
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync("/Assets/Add", TestApp.Form(token, ("Input.TypeId", "1"), ("save", "true")))).StatusCode);
        await c.PostAsync("/Assets/Access?handler=Grant", TestApp.Form(token, ("userId", Uid("staff").ToString()), ("role", AssetRole.It)));
        Assert.Equal(n, Db.Scalar<long>("SELECT COUNT(*) FROM Assets")); Assert.False(X.IsIt(P("staff")));
        Refused(() => W.Grant(Uid("admin"), AssetRole.It, 0, P("admin")));
        var a = Add("PDF-1"); var q = Request(); Act(q, "Recommend", "approver1"); Act(q, "Reserve", "publisher", new() { AssetIds = { a } }); Act(q, "ApproveIssue", "ithead"); Act(q, "Issue", "publisher", new() { AssetIds = { a } });
        var cu = await _app.SignIn("publisher");
        foreach (var url in new[] { $"/Assets/Request/{q}?handler=Handover", "/Assets/Stock?handler=Export&format=pdf", "/Assets/Register?handler=Labels" }) Assert.Equal("application/pdf", (await cu.GetAsync(url)).Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Module_can_be_switched_off()
    {
        using var app = new TestApp(("Assets__Enabled", "false"));
        var c = await app.SignIn("admin");
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/Assets/Mine")).StatusCode);
        Assert.DoesNotContain("href=\"/Assets\"", await c.GetStringAsync("/"));
    }

    [Fact]
    public void Main_queries_are_fast_with_20000_assets_and_100000_movements()
    {
        using (var c = Db.Open()) using (var tx = c.BeginTransaction())
        {
            Db.Exec(c, tx, """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 20000),
                     o AS (SELECT Id, ROW_NUMBER() OVER (ORDER BY Id) - 1 AS k FROM MasterItems WHERE Type = 'Location'), s AS (SELECT StaffId, ROW_NUMBER() OVER (ORDER BY StaffId) - 1 AS k FROM Staff)
                INSERT INTO Assets (TempRef, Tag, TypeId, Make, Model, SerialNo, SerialKey, OfficeId, Status, Condition, HolderStaffId, Source, AddedByName, AddedAt, UpdatedAt, StockSince)
                SELECT 'B' || i, 'BEN' || i, 1 + i % 4, 'Make', 'Model ' || (i % 50), 'BS' || i, 'BS' || i, o.Id, CASE WHEN i % 5 = 0 THEN 'InStock' ELSE 'Issued' END, 'Working',
                       CASE WHEN i % 5 = 0 THEN NULL ELSE s.StaffId END, 'Import', 'bench', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z' FROM n JOIN o ON o.k = n.i % 20 JOIN s ON s.k = n.i % 20
                """);
            Db.Exec(c, tx, """
                WITH RECURSIVE k(j) AS (SELECT 1 UNION ALL SELECT j + 1 FROM k WHERE j < 5)
                INSERT INTO AssetMovements (AssetId, At, ActorName, Action, ToStatus, ToCondition, ToOfficeId) SELECT a.Id, '2026-01-01T00:00:00Z', 'bench', 'x', a.Status, a.Condition, a.OfficeId FROM Assets a, k WHERE a.AddedByName = 'bench'
                """);
            tx.Commit();
        }
        var u = P("coo"); var id = Db.Scalar<long>("SELECT Id FROM Assets WHERE Tag = 'BEN777'");
        foreach (var (name, f) in new (string, Action)[]
        {
            ("register", () => R.Register(u, new AssetFilter { Status = "active" })), ("search", () => R.Register(u, new AssetFilter { Status = "active", Q = "BS1999" })), ("stock", () => R.Stock(u, new AssetFilter())), ("totals", () => R.StockTotals(u, new AssetFilter())),
            ("dashboard", () => { R.ByStatus(u); R.ByType(u); R.ByOffice(u); }), ("item", () => { R.Get(id); R.Movements(id); }), ("desk", () => R.DeskCounts(P("publisher"))),
        })
        {
            f(); var t = System.Diagnostics.Stopwatch.StartNew(); f();
            Assert.True(t.ElapsedMilliseconds < 400, $"{name}: {t.ElapsedMilliseconds} ms");                 // 200 ms on the office PC; build machines are slower
        }
    }
}
