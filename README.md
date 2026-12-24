# CLM - Computer Management

Licensed under the [BSD Zero Clause License](LICENSE). The license disclaims
warranties and liability, but it does not guarantee immunity from liability.
Consult a lawyer about your circumstances.

CLM-RR is being developed to manage public computer sessions. The dashboard,
Windows sign-in provider, and agent include experimental patron sign-in and
session controls. **They have not been validated and must not be used to
protect public computers or patron data.**

The Windows sign-in component uses an existing local, non-administrator account
named `LIBRARY GUEST`. It adds a Windows sign-in tile rather than a black
post-login screen, and keeps the normal Windows sign-in providers. Other guest
sign-in methods, such as a PIN or fingerprint, could bypass the library tile;
the system cannot yet verify or prevent every such bypass. Do not rely on it
for lockdown.

The optional installer changes the guest account's password. Back up the
account's encrypted files and saved credentials before changing its password.
It does not delete or reset profiles, and it does not clean patron information.
The normal Windows administrator sign-in is not intentionally disabled, but a
fault in the new provider could disrupt Windows sign-in for all accounts.
Administrator recovery and failure handling have not been validated.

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
begin and end on the same day. The experimental sign-in path checks these
hours before starting a new session.

Add printed-card usernames and six-digit passcodes in **Setup & Settings**.
Passcodes are stored as hashes and cannot be viewed again. Staff can search
for a username under **Public Logins** to add credit or record print charges;
charges cannot make the balance negative. New cards receive the configured
starting print credit.

The experimental agent uses these cards for guest sign-in and session limits.
Disconnect and extension requests require the agent to check in. These flows,
daily reuse, and credit resets have not been validated.

## Workstation agent

The Windows agent runs as a service and includes experimental session control.
It must not be used to protect patron sessions or data. A self-contained
Windows installer can be built as described below; Windows sign-in and session
recovery have not been validated.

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

To create the standalone installer, use a Windows computer with the .NET 10 SDK,
Microsoft C++ build tools, and Windows SDK. Start PowerShell with the x64
Visual C++ build environment loaded, then run these commands from the project
directory:

```powershell
New-Item -ItemType Directory -Force build-windows-logon
cl /nologo /std:c++17 /EHsc /W4 /MT /LD /DUNICODE /D_UNICODE /Fo"build-windows-logon\Provider.obj" src\Clm.Rr.WindowsLogon\Provider.cpp /link /DEF:src\Clm.Rr.WindowsLogon\Provider.def /IMPLIB:build-windows-logon\Clm.Rr.WindowsLogon.lib /OUT:build-windows-logon\Clm.Rr.WindowsLogon.dll ole32.lib advapi32.lib secur32.lib credui.lib
dotnet publish src\Clm.Rr.Agent -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-single
dotnet publish src\Clm.Rr.Agent.Tray -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-tray
dotnet publish src\Clm.Rr.Patron -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-patron-preview
dotnet publish src\Clm.Rr.Agent.Installer -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-installer
```

Run `build-agent-installer\Clm.Rr.Agent.Installer.exe` on the workstation
and approve the Windows administrator prompt. Enter the HTTPS URL,
workstation ID, and one-time agent key. The server certificate must already
be trusted; the installer does not change Windows certificate trust.

The installer copies the agent under Program Files and creates an automatic
LocalSystem service. Running setup again replaces the HTTPS URL, workstation
ID, agent key, and agent executable. It restarts the service if it was running,
or leaves it stopped if it was stopped unless patron sign-in is enabled. It
does not erase the staff password, diagnostic logs, or Windows profiles. Incomplete or
unexpected installations are not overwritten. If setup fails, check the
reported error and the service before retrying.

The installer also sets up staff tray controls if they are not already
installed. You will be asked to create a local staff username and password. The tray icon
appears after the next Windows sign-in, or you can open
`C:\Program Files\CLM-RR Agent\Clm.Rr.Agent.Tray.exe` directly.

For development only, setup offers an unchecked patron sign-in option. It
requires an existing local, non-administrator `LIBRARY GUEST` account and its
current Windows password, and changes that password to a managed one. It
registers a Windows sign-in provider and a least-privilege guest logon task.
Other Windows sign-in methods for the guest account can bypass the provider.
Automatic Windows sign-in must be disabled before using this option. Do not
enable it on a machine containing irreplaceable data or on a public computer.

Use the Services console or `Get-Service CLMRRAgent` to inspect its status.
Do not install the service on a public workstation as a security control.

### Staff tray controls

The separate Windows tray app can start or stop the installed agent service
and edit its HTTPS URL, workstation ID, and key. To build it:

```powershell
dotnet publish src\Clm.Rr.Agent.Tray -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-tray
```

Run `build-agent-tray\Clm.Rr.Agent.Tray.exe` on a workstation where the
agent is already installed. Approve Windows administrator access and set a
local staff username and password. Setup copies the tray app into the protected agent
folder and registers it to start for users at sign-in. After signing in again,
open **Agent controls** from the tray icon. Windows requests administrator
approval and then the app asks for the local staff username and password.
Older staff-password-only installations use `admin` as the username.

The Windows administrator permission is the security boundary, not the tray
password. Stopping the service is temporary: it starts again after a Windows
restart. Closing the tray does not stop the service. Changes to a running
agent's connection restart the service; a stopped agent stays stopped.
The installer does not install certificates or clean profiles. The Windows
sign-in tile does not accept the staff tray password; use a Windows
administrator account and the tray controls for setup.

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
