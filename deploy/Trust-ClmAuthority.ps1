[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory = $true)]
    [string] $CertificatePath,

    [Parameter(Mandatory = $true)]
    [string] $ExpectedSha256
)

$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script in an elevated PowerShell window.'
    }
}
finally {
    $identity.Dispose()
}

$expected = $ExpectedSha256 -replace '[:\s-]', ''
if ($expected -notmatch '^[0-9a-fA-F]{64}$') {
    throw 'ExpectedSha256 must be a SHA-256 fingerprint from a separate trusted channel.'
}

$path = (Resolve-Path -LiteralPath $CertificatePath).ProviderPath
$bytes = [IO.File]::ReadAllBytes($path)
if ([Security.Cryptography.X509Certificates.X509Certificate2]::GetCertContentType($bytes) -ne
    [Security.Cryptography.X509Certificates.X509ContentType]::Cert) {
    throw 'Provide a single public DER certificate, not a PFX or certificate bundle.'
}
$certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($bytes)
try {
    if ($certificate.HasPrivateKey -or
        [Convert]::ToBase64String($certificate.RawData) -cne [Convert]::ToBase64String($bytes)) {
        throw 'Provide a single public DER certificate, not a PFX or certificate bundle.'
    }

    $sha256 = [Security.Cryptography.SHA256]::Create()
    try {
        $actual = [BitConverter]::ToString($sha256.ComputeHash($certificate.RawData)).Replace('-', '')
    }
    finally {
        $sha256.Dispose()
    }

    if (-not [StringComparer]::OrdinalIgnoreCase.Equals($actual, $expected)) {
        throw 'The certificate SHA-256 fingerprint does not match. Nothing was installed.'
    }

    $basic = $null
    $usage = $null
    foreach ($extension in $certificate.Extensions) {
        if ($extension.Oid.Value -eq '2.5.29.19') {
            $basic = [Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new(
                $extension, $extension.Critical)
        }
        if ($extension.Oid.Value -eq '2.5.29.15') {
            $usage = [Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
                $extension, $extension.Critical)
        }
    }

    $keyCertSign = [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign
    if ($null -eq $basic -or -not $basic.CertificateAuthority -or
        $null -eq $usage -or -not ($usage.KeyUsages -band $keyCertSign) -or
        [Convert]::ToBase64String($certificate.SubjectName.RawData) -cne
        [Convert]::ToBase64String($certificate.IssuerName.RawData)) {
        throw 'The certificate must be a self-issued CA certificate permitted to sign certificates.'
    }
    if ([DateTime]::Now -lt $certificate.NotBefore -or [DateTime]::Now -gt $certificate.NotAfter) {
        throw 'The authority certificate is not currently valid.'
    }

    Write-Host "Authority: $($certificate.Subject)"
    Write-Host "SHA-256: $actual"
    Write-Host 'Trusting this authority affects all users and applications on this computer.'
    if ($PSCmdlet.ShouldProcess('LocalMachine Trusted Root Certification Authorities', 'Trust this authority')) {
        $store = [Security.Cryptography.X509Certificates.X509Store]::new(
            [Security.Cryptography.X509Certificates.StoreName]::Root,
            [Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
        try {
            $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
            $store.Add($certificate)
        }
        finally {
            $store.Close()
        }
        Write-Host 'Authority installed in the local machine trusted root store.'
    }
}
finally {
    $certificate.Dispose()
}
