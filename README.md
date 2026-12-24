# CLM - Computer Management

Licensed under the [BSD Zero Clause License](LICENSE). The license disclaims
warranties and liability, but it does not guarantee immunity from liability.
Consult a lawyer about your circumstances.

CLM-RR is being developed to manage public computer sessions. This first
stage is a locally hosted staff dashboard for a workstation directory and
manual session and printing records.

**Workstation control is not available yet.** An early Windows agent can
report connectivity, but cannot create Windows accounts or passcodes, enforce
time limits, log off or restart computers, or clean guest profiles. Session
records are entered by staff. This software has not been validated for
production use.

## Run locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
on the Windows or Linux computer hosting the dashboard. From this folder on
Windows:

```powershell
dotnet run --project src\Clm.Rr.Dashboard
```

Or on Linux:

```sh
dotnet run --project src/Clm.Rr.Dashboard
```

Open `http://127.0.0.1:5080` on that computer. The initial username and
password are both `admin`. Initial sign-in is allowed only from the host
computer, and a new password of at least 12 characters is required before
using the dashboard.

## Host the dashboard on Ubuntu

The dashboard can run on a supported Ubuntu release such as 24.04 LTS with
.NET 10. The Windows workstation agent runs separately on each public PC.
The following is a manual installation; it does not install workstation
controls or make this unfinished software ready for public use.

Install the .NET 10 SDK using the
[Ubuntu .NET instructions](https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu).
From the project directory on the Ubuntu server, publish the dashboard:

```sh
dotnet publish src/Clm.Rr.Dashboard -c Release -o ./publish-dashboard
```

Create a dedicated service account and private data directory, then copy the
published files and the provided service definition:

```sh
sudo adduser --system --group --home /var/lib/clm-rr --no-create-home clmrr
sudo install -d -o clmrr -g clmrr -m 700 /var/lib/clm-rr
sudo install -d -o root -g root -m 755 /opt/clm-rr/dashboard
sudo cp -R ./publish-dashboard/. /opt/clm-rr/dashboard/
sudo cp deploy/clm-rr.service /etc/systemd/system/clm-rr.service
sudo systemctl daemon-reload
sudo systemctl enable --now clm-rr
```

The service listens only on Ubuntu's loopback interface by default. To
complete the initial password change from another computer, open an SSH
tunnel to the server:

```sh
ssh -L 5080:127.0.0.1:5080 your-user@server-address
```

While the tunnel is open, visit `http://127.0.0.1:5080` in a browser on
your computer. Use a different local port if port 5080 is already in use;
the browser address must use that port. Check service logs with
`sudo journalctl -u clm-rr` and set the Ubuntu server's local time zone to
the library's time zone before configuring hours.

The service configuration above is local-only. Network-connected agents and
staff computers need the HTTPS configuration described below. Keep the data
directory and its backups private, including the authentication keys.

### HTTPS for the Ubuntu service

The supplied service keeps the dashboard on loopback; an HTTPS reverse proxy
can expose it to the library network. After generating certificates as
described below, install nginx and OpenSSL on the Ubuntu server. Convert the
server certificate and key in the private certificate directory:

```sh
umask 077
openssl pkcs12 -in /private/new-clm-certs/server.pfx -clcerts -nokeys -out /private/new-clm-certs/server.crt
openssl pkcs12 -in /private/new-clm-certs/server.pfx -nocerts -nodes -out /private/new-clm-certs/server.key
sudo install -d -o root -g root -m 700 /etc/clm-rr/tls
sudo install -o root -g root -m 644 /private/new-clm-certs/server.crt /etc/clm-rr/tls/server.crt
sudo install -o root -g root -m 600 /private/new-clm-certs/server.key /etc/clm-rr/tls/server.key
```

Replace the example directory with your certificate directory. The extracted
server key is unencrypted; keep it private and securely remove the extra
copy after installing it. Never install `authority-private.pfx` on a
workstation.

Copy `deploy/nginx-clm-rr.conf` to `/etc/nginx/sites-available/clm-rr`, replace
`SERVER_IP` with the IPv4 address in the certificate, and enable the site.
The configuration rejects other host names and replaces forwarded headers.
Check the nginx configuration before reloading it. Allow port 5443 only
from the library network and connect to `https://SERVER_IP:5443`. The server
certificate authority must first be verified and trusted on each client as
described below.

Add workstation names under **Workstations**. Staff can open and close
manual records and enter total pages on **Reports**. The dashboard calculates
the charge at $0.30 per page, or staff can type a charge directly. Clear the
manual charge field and save it to return to the page-based calculation.
The dashboard does not record or process payments.

Reports can be filtered by inclusive dates and workstation. They count
sessions active at any time during those dates, including sessions that began
earlier. Open sessions are counted only through the current time. Dates and
times use the server's local time zone. Printing totals include the full
amount for each matching session, not just pages printed during the period.

Use **Setup & Settings** to save weekly open hours and date-specific special
hours. Special hours replace the regular schedule for that date. Hours must
begin and end on the same day. These settings are not enforced on computers
yet; once workstation controls are built, new logins should be blocked outside
open hours while logoff remains available.

