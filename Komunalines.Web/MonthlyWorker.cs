using Komunalines.Core;
// Runs on the server. Closed reports are immutable and failed SMTP deliveries need review.
public sealed class MonthlyWorker(Portal portal, ILogger<MonthlyWorker> log):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Užduotis vykdoma serverio fone; patikra kartojama kas valandą.
        await Task.Yield();
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    // Parenkamas darbuotojas ataskaitoms generuoti.
                    var u = portal.ReportOperator();
                    if (u is null)
                        continue;
                    foreach (var month in portal.ReportMonths(u))
                    {
                        if (stoppingToken.IsCancellationRequested)
                            return;
                        try
                        {
                            // Ataskaita generuojama ir, jei SMTP nustatytas, siunčiama.
                            var report = portal.GenerateReport(u, month, portal.TaxRateFor(u, month));
                            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KOM_SMTP_HOST")))
                                await portal.SendReportAsync(u,
                            report);
                        }
                        catch (Exception ex)
                        {
                            log.LogWarning(ex, "Mėnesio {Month} ataskaita: nepavyko apdoroti.", month);
                        }
                    }
                }
                catch (Exception ex) when(!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Nepavyko patikrinti ataskaitų; bus kartojama kitą valandą.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when(stoppingToken.IsCancellationRequested)
        {
        }
    }
}
