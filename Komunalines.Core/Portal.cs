using System.Data;
using System.Globalization;
using System.Net.Mail;
using System.Net;
namespace Komunalines.Core;
// Business layer: checks permissions, validates values, and calls the ADO.NET layer.
public sealed class Portal(Database db)
{

    // Privalomo teksto validacija ir tarpų pašalinimas.
    private static string Required(string? s, int max = 4000) => string.IsNullOrWhiteSpace(s) || s.Length>max ? throw new ArgumentException($"Privalomas laukas (iki {max} simbolių).") : s.Trim();

    // Neprivalomo teksto validacija.
    private static string Optional(string? s, int max = 4000) => s is null ? "" : s.Length>max ? throw new ArgumentException($"Tekstas per ilgas (iki {max} simbolių).") : s.Trim();

    // Normalizuoja el. pašto adresą.
    private static string Email(string s) => new MailAddress(Required(s, 254)).Address.ToLowerInvariant();

    // Datos formatas, naudojamas SQLite.
    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // Mėnesio formatas, naudojamas ataskaitoms.
    private static string Month(DateTime d) => d.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // SQL NULL reikšmę pakeičia nuliu.
    private static long Number(object? o) => o is null or DBNull ? 0 : Convert.ToInt64(o);

    // Patikrina kainos ribas ir konvertuoja į centus.
    private static long Price(decimal p) => p < 0 || p > 1000000m ? throw new ArgumentException("Kaina turi būti 0–1 000 000 EUR.") : Money.Cents(p);

    // Patikrina naujausią rolę ir sesijos versiją duomenų bazėje.
    private User Require(User? u, params Role[] roles)
    {
        if (u is null)
            throw new UnauthorizedAccessException("Prisijunkite.");
        var t = db.Query("SELECT Id,Name,Email,Role,SessionVersion FROM Users WHERE Id=$id", ("$id", u.Id));
        if (t.Rows.Count != 1 || Convert.ToInt64(t.Rows[0]["SessionVersion"]) != u.SessionVersion || !roles.Contains(Enum.Parse<Role>((string)t.Rows[0]["Role"])))
            throw new UnauthorizedAccessException("Neturite prieigos.");
        return ReadUser(t.Rows[0]);
    }

    // Iš DB eilutės sukuria User objektą.
    private static User ReadUser(DataRow r) => new(Convert.ToInt64(r["Id"]), (string)r["Name"], (string)r["Email"], Enum.Parse<Role>((string)r["Role"]),
    Convert.ToInt64(r["SessionVersion"]));

    // Randa naudotoją pagal ID.
    public User? GetUser(long id)
    {
        var t = db.Query("SELECT Id,Name,Email,Role,SessionVersion FROM Users WHERE Id=$id", ("$id", id));
        return t.Rows.Count == 1 ? ReadUser(t.Rows[0]) : null;
    }

    // Parenka vadybininką arba administratorių ataskaitoms.
    public User? ReportOperator()
    {
        var t = db.Query("SELECT Id,Name,Email,Role,SessionVersion FROM Users WHERE Role IN ('Manager','Admin') ORDER BY CASE WHEN Role='Manager' THEN 0 ELSE 1 END,Id LIMIT 1");
        return t.Rows.Count == 1 ? ReadUser(t.Rows[0]) : null;
    }

