using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Clm.Rr.Agent.Installer;

internal sealed class AuthorityTrustForm : Form
{
    private readonly X509Certificate2 certificate;
    private readonly TextBox expected = new() { Dock = DockStyle.Fill };

    private AuthorityTrustForm(X509Certificate2 certificate)
    {
        this.certificate = certificate;
        Text = "Trust certificate authority";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(520, 300);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 1,
            AutoSize = true
        };
        layout.Controls.Add(new Label
        {
            Text = $"Authority: {certificate.Subject}\n\nSHA-256: {certificate.GetCertHashString(HashAlgorithmName.SHA256)}",
            AutoSize = true,
            MaximumSize = new Size(480, 0)
        });
        layout.Controls.Add(new Label
        {
            Text = "Enter the expected SHA-256 fingerprint obtained separately from a trusted source:",
            AutoSize = true,
            MaximumSize = new Size(480, 0),
            Margin = new Padding(3, 12, 3, 3)
        });
        layout.Controls.Add(expected);
        layout.Controls.Add(new Label
        {
            Text = "Trusting this authority affects all users and applications on this computer.",
            AutoSize = true,
            MaximumSize = new Size(480, 0),
            Margin = new Padding(3, 12, 3, 3)
        });
        var trust = new Button { Text = "Verify and install", AutoSize = true, Anchor = AnchorStyles.Right };
        trust.Click += InstallClick;
        layout.Controls.Add(trust);
        Controls.Add(layout);
        AcceptButton = trust;
    }

    public static void ShowSetup(IWin32Window owner)
    {
        using var picker = new OpenFileDialog
        {
            Title = "Select the public authority certificate",
            Filter = "DER certificates (*.cer;*.der)|*.cer;*.der|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (picker.ShowDialog(owner) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var bytes = File.ReadAllBytes(picker.FileName);
            if (X509Certificate2.GetCertContentType(bytes) != X509ContentType.Cert)
            {
                throw new InvalidDataException("Select a single public DER certificate, not a PFX or certificate bundle.");
            }

            using var certificate = X509CertificateLoader.LoadCertificate(bytes);
            if (certificate.HasPrivateKey || !certificate.RawData.AsSpan().SequenceEqual(bytes))
            {
                throw new InvalidDataException("Select a single public DER certificate, not a PFX or certificate bundle.");
            }

            ValidateAuthority(certificate);
            using var form = new AuthorityTrustForm(certificate);
            form.ShowDialog(owner);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or CryptographicException or InvalidOperationException or ArgumentException
            or System.Security.SecurityException)
        {
            MessageBox.Show(owner, ex.Message, "Certificate setup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void ValidateAuthority(X509Certificate2 certificate)
    {
        var basic = certificate.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault();
        var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault();
        if (basic is null || !basic.CertificateAuthority || usage is null
            || (usage.KeyUsages & X509KeyUsageFlags.KeyCertSign) == 0
            || !certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData))
        {
            throw new InvalidDataException("Select a self-issued CA certificate permitted to sign certificates.");
        }

        var now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime())
        {
            throw new InvalidDataException("The authority certificate is not currently valid.");
        }
    }

    private void InstallClick(object? sender, EventArgs e)
    {
        var fingerprint = new string(expected.Text
            .Where(c => !char.IsWhiteSpace(c) && c != ':' && c != '-')
            .ToArray());
        if (fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit)
            || !fingerprint.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256),
                StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "The expected SHA-256 fingerprint does not match. Nothing was installed.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var answer = MessageBox.Show(this,
            "Trust this authority for all users and applications on this computer? "
            + "This trust remains even if agent installation is cancelled or fails.",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            ValidateAuthority(certificate);
            using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            store.Add(certificate);
            MessageBox.Show(this, "The authority is installed in the Windows machine trusted root store.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            MessageBox.Show(this, ex.Message, "Certificate setup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
