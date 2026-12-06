using System.Data;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using System.Net;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Komunalines.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Data.Sqlite;
// 1. Sukuriamas ASP.NET Core serveris ir duomenų bazė.
var builder = WebApplication.CreateBuilder(args);
bool demo = Environment.GetEnvironmentVariable("KOM_DEMO") == "1";
if (demo)
    builder.WebHost.UseUrls("http://localhost:5080");
var db = new Database(Environment.GetEnvironmentVariable("KOM_DB_PATH") ?? Path.Combine(builder.Environment.ContentRootPath,
"App_Data", "komunalines.db"));
db.Initialize(demo, Environment.GetEnvironmentVariable("KOM_ADMIN_LOGIN"), Environment.GetEnvironmentVariable("KOM_ADMIN_PASSWORD"));
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 65536);
// 2. Ribojami prisijungimo ir registracijos bandymai.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("auth", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "unknown",
    _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
    }));
});
// 3. Registruojami servisai, kuriuos ASP.NET Core perduoda API metodams.
builder.Services.AddSingleton(db);
builder.Services.AddSingleton<Portal>();
builder.Services.AddHostedService<MonthlyWorker>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// 4. Autentifikacija naudojant sesijos slapuką.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "Komunalines.Session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = demo ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = false;
    o.Events.OnValidatePrincipal = async ctx =>
    {
        var p = ctx.HttpContext.RequestServices.GetRequiredService<Portal>();
        if (ctx.Principal is null || !long.TryParse(ctx.Principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) || !long.TryParse(ctx.Principal.FindFirstValue("sv"),
        out var version) || p.GetUser(id) is not User u || u.SessionVersion != version)
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync();
        }
    };
    o.Events.OnRedirectToLogin = ctx =>
    {
        ctx.Response.StatusCode = 401;
        return Task.CompletedTask;
    };
    o.Events.OnRedirectToAccessDenied = ctx =>
    {
        ctx.Response.StatusCode = 403;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
// 5. HTTP užklausų apdorojimo grandinė.
var app = builder.Build();
if (!demo)
    app.UseHsts();
app.Use(async (ctx, next) =>
{
    if (demo && (ctx.Connection.RemoteIpAddress is not IPAddress ip || !IPAddress.IsLoopback(ip)))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    if (!demo && !ctx.Request.IsHttps)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsync("HTTPS required.");
        return;
    }
    await next();
});
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.Headers["Cache-Control"] = "no-store";
        // A custom header plus SameSite cookies and no cross-origin permission prevents cross-site form posts.
        if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Portal-Request"] != "1")
        {
            ctx.Response.StatusCode = 403;
            return;
        }
    }
    try
    {
        await next();
    }
    catch (Exception ex) when(!ctx.Response.HasStarted)
    {
        var (status, message) = ex switch
        {
            UnauthorizedAccessException => (403, "Neturite prieigos arba turite prisijungti."),
            ArgumentException or FormatException or OverflowException or InvalidOperationException => (400, ex.Message),
            BadHttpRequestException bad => (bad.StatusCode, "Neteisinga užklausa."),
            SqliteException
            {
                SqliteErrorCode:19
            }
            => (409, "Duomenų konfliktas. Patikrinkite, ar įrašas jau egzistuoja."),
            _ => (500, "Serverio klaida. Patikrinkite serverio konsolę.")
        };
        if (status == 500)
            app.Logger.LogError(ex, "API error");
        ctx.Response.StatusCode = status;
        await ctx.Response.WriteAsJsonAsync(new
        {
            error = message
        });
    }
});
// 6. Statiniai failai, maršrutai ir prieigos kontrolė.
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
// 7. Vieši API maršrutai.
var api = app.MapGroup("/api");
api.MapGet("/me", (HttpContext c, Portal p) => Results.Ok(new
{
    user = Current(c, p)
}));
api.MapPost("/login", async (LoginRequest r, HttpContext c, Portal p) =>
{
    var u = p.Login(r.Email, r.Password);
    if (u is null)
        return Results.Json(new
    {
        error = "Neteisingas el. paštas arba slaptažodis."
    }, statusCode:401);
    await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()), new Claim("sv", u.SessionVersion.ToString())
    }, CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Ok(u);
}).RequireRateLimiting("auth");
api.MapPost("/register", (RegisterRequest r, Portal p) =>
{
    p.Register(r.Name, r.Email, r.Password);
    return Results.Ok();
}).RequireRateLimiting("auth");
api.MapPost("/logout", async (HttpContext c, Portal p) =>
{
    if (Current(c, p) is User u)
        p.RevokeSessions(u);
    await c.SignOutAsync();
    return Results.Ok();
});
api.MapGet("/services", (HttpContext c, Portal p) => Rows(p.Services(Current(c, p)?.Role is Role.Admin or Role.Manager)));
api.MapGet("/reviews", (Portal p) => Rows(p.Reviews()));
api.MapGet("/announcements", (Portal p) => Rows(p.Announcements()));
// 8. API maršrutai, kuriems būtinas prisijungimas.
var secured = api.MapGroup("").RequireAuthorization();
secured.MapPost("/password", async (PasswordRequest r, HttpContext c, Portal p) =>
{
    p.ChangePassword(Need(c, p), r.OldPassword, r.NewPassword);
    await c.SignOutAsync();
    return Results.Ok();
}).RequireRateLimiting("auth");
secured.MapGet("/users", (HttpContext c, Portal p) => Rows(p.Users(Need(c, p))));
secured.MapPost("/users/{id:long}/role", (long id, RoleRequest r, HttpContext c, Portal p) =>
{
    p.ChangeRole(Need(c, p), id, r.Role);
    return Results.Ok();
});
secured.MapPost("/services/{id:long}", (long id, ServiceUpdate r, HttpContext c, Portal p) =>
{
    p.UpdateService(Need(c, p), id, r.Price ?? throw new ArgumentException("Nurodykite kainą."), r.Conditions);
    return Results.Ok();
});
secured.MapPost("/services/{id:long}/active", (long id, ActiveRequest r, HttpContext c, Portal p) =>
{
    p.SetServiceActive(Need(c, p), id, r.Active ?? throw new ArgumentException("Nurodykite prieinamumą."));
    return Results.Ok();
});
secured.MapGet("/audit", (HttpContext c, Portal p) => Rows(p.AuditLog(Need(c, p))));
secured.MapGet("/proposals", (HttpContext c, Portal p) => Rows(p.Proposals(Need(c, p))));
secured.MapPost("/proposals", (ProposalRequest r, HttpContext c, Portal p) =>
{
    p.Propose(Need(c, p), r.Name, r.Description, r.Unit, r.Price ?? throw new ArgumentException("Nurodykite kainą."), r.Conditions);
    return Results.Ok();
});
secured.MapPost("/proposals/{id:long}/decision", (long id, DecisionRequest r, HttpContext c, Portal p) =>
{
    p.DecideProposal(Need(c, p), id, r.Accept ?? throw new ArgumentException("Nurodykite sprendimą."), r.Comment);
    return Results.Ok();
});
secured.MapGet("/orders", (bool? active, HttpContext c, Portal p) => Rows(p.Orders(Need(c, p), active ?? false)));
secured.MapPost("/orders", (OrderRequest r, HttpContext c, Portal p) =>
{
    p.PlaceOrder(Need(c, p), r.ServiceId, r.Quantity, r.Address, r.Date, r.Notes ?? "", r.ExpectedUnitPrice ?? throw new ArgumentException("Patvirtinkite vieneto kainą."));
    return Results.Ok();
});
secured.MapGet("/orders/{id:long}/history", (long id, HttpContext c, Portal p) => Rows(p.History(Need(c, p), id)));
secured.MapPost("/orders/{id:long}/status", (long id, StatusRequest r, HttpContext c, Portal p) =>
{
    p.SetOrderStatus(Need(c, p), id, r.Status, r.Comment ?? "");
    return Results.Ok();
});
secured.MapPost("/reviews", (ReviewRequest r, HttpContext c, Portal p) =>
{
    p.Review(Need(c, p), r.Rating, r.Body);
    return Results.Ok();
});
secured.MapGet("/complaints", (HttpContext c, Portal p) => Rows(p.Complaints(Need(c, p))));
secured.MapPost("/complaints", (BodyRequest r, HttpContext c, Portal p) =>
{
    p.Complaint(Need(c, p), r.Body);
    return Results.Ok();
});
secured.MapPost("/complaints/{id:long}/resolve", (long id, ResolutionRequest r, HttpContext c, Portal p) =>
{
    p.ResolveComplaint(Need(c, p), id, r.Resolution);
    return Results.Ok();
});
// SSE: atidarytas HTTP srautas siunčia atnaujintas žinutes.
secured.MapGet("/messages/{id:long}/stream", async (long id, HttpContext c, Portal p) =>
{
    var u = Need(c, p);
    p.Messages(u, id);

    // Authorize before response starts.
    c.Response.ContentType = "text/event-stream";
    c.Response.Headers["X-Accel-Buffering"] = "no";
    long last = -1;
    var until = DateTime.UtcNow.AddMinutes(2);
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
    try
    {
        do
        {
            var current = Current(c, p);
            if (current is null || current.SessionVersion != u.SessionVersion || current.Role != u.Role)
                break;
            var rows = p.Messages(current, id);
            long max = rows.Rows.Count == 0?0:Convert.ToInt64(rows.Rows[rows.Rows.Count-1]["Id"]);
            if (max != last)
            {
                last = max;
                await c.Response.WriteAsync("data: "+JsonSerializer.Serialize(RowData(rows))+"\n\n", c.RequestAborted);
            }
            else await c.Response.WriteAsync(": heartbeat\n\n", c.RequestAborted);
            await c.Response.Body.FlushAsync(c.RequestAborted);
        }
        while (DateTime.UtcNow<until && await timer.WaitForNextTickAsync(c.RequestAborted));
    }
    catch (OperationCanceledException) when(c.RequestAborted.IsCancellationRequested)
    {
    }
    catch (UnauthorizedAccessException)
    {
    }
    catch (ArgumentException)
    {
    }
});
secured.MapGet("/messages/{id:long}", (long id, HttpContext c, Portal p) => Rows(p.Messages(Need(c, p), id)));
secured.MapPost("/messages/{id:long}", (long id, BodyRequest r, HttpContext c, Portal p) =>
{
    p.SendMessage(Need(c, p), id, r.Body);
    return Results.Ok();
});
secured.MapPost("/announcements", (AnnouncementRequest r, HttpContext c, Portal p) =>
{
    p.Announce(Need(c, p), r.Title, r.Body);
    return Results.Ok();
});
// Finansų API.
secured.MapGet("/expenses", (HttpContext c, Portal p) => Rows(p.Expenses(Need(c, p))));
secured.MapPost("/expenses", (ExpenseRequest r, HttpContext c, Portal p) =>
{
    p.AddExpense(Need(c, p), r.Description, r.Value ?? throw new ArgumentException("Nurodykite sumą."), r.Date);
    return Results.Ok();
});
secured.MapGet("/reports", (HttpContext c, Portal p) => Rows(p.Reports(Need(c, p))));
secured.MapGet("/tax", (HttpContext c, Portal p) => Results.Ok(new
{
    rate = p.TaxRate(Need(c, p))*100
}));
secured.MapPost("/tax", (TaxRequest r, HttpContext c, Portal p) =>
{
    p.SetTaxRate(Manager(c, p), (r.Rate ?? throw new ArgumentException("Nurodykite tarifą."))/100);
    return Results.Ok();
});
secured.MapPost("/reports", async (ReportRequest r, HttpContext c, Portal p) =>
{
    var u = Manager(c, p);
    var report = p.GenerateReport(u, r.Month, p.TaxRateFor(u, r.Month));
    if (r.Send)
    {
        try
        {
            bool sent = await p.SendReportAsync(u, report);
            return Results.Ok(new
            {
                report, message = sent?"Ataskaita išsiųsta.":"Ataskaita jau išsiųsta, siunčiama arba laukia patikros."
            });
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "SMTP");
            return Results.Ok(new
            {
                report, message = "Ataskaita išsaugota, tačiau el. laiškas neišsiųstas. Patikrinkite SMTP nustatymus."
            });
        }
    }
    return Results.Ok(new
    {
        report, message = "Ataskaita išsaugota."
    });
});
secured.MapPost("/reports/{month}/retry", (string month, HttpContext c, Portal p) =>
{
    p.ResetReportDelivery(Need(c, p), month);
    return Results.Ok();
});
// 9. Serveris pradedamas vykdyti.
app.Run();
// Pagal slapuko duomenis randa galiojančią sesiją.
static User? Current(HttpContext c, Portal p) => long.TryParse(c.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && long.TryParse(c.User.FindFirstValue("sv"),
out var version) && p.GetUser(id) is User u && u.SessionVersion == version?u:null;
// Reikalauja galiojančio naudotojo.
static User Need(HttpContext c, Portal p) => Current(c, p) ?? throw new UnauthorizedAccessException();
// Reikalauja vadybininko rolės.
static User Manager(HttpContext c, Portal p)
{
    var u = Need(c, p);
    return u.Role == Role.Manager?u:throw new UnauthorizedAccessException();
}
// DataTable paverčia JSON serializuojamu objektų masyvu.
static object RowData(DataTable t) => t.Rows.Cast<DataRow>().Select(r => t.Columns.Cast<DataColumn>().ToDictionary(col => col.ColumnName,
col => r[col] is DBNull?null:r[col])).ToArray();
static IResult Rows(DataTable t) => Results.Ok(RowData(t));
// 10. JSON užklausų duomenų modeliai.
record LoginRequest(string Email, string Password);
record RegisterRequest(string Name, string Email, string Password);
record PasswordRequest(string OldPassword, string NewPassword);
record RoleRequest(Role Role);
record ServiceUpdate(decimal? Price, string Conditions);
record ProposalRequest(string Name, string Description, string Unit, decimal? Price, string Conditions);
record DecisionRequest(bool? Accept, string Comment);
record OrderRequest(long ServiceId, int Quantity, string Address, DateTime Date, string? Notes, decimal? ExpectedUnitPrice);
record ActiveRequest(bool? Active);
record ResolutionRequest(string Resolution);
record StatusRequest(string Status, string? Comment);
record ReviewRequest(int Rating, string Body);
record BodyRequest(string Body);
record AnnouncementRequest(string Title, string Body);
record ExpenseRequest(string Description, decimal? Value, DateTime Date);
record TaxRequest(decimal? Rate);
record ReportRequest(DateTime Month, bool Send);
