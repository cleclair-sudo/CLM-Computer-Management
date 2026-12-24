using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;

if (args.Length != 2 || !IPAddress.TryParse(args[0], out var ip)
    || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
{
    Console.Error.WriteLine("Usage: Clm.Rr.Certificates <server-IP> <new-output-directory>");
    return 1;
}

var output = Path.GetFullPath(args[1]);
if (Directory.Exists(output) || File.Exists(output))
{
    Console.Error.WriteLine("Choose a new output directory; existing files will not be overwritten.");
    return 1;
}

Console.Write("Certificate password (at least 16 characters): ");
var password = ReadSecret();
Console.Write("Confirm password: ");
var confirm = ReadSecret();
if (password.Length < 16 || password != confirm)
{
    Console.Error.WriteLine("Passwords must match and contain at least 16 characters.");
    return 1;
}

var directory = Directory.CreateDirectory(output);
if (OperatingSystem.IsWindows())
{
    using var user = WindowsIdentity.GetCurrent();
    var identity = user.User
        ?? throw new InvalidOperationException("The current Windows user has no security identifier.");
    var security = new DirectorySecurity();
    security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
    var principals = new[]
    {
        identity,
        new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
    };
    foreach (var principal in principals.Distinct())
    {
        security.AddAccessRule(new FileSystemAccessRule(principal, FileSystemRights.FullControl,
            inheritance, PropagationFlags.None, AccessControlType.Allow));
    }

    directory.SetAccessControl(security);
}
else
{
    File.SetUnixFileMode(output, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
}

var now = DateTimeOffset.UtcNow;
using var caKey = RSA.Create(3072);
var caRequest = new CertificateRequest("CN=CLM-RR Local Authority", caKey,
    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(
    X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
using var ca = caRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));

using var serverKey = RSA.Create(3072);
var serverRequest = new CertificateRequest("CN=CLM-RR Dashboard", serverKey,
    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(
    X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
var usages = new OidCollection { new("1.3.6.1.5.5.7.3.1") };
serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, true));
var names = new SubjectAlternativeNameBuilder();
names.AddIpAddress(ip);
serverRequest.CertificateExtensions.Add(names.Build());
serverRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(serverRequest.PublicKey, false));
serverRequest.CertificateExtensions.Add(
    X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));

var serial = RandomNumberGenerator.GetBytes(16);
serial[0] &= 0x7f;
serial[0] |= 0x01;
using var signed = serverRequest.Create(ca, now.AddMinutes(-5), now.AddYears(1), serial);
using var server = signed.CopyWithPrivateKey(serverKey);

WriteNew(Path.Combine(output, "authority.cer"), ca.Export(X509ContentType.Cert));
WriteNew(Path.Combine(output, "authority-private.pfx"), ca.Export(X509ContentType.Pfx, password));
WriteNew(Path.Combine(output, "server.pfx"), server.Export(X509ContentType.Pfx, password));

Console.WriteLine($"Certificates created in {output}.");
Console.WriteLine($"Authority SHA-256 fingerprint: {ca.GetCertHashString(HashAlgorithmName.SHA256)}");
Console.WriteLine("Keep authority-private.pfx offline and private. Do not copy it to workstations.");
Console.WriteLine("No certificates were installed or trusted on this computer.");
return 0;

static void WriteNew(string path, byte[] contents)
{
    using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    file.Write(contents);
}

static string ReadSecret()
{
    var chars = new List<char>();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return new string(chars.ToArray());
        }

        if (key.Key == ConsoleKey.Backspace && chars.Count > 0)
        {
            chars.RemoveAt(chars.Count - 1);
            Console.Write("\b \b");
        }
        else if (!char.IsControl(key.KeyChar))
        {
            chars.Add(key.KeyChar);
            Console.Write('*');
        }
    }
}
