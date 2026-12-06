namespace Komunalines.Core;
// Galimos naudotojų rolės.
public enum Role
{
    Guest, Customer, Manager, Admin
}
// Naudotojo duomenys; sesijos versija negrąžinama JSON atsakyme.
public sealed record User(long Id, string Name, string Email, Role Role, [property: System.Text.Json.Serialization.JsonIgnore] long SessionVersion = 0);
// Vieno mėnesio finansinė suvestinė. Sumos saugomos centais.
public sealed record MonthlyReport(string Month, long Revenue, long Expenses, long Tax, long Profit, decimal TaxRate)
{
    public string ToDocument() => $"Komunalinės paslaugos – {Month}\nPajamos: {Revenue/100m:F2} EUR\nIšlaidos: {Expenses/100m:F2} EUR\nMokestis ({TaxRate:P0}): {Tax/100m:F2} EUR\nPelnas: {Profit/100m:F2} EUR";
}
// Pinigų konvertavimas ir pelno bei mokesčio skaičiavimas.
public static class Money
{
    public static long Cents(decimal euros) => checked((long)Math.Round(euros * 100, 0, MidpointRounding.AwayFromZero));
    public static MonthlyReport Report(string month, long revenue, long expenses, decimal rate)
    {
        if (rate < 0 || rate > 1 || revenue < 0 || expenses < 0)
            throw new ArgumentException("Neteisingi finansiniai duomenys.");
        long tax = checked((long)Math.Round(Math.Max(0, revenue - expenses) * rate, 0, MidpointRounding.AwayFromZero));
        return new(month, revenue, expenses, tax, revenue - expenses - tax, rate);
    }
}
// Užsakymo būsenų vertimai ir leidžiami perėjimai.
public static class OrderRules
{
    public static string Lithuanian(string status) => status switch
    {
        "Pending" => "Laukiama", "Confirmed" => "Patvirtintas", "InProgress" => "Vykdomas",
        "Completed" => "Įvykdytas", "Cancelled" => "Atšauktas", "Rejected" => "Atmestas", _ => status
    };
    public static bool CanTransition(string from, string to) => (from, to) switch
    {
        ("Pending", "Confirmed" or "Cancelled" or "Rejected") => true,
        ("Confirmed", "InProgress" or "Cancelled") => true,
        ("InProgress", "Completed" or "Cancelled") => true,
        _ => false
    };
}
