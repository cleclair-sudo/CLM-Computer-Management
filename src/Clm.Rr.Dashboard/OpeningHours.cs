namespace Clm.Rr.Dashboard;

public sealed record OpenWindow(bool Closed, TimeOnly Opens, TimeOnly Closes);

public sealed record WeeklyHours(DayOfWeek Day, OpenWindow Window);

public sealed record SpecialHours(DateOnly Date, OpenWindow Window);

public sealed record OpeningHours(WeeklyHours[] Weekly, SpecialHours[] Special)
{
    public OpenWindow ForDate(DateOnly date)
    {
        var special = Special.FirstOrDefault(item => item.Date == date);
        return special?.Window ?? Weekly.Single(item => item.Day == date.DayOfWeek).Window;
    }

    public bool IsOpen(DateTimeOffset now)
    {
        var local = now.ToLocalTime();
        var window = ForDate(DateOnly.FromDateTime(local.DateTime));
        var time = TimeOnly.FromDateTime(local.DateTime);
        return !window.Closed && time >= window.Opens && time < window.Closes;
    }
}