Add printed-card usernames and six-digit passcodes in **Setup & Settings**.
Passcodes are stored as hashes and cannot be viewed again. Staff can search
for a username under **Public Logins** to add credit or record print charges;
charges cannot make the balance negative. New cards receive the configured
starting print credit.

These cards cannot sign into computers yet. The future default session
length is not enforced, and the intended daily reuse and credit reset are not
implemented yet.
The **Disconnect** buttons are disabled until workstation controls are
available; they will log off the patron rather than disconnect the computer
from the dashboard.

## Early workstation agent

The Windows agent is currently for connectivity only. It must not be used to
protect patron sessions or data. It requires Windows 11 and .NET 10 and can
run as a Windows service, but is not yet packaged as an installer.

1. Make the dashboard available over HTTPS on a stable server IP. The server
   certificate must include that IP address and chain to a certificate
   authority trusted by the Windows workstation. Do not disable certificate
   validation or use plain HTTP.
2. In **Workstations**, choose **Agent setup** for the computer and generate
   its key. Generating a new key disables the previous one. The key is shown
   only once and must be kept private.
3. Build or publish `src\Clm.Rr.Agent` for Windows. Run the resulting agent
   with the `setup` argument from an elevated administrator terminal. Enter
   the HTTPS server URL, workstation ID, and key when prompted. The agent
   saves its configuration using Windows machine data protection and limits
   access to administrators and the system account.
4. Run the agent without arguments to report connectivity, or register it as
   a Windows service using the instructions below. Diagnostic errors are
   written to `C:\ProgramData\CLM-RR-Agent\agent.log`.

### Start the agent with Windows

On the workstation, publish from the project directory in an elevated
PowerShell terminal. Use a protected directory where standard users cannot
modify the executable or any of its dependencies:

```powershell
dotnet publish src\Clm.Rr.Agent -c Release -r win-x64 --self-contained true -o 'C:\Program Files\CLM-RR Agent'
& 'C:\Program Files\CLM-RR Agent\Clm.Rr.Agent.exe' setup
```

Verify the directory and its contents cannot be modified by standard users.
The setup step must succeed before registering the service. In the same
elevated terminal, register it to run as LocalSystem:

```powershell
New-Service -Name 'CLMRRAgent' -DisplayName 'CLM-RR Agent' -BinaryPathName '"C:\Program Files\CLM-RR Agent\Clm.Rr.Agent.exe"' -StartupType Automatic
Start-Service -Name 'CLMRRAgent'
```

Use the Services console or `Get-Service CLMRRAgent` to inspect its status.
Do not install the service on a public workstation as a security control:
this version only reports connectivity and has not been validated.

The dashboard's HTTPS endpoint must be reachable from the workstations.
If using a reverse proxy, it must forward the original scheme and client IP.
Setting up and distributing the certificate requires administrator access to
the server and each workstation.

## IP-based HTTPS certificates

The certificate utility can create a private authority and a server
certificate for a fixed IP without installing or trusting either one:

```sh
dotnet run --project src/Clm.Rr.Certificates -- 192.168.1.10 /private/new-clm-certs
```

Replace the example IP with the server's actual reserved IP and choose a new,
private output directory. Enter a strong certificate password when prompted.
Keep `authority-private.pfx` encrypted, private, and preferably offline; do
not copy it to workstations. Back it up securely. `server.pfx` is the server
certificate, and `authority.cer` is the public trust certificate. The server
certificate expires after one year; changing the IP also requires a new
certificate and updated workstation trust.

For direct HTTPS with Kestrel, configure `ASPNETCORE_URLS` with both
`http://127.0.0.1:5080` and `https://0.0.0.0:5443`, and configure
`ASPNETCORE_Kestrel__Certificates__Default__Path` and
`ASPNETCORE_Kestrel__Certificates__Default__Password` for `server.pfx`.
Keep the password in a restricted service configuration, not source code or
shell history. Allow the HTTPS port only on the library network.

Before trusting `authority.cer` on a workstation or staff computer, verify
its SHA-256 fingerprint against the value displayed by the utility using a
separate trusted channel. Installing an authority into the Windows machine
trust store affects other software too; a Windows administrator must make
that decision. The tool does not install certificates or change trust.

## Data and network access

Dashboard data and authentication keys are saved in the current user's local
application-data directory under `CLM-RR`. Set `CLMRR_DATA_DIR` to use
another directory. Restrict its permissions to the server account and back it
up securely, including the `keys` folder. Only one dashboard process may use
the data directory at a time.

The default listener is local-only. To let staff use the dashboard from other
computers, configure direct HTTPS as described above, or put a properly
configured HTTPS reverse proxy on the same host in front of the local
listener. A proxy must replace, not append untrusted client-supplied values
of, `X-Forwarded-For` and `X-Forwarded-Proto`. Configure the firewall and
certificate for your network. Remote HTTP requests are rejected; changing
the listener to an unprotected public interface is not recommended. Complete
the first password change locally before enabling remote access.

This dashboard has not yet been validated for public or production use.
