using Komunalines.Core;
using Xunit;
namespace Komunalines.Tests;
public sealed class PortalTests : IDisposable
{

    // Kiekvienam testui sukuriamas laikinas DB aplankas.
    private readonly string folder = Path.Combine(Path.GetTempPath(), "KomunalinesTests-"+Guid.NewGuid());
    private readonly Database db;
    private readonly Portal portal;
    public PortalTests()
    {
        db = new Database(Path.Combine(folder, "test.db"));
        db.Initialize(demo:true);
        portal = new Portal(db);
    }

    // Pagalbiniai prisijungimo metodai.
    private User Customer() => portal.Login("klientas@demo.lt", "Klientas123!")!;
    private User Manager() => portal.Login("manager@demo.lt", "Manager123!")!;
    private User Admin() => portal.Login("admin@demo.lt", "Admin123!")!;
    private long ServiceId() => Convert.ToInt64(portal.Services().Rows[0]["Id"]);

    // Pagalbinis užsakymo sukūrimas.
    private long Place(User u)
    {
        portal.PlaceOrder(u, ServiceId(), 2, "Vilniaus g. 1", DateTime.Today, "", Convert.ToDecimal(portal.Services().Rows[0]["Kaina"]));
        return Convert.ToInt64(portal.Orders(u).Rows[0]["Id"]);
    }

