using System.Data;
using Microsoft.Data.Sqlite;
namespace Komunalines.Core;
public sealed class Database
{

    // Ryšio su SQLite nustatymai.
    private readonly string connectionString;

    // Paruošiamas absoliutus DB failo kelias.
    public Database(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = full, ForeignKeys = true, DefaultTimeout = 5
        }.ToString();
    }

    // Atidaromas ryšys su duomenų baze.
    public SqliteConnection Open()
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        return c;
    }

    // SQL parametrai perduodami atskirai nuo užklausos teksto.
    public static SqliteCommand Command(SqliteConnection c, string sql, params (string Key, object? Value)[] parameters)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (key, value) in parameters)
            cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }

    // Vykdo INSERT, UPDATE, DELETE arba kitą SQL komandą.
    public int Execute(string sql, params (string, object?)[] p)
    {
        using var c = Open();
        using var cmd = Command(c, sql, p);
        return cmd.ExecuteNonQuery();
    }

    // Grąžina vieną reikšmę iš SQL užklausos.
    public object? Scalar(string sql, params (string, object?)[] p)
    {
        using var c = Open();
        using var cmd = Command(c, sql, p);
        return cmd.ExecuteScalar();
    }

    // Užkrauna SELECT rezultatą į DataTable.
    public DataTable Query(string sql, params (string, object?)[] p)
    {
        using var c = Open();
        using var cmd = Command(c, sql, p);
        using var reader = cmd.ExecuteReader();
        var t = new DataTable();
        t.Load(reader);
        return t;
    }

    // Sukuria lenteles, atnaujina seną schemą ir prireikus įrašo pradinius duomenis.
    public void Initialize(bool demo = false, string? adminEmail = null, string? adminPassword = null)
    {
        Execute(Schema);
        // Idempotent migration from V1. Startup is intended for a single server instance.
        AddColumn("Users", "SessionVersion", "INTEGER NOT NULL DEFAULT 0");
        AddColumn("Services", "Active", "INTEGER NOT NULL DEFAULT 1");
        AddColumn("Complaints", "Status", "TEXT NOT NULL DEFAULT 'Open'");
        AddColumn("Complaints", "Resolution", "TEXT NOT NULL DEFAULT ''");
        AddColumn("Reports", "SendState", "TEXT NOT NULL DEFAULT 'Pending'");
        Execute("UPDATE Reports SET SendState='Sent' WHERE SentAt IS NOT NULL AND SendState='Pending'");
        Execute("UPDATE Reports SET SendState='NeedsReview' WHERE SendState='Sending'");
        Execute("INSERT OR IGNORE INTO TaxRates(Month,Rate) SELECT strftime('%Y-%m','now','localtime'),Value FROM Settings WHERE Key='taxRate' AND NOT EXISTS(SELECT 1 FROM TaxRates)");
        if (!demo)
        {
            var existing = Query("SELECT Email,PasswordHash FROM Users WHERE Email IN ('admin@demo.lt','manager@demo.lt','klientas@demo.lt')");
            foreach (DataRow row in existing.Rows)
            {
                var email = (string)row["Email"];
                string known = email == "admin@demo.lt" ? "Admin123!" : email == "manager@demo.lt" ? "Manager123!" : "Klientas123!";
                if (Passwords.Verify(known, (string)row["PasswordHash"]))
                    throw new InvalidOperationException("V1 demonstracinė paskyra turi žinomą slaptažodį. Naudokite naują DB arba pakeiskite visus demonstracinius slaptažodžius vietinėje aplinkoje.");
            }
        }
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var check = Command(c, "SELECT COUNT(*) FROM Settings WHERE Key='seeded'");
        check.Transaction = tx;
        bool seeded = Convert.ToInt64(check.ExecuteScalar()) != 0;
        if (seeded)
        {
            using var count = Command(c, "SELECT COUNT(*) FROM Users WHERE Role='Admin'");
            count.Transaction = tx;
            if (Convert.ToInt64(count.ExecuteScalar()) == 0)
            {
                if (string.IsNullOrWhiteSpace(adminEmail) || string.IsNullOrWhiteSpace(adminPassword) || adminPassword.Length < 12)
                    throw new InvalidOperationException("Nėra administratoriaus. Nustatykite KOM_ADMIN_LOGIN ir KOM_ADMIN_PASSWORD (12–128 simbolių).");
                using var create = Command(c, "INSERT INTO Users(Name,Email,Role,PasswordHash) VALUES('Administratorius',$e,'Admin',$p)",
                ("$e", new System.Net.Mail.MailAddress(adminEmail).Address.ToLowerInvariant()), ("$p", Passwords.Hash(adminPassword)));
                create.Transaction = tx;
                create.ExecuteNonQuery();
            }
            tx.Commit();
            return;
        }
        void Insert(string sql, params (string, object?)[] p)
        {
            using var cmd = Command(c, sql, p);
            cmd.Transaction = tx;
            cmd.ExecuteNonQuery();
        }
        if (demo)
        {
            foreach (var u in new[]
            {
                ("Administratorius", "admin@demo.lt", "Admin", "Admin123!"), ("Vadybininkas", "manager@demo.lt", "Manager", "Manager123!"),
                ("Klientas", "klientas@demo.lt", "Customer", "Klientas123!")
            })
                Insert("INSERT INTO Users(Name,Email,Role,PasswordHash) VALUES($n,$e,$r,$p)", ("$n", u.Item1), ("$e", u.Item2), ("$r",
            u.Item3), ("$p", Passwords.Hash(u.Item4)));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(adminEmail) || string.IsNullOrWhiteSpace(adminPassword) || adminPassword.Length < 12)
                throw new InvalidOperationException("Nustatykite KOM_ADMIN_LOGIN ir KOM_ADMIN_PASSWORD (12–128 simbolių) arba paleiskite vietinį demonstracinį režimą.");
            Insert("INSERT INTO Users(Name,Email,Role,PasswordHash) VALUES('Administratorius',$e,'Admin',$p)", ("$e", new System.Net.Mail.MailAddress(adminEmail).Address.ToLowerInvariant()),
            ("$p", Passwords.Hash(adminPassword)));
        }
        foreach (var s in new[]
        {
            ("Atliekų išvežimas ir tvarkymas", "Atliekų surinkimas ir išvežimas", "užsakymas", 3500), ("Mechanizmų nuoma", "Technikos nuoma pagal valandas",
            "val.", 4500), ("Biotualetų nuoma", "Biotualeto nuoma pagal dienas", "d.", 1800), ("Nuosavo tualeto vienkartinis valymas",
            "Vienkartinis valymas", "vnt.", 3000), ("Vejos šienavimas ir aplinkos tvarkymas", "Vejos priežiūra", "m²", 25), ("Daugiabučių laiptinių priežiūra",
            "Laiptinės valymas", "kartas", 2500), ("Gatvės apšvietimo eksploatavimas", "Apšvietimo priežiūra", "val.", 4000), ("Vienkartinis kapaviečių tvarkymas",
            "Kapavietės sutvarkymas", "vnt.", 3500)
        })
            Insert("INSERT INTO Services(Name,Description,Unit,PriceCents,Conditions) VALUES($n,$d,$u,$p,'Suderinama su vadybininku')",
        ("$n", s.Item1), ("$d", s.Item2), ("$u", s.Item3), ("$p", s.Item4));
        Insert("INSERT INTO Announcements(Title,Body) VALUES('Sveiki atvykę','Nestandartinius poreikius galite pateikti žinute vadybininkui.')");
        Insert("INSERT INTO Settings(Key,Value) VALUES('seeded','1'),('taxRate','0.15')");
        tx.Commit();
    }

    // Prideda stulpelį tik tada, kai jo dar nėra.
    private void AddColumn(string table, string column, string definition)
    {
        long count = Convert.ToInt64(Scalar(
        "SELECT COUNT(*) FROM pragma_table_info($table) WHERE name = $column",
        ("$table", table),
        ("$column", column)));
        if (count == 0)
        {
            Execute($"ALTER TABLE {table} ADD COLUMN {column} {definition}");
        }
    }

    // Pradinė SQL schema. Papildomi stulpeliai pridedami Initialize metode.
    public const string Schema = """
    CREATE TABLE IF NOT EXISTS Settings(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS Users(Id INTEGER PRIMARY KEY,Name TEXT NOT NULL,Email TEXT NOT NULL UNIQUE COLLATE NOCASE,Role TEXT NOT NULL CHECK(Role IN ('Customer','Manager','Admin')),PasswordHash TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS Services(Id INTEGER PRIMARY KEY,Name TEXT NOT NULL,Description TEXT NOT NULL,Unit TEXT NOT NULL,PriceCents INTEGER NOT NULL CHECK(PriceCents>=0),Conditions TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS Orders(Id INTEGER PRIMARY KEY,UserId INTEGER NOT NULL REFERENCES Users(Id),ServiceId INTEGER NOT NULL REFERENCES Services(Id),Quantity INTEGER NOT NULL CHECK(Quantity>0),PriceCents INTEGER NOT NULL CHECK(PriceCents>=0),Address TEXT NOT NULL,RequestedDate TEXT NOT NULL,Notes TEXT NOT NULL,Status TEXT NOT NULL DEFAULT 'Pending' CHECK(Status IN ('Pending','Confirmed','InProgress','Completed','Cancelled','Rejected')),CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,CompletedAt TEXT);
    CREATE TABLE IF NOT EXISTS OrderHistory(Id INTEGER PRIMARY KEY,OrderId INTEGER NOT NULL REFERENCES Orders(Id),Status TEXT NOT NULL,Comment TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
    CREATE TABLE IF NOT EXISTS Reviews(Id INTEGER PRIMARY KEY,UserId INTEGER NOT NULL REFERENCES Users(Id),Rating INTEGER NOT NULL CHECK(Rating BETWEEN 1 AND 5),Body TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
    CREATE TABLE IF NOT EXISTS Complaints(Id INTEGER PRIMARY KEY,UserId INTEGER NOT NULL REFERENCES Users(Id),Body TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
    CREATE TABLE IF NOT EXISTS Messages(Id INTEGER PRIMARY KEY,CustomerId INTEGER NOT NULL REFERENCES Users(Id),SenderId INTEGER NOT NULL REFERENCES Users(Id),Body TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
    CREATE TABLE IF NOT EXISTS Announcements(Id INTEGER PRIMARY KEY,Title TEXT NOT NULL,Body TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
    CREATE TABLE IF NOT EXISTS Proposals(Id INTEGER PRIMARY KEY,ManagerId INTEGER NOT NULL REFERENCES Users(Id),Name TEXT NOT NULL,Description TEXT NOT NULL,Unit TEXT NOT NULL,PriceCents INTEGER NOT NULL CHECK(PriceCents>=0),Conditions TEXT NOT NULL,Status TEXT NOT NULL DEFAULT 'Pending' CHECK(Status IN ('Pending','Accepted','Rejected')),Comment TEXT NOT NULL DEFAULT '',CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
    CREATE TABLE IF NOT EXISTS Expenses(Id INTEGER PRIMARY KEY,Description TEXT NOT NULL,Cents INTEGER NOT NULL CHECK(Cents>=0),ExpenseDate TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS Reports(Month TEXT PRIMARY KEY,Revenue INTEGER NOT NULL,Expenses INTEGER NOT NULL,Tax INTEGER NOT NULL,Profit INTEGER NOT NULL,TaxRate TEXT NOT NULL,SentAt TEXT);
    CREATE TABLE IF NOT EXISTS TaxRates(Month TEXT PRIMARY KEY,Rate TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS Audit(Id INTEGER PRIMARY KEY,ActorId INTEGER NOT NULL REFERENCES Users(Id),Action TEXT NOT NULL,CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
    CREATE INDEX IF NOT EXISTS IX_Orders_User ON Orders(UserId);
    CREATE INDEX IF NOT EXISTS IX_Messages_Customer ON Messages(CustomerId);
    """;
}