    // Patikrina prisijungimo duomenis.
    public User? Login(string email, string password)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length>254 || string.IsNullOrEmpty(password) || password.Length>128)
            return null;
        var t = db.Query("SELECT * FROM Users WHERE Email=$e", ("$e", email.Trim()));
        return t.Rows.Count == 1 && Passwords.Verify(password, (string)t.Rows[0]["PasswordHash"]) ? ReadUser(t.Rows[0]) : null;
    }

    // Registruojama tik kliento paskyra.
    public void Register(string name, string email, string password)
    {
        var normalized = Email(email);
        if (normalized is "admin@demo.lt" or "manager@demo.lt" or "klientas@demo.lt")
            throw new ArgumentException("Šis demonstracinis adresas rezervuotas.");
        db.Execute("INSERT INTO Users(Name,Email,PasswordHash,Role) VALUES($n,$e,$p,'Customer')", ("$n", Required(name, 120)),
        ("$e", normalized), ("$p", Passwords.Hash(password)));
    }

    // Patikrinamas senas slaptažodis ir atšaukiamos senos sesijos.
    public void ChangePassword(User u, string oldPassword, string newPassword)
    {
        u = Require(u, Role.Customer, Role.Manager, Role.Admin);
        if (!Passwords.Verify(oldPassword, (string)db.Scalar("SELECT PasswordHash FROM Users WHERE Id=$id", ("$id", u.Id))!))
            throw new ArgumentException("Senas slaptažodis neteisingas.");
        if (db.Execute("UPDATE Users SET PasswordHash=$p,SessionVersion=SessionVersion+1 WHERE Id=$id AND SessionVersion=$v",
        ("$p", Passwords.Hash(newPassword)), ("$id", u.Id), ("$v", u.SessionVersion)) != 1)
            throw new UnauthorizedAccessException();
    }

    // Padidina sesijos versiją, kad seni slapukai nebegaliotų.
    public void RevokeSessions(User u)
    {
        u = Require(u, Role.Customer, Role.Manager, Role.Admin);
        db.Execute("UPDATE Users SET SessionVersion=SessionVersion+1 WHERE Id=$id AND SessionVersion=$v", ("$id", u.Id), ("$v",
        u.SessionVersion));
    }

    // Grąžina paslaugų sąrašą; darbuotojams gali būti rodomos ir neaktyvios.
    public DataTable Services(bool includeInactive = false) => db.Query("SELECT Id,Name AS Paslauga,Description AS Aprašymas,Unit AS Vienetas,PriceCents/100.0 AS Kaina,Conditions AS Sąlygos,Active AS Aktyvi FROM Services WHERE Active=1 OR $all=1 ORDER BY Name",
    ("$all", includeInactive?1:0));

    // Įrašo administravimo veiksmą į istoriją.
    private void Audit(User u, string action) => db.Execute("INSERT INTO Audit(ActorId,Action) VALUES($u,$a)", ("$u", u.Id),
    ("$a", action));

    // Administratoriaus veiksmų istorija.
    public DataTable AuditLog(User u)
    {
        Require(u, Role.Admin);
        return db.Query("SELECT a.Id,u.Name AS Naudotojas,a.Action AS Veiksmas,a.CreatedAt AS Data FROM Audit a JOIN Users u ON u.Id=a.ActorId ORDER BY a.Id DESC LIMIT 1000");
    }

    // Vadybininkas įjungia arba išjungia paslaugą.
    public void SetServiceActive(User u, long id, bool active)
    {
        u = Require(u, Role.Manager);
        if (db.Execute("UPDATE Services SET Active=$a WHERE Id=$id", ("$a", active?1:0), ("$id", id)) != 1)
            throw new ArgumentException("Paslauga nerasta.");
        Audit(u, $"Paslauga #{id}: {(active?"įjungta":"išjungta")}");
    }

    // Vieši atsiliepimai.
    public DataTable Reviews() => db.Query("SELECT r.Id,u.Name AS Klientas,r.Rating AS Įvertinimas,r.Body AS Atsiliepimas,r.CreatedAt AS Data FROM Reviews r JOIN Users u ON u.Id=r.UserId ORDER BY r.Id DESC");

    // Vieši skelbimai.
    public DataTable Announcements() => db.Query("SELECT Id,Title AS Pavadinimas,Body AS Tekstas,CreatedAt AS Data FROM Announcements ORDER BY Id DESC");

    // Klientas pateikia įvertinimą.
    public void Review(User u, int rating, string body)
    {
        u = Require(u, Role.Customer);
        if (rating<1 || rating>5)
            throw new ArgumentException("Įvertinimas 1–5.");
        db.Execute("INSERT INTO Reviews(UserId,Rating,Body) VALUES($u,$r,$b)", ("$u", u.Id), ("$r", rating), ("$b", Required(body)));
    }

    // Klientas pateikia privatų skundą.
    public void Complaint(User u, string body)
    {
        u = Require(u, Role.Customer);
        db.Execute("INSERT INTO Complaints(UserId,Body) VALUES($u,$b)", ("$u", u.Id), ("$b", Required(body)));
    }

    // Skundų sąrašas skirtas administratoriui.
    public DataTable Complaints(User u)
    {
        Require(u, Role.Admin);
        return db.Query("SELECT c.Id,u.Name AS Klientas,u.Email,c.Body AS Skundas,c.Status AS Būsena,c.Resolution AS Sprendimas,c.CreatedAt AS Data FROM Complaints c JOIN Users u ON u.Id=c.UserId ORDER BY c.Id DESC");
    }

    // Administratorius išnagrinėja atvirą skundą.
    public void ResolveComplaint(User u, long id, string resolution)
    {
        u = Require(u, Role.Admin);
        if (db.Execute("UPDATE Complaints SET Status='Resolved',Resolution=$r WHERE Id=$id AND Status='Open'", ("$r", Required(resolution)),
        ("$id", id)) != 1)
            throw new InvalidOperationException("Skundas nerastas arba jau išnagrinėtas.");
        Audit(u, $"Išnagrinėtas skundas #{id}");
    }

    // Administratorius mato visus naudotojus, vadybininkas – klientus.
    public DataTable Users(User u)
    {
        u = Require(u, Role.Admin, Role.Manager);
        return db.Query("SELECT Id,Name AS Vardas,Email,Role AS Rolė FROM Users WHERE ($admin=1 OR Role='Customer') ORDER BY Id",
        ("$admin", u.Role == Role.Admin?1:0));
    }

    // Pakeičia rolę ir atšaukia naudotojo senas sesijas.
    public void ChangeRole(User u, long id, Role role)
    {
        u = Require(u, Role.Admin);
        if (role is not (Role.Admin or Role.Manager or Role.Customer) || u.Id == id)
            throw new ArgumentException("Negalima keisti savo rolės arba priskirti svečio rolės.");
        if (db.Execute("UPDATE Users SET Role=$r,SessionVersion=SessionVersion+1 WHERE Id=$id AND Id<>$self", ("$r", role.ToString()),
        ("$id", id), ("$self", u.Id)) != 1)
            throw new ArgumentException("Naudotojas nerastas.");
        Audit(u, $"Naudotojo #{id} rolė: {role}");
    }

    // Atnaujina paslaugos kainą ir sąlygas.
    public void UpdateService(User u, long id, decimal price, string conditions)
    {
        u = Require(u, Role.Manager);
        if (db.Execute("UPDATE Services SET PriceCents=$p,Conditions=$c WHERE Id=$id", ("$p", Price(price)), ("$c", Required(conditions)),
        ("$id", id)) != 1)
            throw new ArgumentException("Paslauga nerasta.");
        Audit(u, $"Atnaujinta paslauga #{id}");
    }

    // Vadybininkas pateikia naujos paslaugos pasiūlymą.
    public void Propose(User u, string name, string desc, string unit, decimal price, string conditions)
    {
        u = Require(u, Role.Manager);
        db.Execute("INSERT INTO Proposals(ManagerId,Name,Description,Unit,PriceCents,Conditions) VALUES($m,$n,$d,$u,$p,$c)",
        ("$m", u.Id), ("$n", Required(name, 160)), ("$d", Required(desc)), ("$u", Required(unit, 40)), ("$p", Price(price)),
        ("$c", Required(conditions)));
    }

    // Pasiūlymų matomumas priklauso nuo rolės.
    public DataTable Proposals(User u)
    {
        u = Require(u, Role.Manager, Role.Admin);
        return db.Query("SELECT p.Id,u.Name AS Vadybininkas,p.Name AS Paslauga,p.Description AS Aprašymas,p.Unit AS Vienetas,p.PriceCents/100.0 AS Kaina,p.Conditions AS Sąlygos,p.Status AS Būsena,p.Comment AS Komentaras FROM Proposals p JOIN Users u ON u.Id=p.ManagerId WHERE $a=1 OR p.ManagerId=$u ORDER BY p.Id DESC",
        ("$a", u.Role == Role.Admin?1:0), ("$u", u.Id));
    }

    // Patvirtinus pasiūlymą, transakcijoje sukuriama paslauga.
    public void DecideProposal(User u, long id, bool accept, string comment)
    {
        Require(u, Role.Admin);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var update = Database.Command(c, "UPDATE Proposals SET Status=$s,Comment=$c WHERE Id=$id AND Status='Pending'",
        ("$s", accept?"Accepted":"Rejected"), ("$c", Required(comment)), ("$id", id));
        update.Transaction = tx;
        if (update.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Pasiūlymas jau apdorotas arba nerastas.");
        if (accept)
        {
            using var insert = Database.Command(c, "INSERT INTO Services(Name,Description,Unit,PriceCents,Conditions) SELECT Name,Description,Unit,PriceCents,Conditions FROM Proposals WHERE Id=$id",
            ("$id", id));
            insert.Transaction = tx;
            insert.ExecuteNonQuery();
        }
        tx.Commit();
        Audit(u, $"Pasiūlymas #{id}: {(accept?"priimtas":"atmestas")}");
    }

    // Vadybininkas paskelbia viešą skelbimą.
    public void Announce(User u, string title, string body)
    {
        Require(u, Role.Manager);
        db.Execute("INSERT INTO Announcements(Title,Body) VALUES($t,$b)", ("$t", Required(title, 160)), ("$b", Required(body)));
    }

    // Patikrina kliento duomenis, aktyvią paslaugą ir patvirtintą kainą; įrašo užsakymą bei istoriją.
    public void PlaceOrder(User u, long serviceId, int quantity, string address, DateTime date, string notes, decimal expectedUnitPrice)
    {
        u = Require(u, Role.Customer);
        if (quantity <= 0 || quantity>1000000 || date.Date<DateTime.Today)
            throw new ArgumentException("Neteisingas kiekis arba data.");
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var cmd = Database.Command(c, "INSERT INTO Orders(UserId,ServiceId,Quantity,PriceCents,Address,RequestedDate,Notes) SELECT $u,Id,$q,PriceCents,$a,$d,$n FROM Services WHERE Id=$s AND Active=1 AND PriceCents=$expected",
        ("$u", u.Id), ("$q", quantity), ("$a", Required(address, 300)), ("$d", Day(date)), ("$n", Optional(notes)), ("$s", serviceId),
        ("$expected", Price(expectedUnitPrice)));
        cmd.Transaction = tx;
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Paslauga nepasiekiama arba kaina pasikeitė. Atnaujinkite kainą ir patvirtinkite iš naujo.");
        using var history = Database.Command(c, "INSERT INTO OrderHistory(OrderId,Status,Comment) VALUES(last_insert_rowid(),'Pending','Užsakymas pateiktas')");
        history.Transaction = tx;
        history.ExecuteNonQuery();
        tx.Commit();
    }

    // Klientas mato savo užsakymus, vadybininkas – visus.
    public DataTable Orders(User u, bool activeOnly = false)
    {
        u = Require(u, Role.Customer, Role.Manager);
        return db.Query("SELECT o.Id,u.Name AS Klientas,s.Name AS Paslauga,o.Quantity AS Kiekis,o.PriceCents*o.Quantity/100.0 AS Suma,o.Address AS Adresas,o.RequestedDate AS Data,o.Notes AS Pastabos,o.Status AS Būsena FROM Orders o JOIN Users u ON u.Id=o.UserId JOIN Services s ON s.Id=o.ServiceId WHERE ($all=1 OR o.UserId=$u) AND ($active=0 OR o.Status IN ('Pending','Confirmed','InProgress')) ORDER BY o.Id DESC",
        ("$all", u.Role == Role.Manager?1:0), ("$u", u.Id), ("$active", activeOnly?1:0));
    }

    // Užsakymo istorija pagal naudotojo prieigą.
    public DataTable History(User u, long id)
    {
        u = Require(u, Role.Customer, Role.Manager);
        return db.Query("SELECT h.Status AS Būsena,h.Comment AS Komentaras,h.CreatedAt AS Data FROM OrderHistory h JOIN Orders o ON o.Id=h.OrderId WHERE o.Id=$id AND ($all=1 OR o.UserId=$u) ORDER BY h.Id",
        ("$id", id), ("$all", u.Role == Role.Manager?1:0), ("$u", u.Id));
    }

    // Tikrina būsenos perėjimą, išsaugo istoriją ir praneša klientui.
    public void SetOrderStatus(User u, long id, string status, string comment)
    {
        u = Require(u, Role.Customer, Role.Manager);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var read = Database.Command(c, "SELECT UserId,Status FROM Orders WHERE Id=$id", ("$id", id));
        read.Transaction = tx;
        long owner;
        string old;
        using (var r = read.ExecuteReader())
        {
            if (!r.Read())
                throw new ArgumentException("Užsakymas nerastas.");
            owner = r.GetInt64(0);
            old = r.GetString(1);
        }
        if (u.Role == Role.Customer && (owner != u.Id || status != "Cancelled" || old is not ("Pending" or "Confirmed")))
            throw new UnauthorizedAccessException("Negalite nutraukti šio užsakymo.");
        if (!OrderRules.CanTransition(old, status))
            throw new InvalidOperationException("Neleistinas būsenos pakeitimas.");
        using var cmd = Database.Command(c, "UPDATE Orders SET Status=$s,CompletedAt=CASE WHEN $s='Completed' THEN $date ELSE CompletedAt END WHERE Id=$id AND Status=$old",
        ("$s", status), ("$id", id), ("$old", old), ("$date", Day(DateTime.Today)));
        cmd.Transaction = tx;
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Būsena pasikeitė, atnaujinkite sąrašą.");
        using var h = Database.Command(c, "INSERT INTO OrderHistory(OrderId,Status,Comment) VALUES($id,$s,$c)", ("$id", id),
        ("$s", status), ("$c", Optional(comment)));
        h.Transaction = tx;
        h.ExecuteNonQuery();
        if (u.Role == Role.Manager)
        {
            using var msg = Database.Command(c, "INSERT INTO Messages(CustomerId,SenderId,Body) VALUES($c,$u,$b)", ("$c", owner),
            ("$u", u.Id), ("$b", $"Užsakymas #{id}: {OrderRules.Lithuanian(status)}. {Optional(comment)}"));
            msg.Transaction = tx;
            msg.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // Grąžina konkretaus kliento pokalbį.
    public DataTable Messages(User u, long customerId)
    {
        u = Require(u, Role.Customer, Role.Manager);
        if (u.Role == Role.Customer && customerId != u.Id)
            throw new UnauthorizedAccessException();
        if (Number(db.Scalar("SELECT COUNT(*) FROM Users WHERE Id=$id AND Role='Customer'", ("$id", customerId))) != 1)
            throw new ArgumentException("Klientas nerastas.");
        return db.Query("SELECT m.Id,s.Name AS Siuntėjas,m.Body AS Žinutė,m.CreatedAt AS Data FROM Messages m JOIN Users s ON s.Id=m.SenderId WHERE m.CustomerId=$c ORDER BY m.Id",
        ("$c", customerId));
    }

    // Įrašo žinutę tik leidžiamame pokalbyje.
    public void SendMessage(User u, long customerId, string body)
    {
        u = Require(u, Role.Customer, Role.Manager);
        if (u.Role == Role.Customer && customerId != u.Id)
            throw new UnauthorizedAccessException();
        if (Number(db.Scalar("SELECT COUNT(*) FROM Users WHERE Id=$id AND Role='Customer'", ("$id", customerId))) != 1)
            throw new ArgumentException("Klientas nerastas.");
        db.Execute("INSERT INTO Messages(CustomerId,SenderId,Body) VALUES($c,$u,$b)", ("$c", customerId), ("$u", u.Id), ("$b",
        Required(body)));
    }

    // Įrašo išlaidas, jeigu mėnesio ataskaita neuždaryta.
    public void AddExpense(User u, string desc, decimal value, DateTime date)
    {
        Require(u, Role.Manager);
        if (date.Year<2000 || date.Date>DateTime.Today)
            throw new ArgumentException("Neteisinga išlaidų data.");
        if (db.Execute("INSERT INTO Expenses(Description,Cents,ExpenseDate) SELECT $d,$v,$t WHERE NOT EXISTS(SELECT 1 FROM Reports WHERE Month=$m)",
        ("$d", Required(desc)), ("$v", Price(value)), ("$t", Day(date)), ("$m", Month(date))) != 1)
            throw new InvalidOperationException("Mėnesio ataskaita jau uždaryta; papildomos išlaidos neįrašytos.");
    }

    // Išlaidų sąrašas darbuotojams.
    public DataTable Expenses(User u)
    {
        Require(u, Role.Admin, Role.Manager);
        return db.Query("SELECT Id,Description AS Aprašymas,Cents/100.0 AS Suma,ExpenseDate AS Data FROM Expenses ORDER BY Id DESC");
    }

    // Išsaugotų mėnesinių ataskaitų sąrašas.
    public DataTable Reports(User u)
    {
        Require(u, Role.Admin, Role.Manager);
        return db.Query("SELECT Month AS Mėnuo,Revenue/100.0 AS Pajamos,Expenses/100.0 AS Išlaidos,Tax/100.0 AS Mokestis,Profit/100.0 AS Pelnas,TaxRate AS Tarifas,SendState AS Siuntimas,SentAt AS Išsiųsta FROM Reports ORDER BY Month DESC");
    }

    // A closed month's report is a snapshot, not an editable live query.

    // Suskaičiuoja įvykdytų užsakymų pajamas ir išlaidas; išsaugo nekintančią suvestinę.
    public MonthlyReport GenerateReport(User u, DateTime month, decimal rate)
    {
        Require(u, Role.Manager, Role.Admin);
        if (month.Year<2000 || month.Date >= new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1))
            throw new ArgumentException("Pasirinkite pasibaigusį mėnesį nuo 2000 m.");
        string m = Month(month);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var existing = Database.Command(c, "SELECT Revenue,Expenses,Tax,Profit,TaxRate FROM Reports WHERE Month=$m", ("$m",
        m));
        existing.Transaction = tx;
        MonthlyReport? saved = null;
        using (var reader = existing.ExecuteReader())
            if (reader.Read())
            saved = new(m, reader.GetInt64(0), reader.GetInt64(1),
        reader.GetInt64(2), reader.GetInt64(3), decimal.Parse(reader.GetString(4), CultureInfo.InvariantCulture));
        if (saved is not null)
        {
            tx.Commit();
            return saved;
        }
        long Sum(string sql)
        {
            using var cmd = Database.Command(c, sql, ("$m", m));
            cmd.Transaction = tx;
            return Number(cmd.ExecuteScalar());
        }
        var r = Money.Report(m, Sum("SELECT COALESCE(SUM(Quantity*PriceCents),0) FROM Orders WHERE Status='Completed' AND substr(CompletedAt,1,7)=$m"),
        Sum("SELECT COALESCE(SUM(Cents),0) FROM Expenses WHERE substr(ExpenseDate,1,7)=$m"), rate);
        using var insert = Database.Command(c, "INSERT INTO Reports(Month,Revenue,Expenses,Tax,Profit,TaxRate) VALUES($m,$r,$e,$t,$p,$rate)",
        ("$m", m), ("$r", r.Revenue), ("$e", r.Expenses), ("$t", r.Tax), ("$p", r.Profit), ("$rate", rate.ToString(CultureInfo.InvariantCulture)));
        insert.Transaction = tx;
        insert.ExecuteNonQuery();
        tx.Commit();
        return r;
    }

    // Einamojo mėnesio tarifas.
    public decimal TaxRate(User u) => TaxRateFor(u, DateTime.Today);

    // Randa tarifą, galiojantį nurodytam mėnesiui.
    public decimal TaxRateFor(User u, DateTime month)
    {
        Require(u, Role.Admin, Role.Manager);
        var rate = db.Scalar("SELECT Rate FROM TaxRates WHERE Month<=$m ORDER BY Month DESC LIMIT 1", ("$m", Month(month))) as string;
        return decimal.Parse(rate ?? "0.15", CultureInfo.InvariantCulture);
    }

    // Nustato einamojo mėnesio tarifą.
    public void SetTaxRate(User u, decimal rate)
    {
        u = Require(u, Role.Admin, Role.Manager);
        if (rate<0 || rate>1)
            throw new ArgumentException("Tarifas turi būti 0–100 %.");
        db.Execute("INSERT INTO TaxRates(Month,Rate) VALUES($m,$r) ON CONFLICT(Month) DO UPDATE SET Rate=excluded.Rate", ("$m",
        Month(DateTime.Today)), ("$r", rate.ToString(CultureInfo.InvariantCulture)));
        Audit(u, "Atnaujintas einamojo mėnesio mokesčio tarifas");
    }

    // Surenka mėnesius, kuriems reikia ataskaitų.
    public IReadOnlyList<DateTime> ReportMonths(User u)
    {
        Require(u, Role.Admin, Role.Manager);
        var prior = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        var first = db.Scalar("SELECT MIN(M) FROM (SELECT substr(CompletedAt,1,7) AS M FROM Orders WHERE Status='Completed' UNION ALL SELECT substr(ExpenseDate,1,7) FROM Expenses UNION ALL SELECT Month FROM Reports)") as string;
        var start = DateTime.TryParseExact(first, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d<prior?d:prior;
        var result = new List<DateTime>();
        for (var m = start;m <= prior;m = m.AddMonths(1))
            result.Add(m);
        return result;
    }

    // SMTP siuntimas; siuntimo būsena saugoma DB.
    public async Task<bool> SendReportAsync(User u, MonthlyReport r)
    {
        Require(u, Role.Manager, Role.Admin);
        string? host = Environment.GetEnvironmentVariable("KOM_SMTP_HOST"), from = Environment.GetEnvironmentVariable("KOM_SMTP_FROM"),
        to = Environment.GetEnvironmentVariable("KOM_ADMIN_EMAIL");
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
            throw new InvalidOperationException("SMTP nesukonfigūruotas. Ataskaita išsaugota SQLite.");
        var port = int.TryParse(Environment.GetEnvironmentVariable("KOM_SMTP_PORT"), out var n)?n:587;
        using var smtp = new SmtpClient(host, port)
        {
            EnableSsl = true, Timeout = 30000
        };
        var username = Environment.GetEnvironmentVariable("KOM_SMTP_USER");
        if (!string.IsNullOrWhiteSpace(username))
            smtp.Credentials = new NetworkCredential(username, Environment.GetEnvironmentVariable("KOM_SMTP_PASSWORD"));
        using var msg = new MailMessage(from, to, $"Komunalinės paslaugos – {r.Month}", r.ToDocument());
        // Atomic claim: a crash or ambiguous SMTP failure requires human review, never automatic duplicate delivery.
        if (db.Execute("UPDATE Reports SET SendState='Sending' WHERE Month=$m AND SendState='Pending' AND SentAt IS NULL", ("$m",
        r.Month)) != 1)
            return false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await smtp.SendMailAsync(msg, timeout.Token);
            db.Execute("UPDATE Reports SET SentAt=CURRENT_TIMESTAMP,SendState='Sent' WHERE Month=$m", ("$m", r.Month));
            return true;
        }
        catch
        {
            db.Execute("UPDATE Reports SET SendState='NeedsReview' WHERE Month=$m AND SendState='Sending'", ("$m", r.Month));
            throw;
        }
    }

    // Administratorius po patikros leidžia pakartotinai siųsti.
    public void ResetReportDelivery(User u, string month)
    {
        u = Require(u, Role.Admin);
        if (db.Execute("UPDATE Reports SET SendState='Pending' WHERE Month=$m AND SendState='NeedsReview' AND SentAt IS NULL",
        ("$m", Required(month, 7))) != 1)
            throw new InvalidOperationException("Ataskaita nelaukia siuntimo patikros.");
        Audit(u, $"Leistas pakartotinis ataskaitos {month} siuntimas");
    }
}
