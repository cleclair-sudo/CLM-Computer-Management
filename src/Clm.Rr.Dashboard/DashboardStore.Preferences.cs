using System.Net.Mail;

namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    public DashboardPreferences GetPreferences()
    {
        lock (gate)
        {
            var preferences = data.Preferences ?? new DashboardPreferences("teal", [], false, false, false);
            return preferences with { NotificationEmails = (string[])preferences.NotificationEmails.Clone() };
        }
    }

    public void SetPreferences(DashboardPreferences preferences)
    {
        if (!ArePreferencesValid(preferences))
        {
            throw new ArgumentException("Choose a valid theme and enter up to 50 valid email addresses.");
        }

        lock (gate)
        {
            Commit(data with { Preferences = preferences with
            {
                NotificationEmails = (string[])preferences.NotificationEmails.Clone()
            } });
        }
    }

    private static bool ArePreferencesValid(DashboardPreferences preferences)
    {
        return preferences.Theme is "teal" or "blue" or "purple"
            && preferences.NotificationEmails is not null
            && preferences.NotificationEmails.Length <= 50
            && preferences.NotificationEmails.All(email => email is not null && email.Length <= 254
                && MailAddress.TryCreate(email, out var address)
                && address.Address.Equals(email, StringComparison.OrdinalIgnoreCase))
            && preferences.NotificationEmails.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                == preferences.NotificationEmails.Length;
    }
}