    // Toliau – atskiri xUnit testai.
    [Fact]
    public void LoginRejectsWrongPassword()
    {
        Assert.Null(portal.Login("admin@demo.lt", "wrong"));
        Assert.Equal(Role.Admin, Admin().Role);
    }
    [Fact]
    public void RegistrationAlwaysCreatesCustomer()
    {
        portal.Register("Naujas", "new@example.com", "Strong123!");
        Assert.Equal(Role.Customer, portal.Login("new@example.com", "Strong123!")!.Role);
    }
    [Fact]
    public void PasswordChangeWorks()
    {
        var u = Customer();
        portal.ChangePassword(u, "Klientas123!", "NewPassword123!");
        Assert.Null(portal.Login(u.Email, "Klientas123!"));
        Assert.NotNull(portal.Login(u.Email, "NewPassword123!"));
    }
    [Fact]
    public void CustomerCannotModifyService()
    {
        Assert.Throws<UnauthorizedAccessException>(() => portal.UpdateService(Customer(), ServiceId(), 3, "x"));
    }
    [Fact]
    public void ManagerCannotChangeRole()
    {
        Assert.Throws<UnauthorizedAccessException>(() => portal.ChangeRole(Manager(), Customer().Id, Role.Admin));
    }
    [Fact]
    public void RoleChangeCheckedAgainstDatabase()
    {
        var m = Manager();
        portal.ChangeRole(Admin(), m.Id, Role.Customer);
        Assert.Throws<UnauthorizedAccessException>(() => portal.UpdateService(m, ServiceId(), 1, "x"));
    }
    [Fact]
    public void OrderKeepsOriginalPrice()
    {
        var u = Customer();
        long id = Place(u);
        var sum = portal.Orders(u).Rows[0]["Suma"];
        portal.UpdateService(Manager(), ServiceId(), 999, "new");
        Assert.Equal(sum, portal.Orders(u).Rows[0]["Suma"]);
        Assert.True(id>0);
    }
    [Fact]
    public void OrderWorkflowAndNotification()
    {
        var u = Customer();
        var m = Manager();
        long id = Place(u);
        portal.SetOrderStatus(m, id, "Confirmed", "OK");
        portal.SetOrderStatus(m, id, "InProgress", "");
        portal.SetOrderStatus(m, id, "Completed", "");
        Assert.Equal("Completed", portal.Orders(u).Rows[0]["Būsena"]);
        Assert.Equal(4, portal.History(u, id).Rows.Count);
        Assert.Equal(3, portal.Messages(u, u.Id).Rows.Count);
        Assert.Throws<InvalidOperationException>(() => portal.SetOrderStatus(m, id, "Cancelled", ""));
    }
    [Fact]
    public void CustomersCannotCancelOtherOrders()
    {
        var u = Customer();
        long id = Place(u);
        portal.Register("Kitas", "other@example.com", "Other123!");
        var other = portal.Login("other@example.com", "Other123!")!;
        Assert.Empty(portal.Orders(other).Rows.Cast<object>());
        Assert.Throws<UnauthorizedAccessException>(() => portal.SetOrderStatus(other, id, "Cancelled", ""));
        Assert.Throws<UnauthorizedAccessException>(() => portal.Messages(other, u.Id));
    }
    [Fact]
    public void ProposalApprovalIsAtomic()
    {
        var m = Manager();
        var a = Admin();
        int before = portal.Services().Rows.Count;
        portal.Propose(m, "Nauja", "Testas", "vnt.", 10, "Sąlygos");
        long id = Convert.ToInt64(portal.Proposals(m).Rows[0]["Id"]);
        portal.DecideProposal(a, id, true, "Tinka");
        Assert.Equal(before+1, portal.Services().Rows.Count);
        Assert.Throws<InvalidOperationException>(() => portal.DecideProposal(a, id, true, "Tinka"));
    }
    [Fact]
    public void FinancialCalculationUsesCents()
    {
        var r = Money.Report("2026-01", 100000, 40000, 0.15m);
        Assert.Equal(9000L, r.Tax);
        Assert.Equal(51000L, r.Profit);
        Assert.Equal(101L, Money.Cents(1.005m));
    }
    [Fact]
    public void ReportReadsOnlyCompletedOrdersAndExpenses()
    {
        var m = Manager();
        long id = Place(Customer());
        portal.SetOrderStatus(m, id, "Confirmed", "");
        portal.SetOrderStatus(m, id, "InProgress", "");
        portal.SetOrderStatus(m, id, "Completed", "");
        var prior = DateTime.Today.AddMonths(-1);
        db.Execute("UPDATE Orders SET CompletedAt=$d WHERE Id=$id", ("$d", prior.ToString("yyyy-MM-dd")), ("$id", id));
        long expected = Convert.ToInt64(db.Scalar("SELECT PriceCents*Quantity FROM Orders WHERE Id=$id", ("$id", id)));
        Place(Customer());
        portal.AddExpense(m, "Test", 1, prior);
        var r = portal.GenerateReport(m, prior, 0.15m);
        Assert.Equal(expected, r.Revenue);
        Assert.Equal(100L, r.Expenses);
    }
    [Fact]
    public void SqlInjectionIsTreatedAsText()
    {
        Assert.Null(portal.Login("' OR 1=1 --", "wrong"));
    }
    [Fact]
    public void GetUserReturnsCurrentRole()
    {
        var m = Manager();
        portal.ChangeRole(Admin(), m.Id, Role.Customer);
        Assert.Equal(Role.Customer, portal.GetUser(m.Id)!.Role);
        Assert.Null(portal.GetUser(-1));
    }
    [Fact]
    public void MissingUserAndServiceRejected()
    {
        Assert.Throws<ArgumentException>(() => portal.ChangeRole(Admin(), -1, Role.Manager));
        Assert.Throws<ArgumentException>(() => portal.UpdateService(Manager(), -1, 3, "x"));
    }
    [Fact]
    public void OldSessionCannotAccessAfterPasswordChange()
    {
        var u = Customer();
        portal.ChangePassword(u, "Klientas123!", "NewPassword123!");
        Assert.Throws<UnauthorizedAccessException>(() => portal.Orders(u));
        Assert.NotEqual(u.SessionVersion, portal.Login(u.Email, "NewPassword123!")!.SessionVersion);
    }
    [Fact]
    public void LogoutRevokesSessions()
    {
        var u = Customer();
        portal.RevokeSessions(u);
        Assert.Throws<UnauthorizedAccessException>(() => portal.Orders(u));
    }
    [Fact]
    public void NullAndLongPasswordsRejected()
    {
        Assert.Throws<ArgumentException>(() => Passwords.Hash(null!));
        Assert.Throws<ArgumentException>(() => Passwords.Hash(new string('a', 129)));
        Assert.Null(portal.Login(null!, null!));
    }
    [Fact]
    public void LongMessageRejected()
    {
        var u = Customer();
        Assert.Throws<ArgumentException>(() => portal.SendMessage(u, u.Id, new string('x', 4001)));
    }
    [Fact]
    public void ChangedPriceRequiresReconfirmation()
    {
        var u = Customer();
        var id = ServiceId();
        decimal old = Convert.ToDecimal(portal.Services().Rows[0]["Kaina"]);
        portal.UpdateService(Manager(), id, old+1, "new");
        Assert.Throws<InvalidOperationException>(() => portal.PlaceOrder(u, id, 1, "Gatvė", DateTime.Today, "", old));
        Assert.Empty(portal.Orders(u).Rows.Cast<object>());
        portal.PlaceOrder(u, id, 1, "Gatvė", DateTime.Today, "", old+1);
        Assert.Single(portal.Orders(u).Rows.Cast<object>());
    }
    [Fact]
    public void InactiveServiceCannotBeOrdered()
    {
        var id = ServiceId();
        portal.SetServiceActive(Manager(), id, false);
        Assert.DoesNotContain(portal.Services().Rows.Cast<System.Data.DataRow>(), r => Convert.ToInt64(r["Id"]) == id);
        Assert.Throws<InvalidOperationException>(() => portal.PlaceOrder(Customer(), id, 1, "Gatvė", DateTime.Today, "", 35m));
        portal.SetServiceActive(Manager(), id, true);
        Assert.Contains(portal.Services().Rows.Cast<System.Data.DataRow>(), r => Convert.ToInt64(r["Id"]) == id);
    }
    [Fact]
    public void SnapshotDoesNotChangeWhenRateChanges()
    {
        var m = Manager();
        var month = DateTime.Today.AddMonths(-1);
        portal.AddExpense(m, "Test", 10, month);
        var r = portal.GenerateReport(m, month, 0.15m);
        portal.SetTaxRate(m, 0.25m);
        Assert.Equal(r, portal.GenerateReport(m, month, 0.25m));
        Assert.Equal(0.15m, portal.TaxRateFor(m, month));
        Assert.Throws<InvalidOperationException>(() => portal.AddExpense(m, "Late", 1, month));
    }
    [Fact]
    public void MissingMonthsIncluded()
    {
        var m = Manager();
        var date = DateTime.Today.AddMonths(-3);
        portal.AddExpense(m, "Old", 1, date);
        Assert.Equal(3, portal.ReportMonths(m).Count);
    }
    [Fact]
    public void ReportClaimIsAtomic()
    {
        var m = Manager();
        var r = portal.GenerateReport(m, DateTime.Today.AddMonths(-1), 0.15m);
        var first = db.Execute("UPDATE Reports SET SendState='Sending' WHERE Month=$m AND SendState='Pending'", ("$m", r.Month));
        var second = db.Execute("UPDATE Reports SET SendState='Sending' WHERE Month=$m AND SendState='Pending'", ("$m", r.Month));
        Assert.Equal(1, first);
        Assert.Equal(0, second);
        db.Initialize(demo:true);
        Assert.Equal("NeedsReview", db.Scalar("SELECT SendState FROM Reports WHERE Month=$m", ("$m", r.Month)));
        portal.ResetReportDelivery(Admin(), r.Month);
        Assert.Equal("Pending", db.Scalar("SELECT SendState FROM Reports WHERE Month=$m", ("$m", r.Month)));
    }
    [Fact]
    public void ComplaintResolutionRestricted()
    {
        var u = Customer();
        portal.Complaint(u, "Test");
        var a = Admin();
        long id = Convert.ToInt64(portal.Complaints(a).Rows[0]["Id"]);
        Assert.Throws<UnauthorizedAccessException>(() => portal.ResolveComplaint(Manager(), id, "OK"));
        portal.ResolveComplaint(a, id, "OK");
        Assert.Equal("Resolved", portal.Complaints(a).Rows[0]["Būsena"]);
        Assert.NotEmpty(portal.AuditLog(a).Rows.Cast<object>());
    }
    [Fact]
    public void OrderNotificationUsesLithuanian()
    {
        var u = Customer();
        var id = Place(u);
        portal.SetOrderStatus(Manager(), id, "Confirmed", "");
        Assert.Contains("Patvirtintas", (string)portal.Messages(u, u.Id).Rows[0]["Žinutė"]);
    }
    [Fact]
    public void ProductionRequiresExplicitAdmin()
    {
        var other = new Database(Path.Combine(folder, "prod.db"));
        Assert.Throws<InvalidOperationException>(() => other.Initialize());
        other.Initialize(false, "owner@example.com", "StrongUnique123!");
        var p = new Portal(other);
        Assert.Null(p.Login("admin@demo.lt", "Admin123!"));
        Assert.Equal(Role.Admin, p.Login("owner@example.com", "StrongUnique123!")!.Role);
    }

    // Po testo išvalomi SQLite ryšiai ir laikinas aplankas.
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }
}
