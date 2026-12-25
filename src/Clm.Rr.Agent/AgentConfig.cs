using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Clm.Rr.Agent;

public sealed record AgentConfig(string ServerUrl, Guid WorkstationId, string Key,
    string? PrintQueueName = null, string? PrinterName = null)
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent");

    public static string LogPath => Path.Combine(DirectoryPath, "agent.log");
    internal static string CleanupStatePath => Path.Combine(DirectoryPath, "guest-profile-cleanup.json");
    private static string ConfigPath => Path.Combine(DirectoryPath, "agent.dat");

    public static void Save(AgentConfig config)
    {
        Validate(config);
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InvalidOperationException("Run agent setup as an administrator.");
        }

        var directory = Directory.CreateDirectory(DirectoryPath);
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("The agent data directory cannot be a symbolic link.");
        }

        var access = new DirectorySecurity();
        access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        access.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
            inheritance, PropagationFlags.None, AccessControlType.Allow));
        access.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
            inheritance, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(access);

        var plain = JsonSerializer.SerializeToUtf8Bytes(config);
        try
        {
            var protectedData = ProtectedData.Protect(plain, null, DataProtectionScope.LocalMachine);
            var temp = Path.Combine(DirectoryPath, $".agent-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(temp, protectedData);
                File.Move(temp, ConfigPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static AgentConfig Load()
    {
        var protectedData = File.ReadAllBytes(ConfigPath);
        var plain = ProtectedData.Unprotect(protectedData, null, DataProtectionScope.LocalMachine);
        try
        {
            var config = JsonSerializer.Deserialize<AgentConfig>(plain)
                ?? throw new InvalidDataException("Agent configuration is empty.");
            Validate(config);
            return config;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static void Validate(AgentConfig config)
    {
        if (!Uri.TryCreate(config.ServerUrl, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(url.UserInfo)
            || url.AbsolutePath != "/" || !string.IsNullOrEmpty(url.Query)
            || !string.IsNullOrEmpty(url.Fragment))
        {
            throw new ArgumentException("Enter an HTTPS server URL without a path, username, or query.");
        }

        if (config.WorkstationId == Guid.Empty
            || config.Key is null || config.Key.Length != 64 || !config.Key.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Enter a valid workstation ID and agent key.");
        }

        if ((config.PrintQueueName is null) != (config.PrinterName is null)
            || new[] { config.PrintQueueName, config.PrinterName }.Any(name => name is not null
                && (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl)
                    || name.Contains('\\')))
            || (config.PrintQueueName is not null && config.PrintQueueName == config.PrinterName))
        {
            throw new ArgumentException("Choose a local destination printer and a different CLM queue name.");
        }
    }
}
