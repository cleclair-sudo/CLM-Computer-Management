namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    public (string Username, bool Enabled, string Role)[] GetStaffAccounts()
    {
        lock (gate)
        {
            return (data.StaffAccounts ?? []).Select(item => (item.Username, item.Enabled, item.Role)).ToArray();
        }
    }

    public void AddStaffAccount(string username, string password, string role = "Operator")
    {
        ValidateStaffRole(role);
        username = username.Trim();
        if (username.Length is < 1 or > 64 || username.Any(char.IsControl)
            || username.Equals("admin", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Enter a staff username of 1 to 64 characters other than admin.");
        }

        if (password.Length is < 12 or > 1024)
        {
            throw new ArgumentException("Staff passwords must be 12 to 1024 characters.");
        }

        lock (gate)
        {
            var accounts = data.StaffAccounts ?? [];
            if (accounts.Any(item => item.Username.Equals(username, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("That staff username already exists.");
            }

            var account = new StaffAccount(username, hasher.HashPassword(new object(), password), NewStamp(), true, role);
            Commit(data with { StaffAccounts = [.. accounts, account] });
        }
    }

    public void SetStaffRole(string username, string role)
    {
        ValidateStaffRole(role);
        lock (gate)
        {
            var accounts = data.StaffAccounts ?? [];
            var account = accounts.FirstOrDefault(item =>
                item.Username.Equals(username, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Staff account not found.");
            if (account.Role == role)
            {
                return;
            }

            var updated = account with { Role = role, SecurityStamp = NewStamp() };
            Commit(data with { StaffAccounts = accounts.Select(item => item == account ? updated : item).ToArray() });
        }
    }

    private static void ValidateStaffRole(string role)
    {
        if (role is not ("Operator" or "Admin"))
        {
            throw new ArgumentException("Choose Operator or Admin.");
        }
    }

    public void SetStaffEnabled(string username, bool enabled)
    {
        lock (gate)
        {
            var accounts = data.StaffAccounts ?? [];
            var account = accounts.FirstOrDefault(item =>
                item.Username.Equals(username, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Staff account not found.");
            var updated = account with { Enabled = enabled, SecurityStamp = NewStamp() };
            Commit(data with { StaffAccounts = accounts.Select(item => item == account ? updated : item).ToArray() });
        }
    }

    public void ResetStaffPassword(string username, string password)
    {
        if (password.Length is < 12 or > 1024)
        {
            throw new ArgumentException("Staff passwords must be 12 to 1024 characters.");
        }

        lock (gate)
        {
            var accounts = data.StaffAccounts ?? [];
            var account = accounts.FirstOrDefault(item =>
                item.Username.Equals(username, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Staff account not found.");
            var updated = account with { PasswordHash = hasher.HashPassword(new object(), password), SecurityStamp = NewStamp() };
            Commit(data with { StaffAccounts = accounts.Select(item => item == account ? updated : item).ToArray() });
        }
    }
}
