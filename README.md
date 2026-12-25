# CLM - Computer Management

Licensed under the [BSD Zero Clause License](LICENSE). The license disclaims
warranties and liability, but it does not guarantee immunity from liability.
Consult a lawyer about your circumstances.

CLM-RR is being developed to manage public computer sessions. The dashboard,
Windows sign-in provider, and agent include experimental patron sign-in and
session controls. **They have not been validated and must not be used to
protect public computers or patron data.**

Developed by the **Southern Maine Technology Initiative (SMTI)**.
Lead developer: **Corie LeClair**. SMTI bridges the digital divide through
cost-free devices, technology education, digital training, and internet
support. The dashboard's **About** page includes
[Donate to SMTI](https://www.zeffy.com/en-US/donation-form/donate-to-support-access-to-technology).

The [documentation site](docs/index.md) covers setup, dashboard use,
workstations, privacy, printing, and troubleshooting.

The experimental patron screen starts after Windows sign-in to the existing
local, non-administrator `LIBRARY GUEST` account. Depending on the dashboard
setting, it accepts a username, a six-digit passcode, or both. Before
sign-in it shows a centered sign-in box over a black background; during a
session the desktop and session controls are visible. The guest account runs a
supervisor that reopens the screen if it closes, and Windows Task Scheduler is
configured to retry if the supervisor fails. Before sign-in, common Windows and
task-switching shortcuts are suppressed; they work normally during a session.
These safeguards can be bypassed; they are not a Windows lockdown and must not
be relied on to restrict desktop access. Windows security screens, including
Ctrl+Alt+Delete, and staff sign-out remain available.
Setup configures a local per-user policy intended to block Task Manager for
`LIBRARY GUEST` by default, unless staff previously turned the CLM policy off.
It refuses to overwrite an existing conflicting local guest policy. This policy
has not been validated; a guest may be able to change it, and other policies
may override it. It is not a security boundary.
The agent grants the guest account limited process and token query access so
the screen can verify that the connected pipe server runs as LocalSystem; it
does not grant token duplication or impersonation rights.

The Windows installer configures a generated, managed password for the
existing non-administrator LIBRARY GUEST account and stores it with machine
DPAPI protection in the restricted agent data directory. A Windows credential
provider uses a LocalSystem-only pipe to return to this account automatically;
it does not collect patron usernames/passcodes. Those are entered only on
the patron screen after Windows signs in. A separate Windows administrator
account must remain available for recovery.
After a patron session, the agent attempts to empty the dashboard-selected
guest directories and retains the `LIBRARY GUEST` profile. Cleanup is
experimental and unvalidated; it does not guarantee patron privacy.
The patron sign-in screen waits for the dashboard's current sign-in mode
before allowing entry. Username-only mode hides the passcode field and sends
no passcode; passcode-only mode hides the username field. Sign-in-screen
status checks fetch the current mode, including after staff change it.
An unavailable settings endpoint reports a connection error instead of
silently assuming that both fields are required.
Files outside that profile, including shared folders, other drives, USB
devices, network storage, backups, system logs, and online accounts, are not
removed. This is not secure erasure.
See [application cleanup and limitations](docs/app-cleanup.md) for the
dashboard directory settings, Office, browser data, and important limitations.

Before granting a patron session, the agent records the selected cleanup
directories and temporarily disables the guest account. Cleanup runs under
the guest identity while Windows remains signed in. After a successful reset,
the patron screen returns to sign-in without signing out of Windows. A
scheduled task can finish recovery after a successful cleanup if Windows
signs out unexpectedly. Cleanup failures leave Windows signed in, block the
next CLM sign-in and show an error while the agent retries. The screen can be
bypassed and cannot guarantee privacy. An early Windows sign-out leaves the
guest disabled and requires administrator review. The installer offers an
optional destructive guest-profile reset when cleanup is pending; this deletes
local files and sign-ins, and synced deletions can affect cloud files.
The patron screen displays **Getting the computer ready** with a loading bar
on a black background during cleanup. The Windows library sign-in tile shows
a library icon and asks patrons to notify staff if the reset takes more than
45 seconds. It remains unavailable while cleanup is
pending. Recovery checks every two seconds while the agent runs, with a
30-second delay after a cleanup error; the tile
checks readiness every second. Once local cleanup and dashboard recovery
succeed, the patron sign-in screen returns. There is no fixed reset duration.
Failures leave guest access blocked and are logged, not treated as a successful
reset. This automatic Windows sign-in flow has not been runtime-validated.
On Windows Pro, Windows controls the sign-out and sign-in screens; its own
background, account list, or transition screens may still appear. The
loading screen cannot remain visible through Windows sign-out, and normal
Windows sign-in options remain available for administrator recovery.
Hold **Shift** at the Windows sign-in screen to pause automatic guest sign-in
for that sign-in screen and select the separate administrator account; releasing
Shift does not resume automatic sign-in while that LogonUI process remains open.
If Windows rejects the managed
credential, automatic attempts stop until the service restarts; review the
agent log and rerun setup from the administrator account first.
When setup finds a saved guest credential for a different account or an
unsupported password length, it replaces that credential with a new managed
password while the agent is stopped. It does not erase pending cleanup state.
If that state names a different account, setup stops for administrator review
instead of assuming the previous guest data was removed.
If cleanup remains pending, an administrator must inspect the log and resolve
the cause; do not manually delete the cleanup state or re-enable the account
before verifying the profile. Cleanup refuses nonstandard guest profile
locations and names rather than risking deletion of another profile. The
existing guest desktop and sign-in screen are bypassable, so these controls
cannot guarantee cleanup of activity that occurs outside a CLM patron session.
Workstations can report registered desktop apps and common shortcuts to the
dashboard. Staff can select identities for an experimental AppLocker blocklist.
The inventory is incomplete and excludes Store apps. Publisher rules cover
matching signed executables; after an unsigned executable is updated, deselect
and save it, then select and save its new fingerprint. Scripts, packaged apps, other executables and programs
already running are not blocked by these selections. Neither the blocklist nor
its recovery has been runtime-tested. Do not rely on it for public workstations.

The blocklist is intended only for dedicated standalone workstations. AppLocker
requires an allow-all executable rule for a blocklist, which applies to all
Windows users and can weaken other AppLocker policies. CLM refuses detected
domain, cloud, managed-device and existing AppLocker policy conflicts and tries
to remove its own rules if a conflict appears later; detection is not a
guarantee. An administrator must review and resolve policy conflicts. Turning
on app blocking configures the Application Identity service to start
automatically; Windows may not allow restoring its prior startup mode using
`sc.exe`. Rules remain in effect if the agent stops. When the dashboard is
unavailable, the agent retains its last saved blocklist.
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

Administrators add individual staff logins under **Staff accounts** and choose
**Operator** or **Admin** access. Operators can view the overview and workstation
maps, request logoff and session extensions, and manage print balances. They
cannot access Settings, room editing, Reports, staff accounts, agent setup,
workstation creation, or manual record controls. Admins have all dashboard
controls. Existing staff accounts default to Operator; the built-in `admin`
account retains full access.
Operators use a compact workstation directory beneath the room map in
**Overview**, with **Extend time** and **Log user off** controls. Their
**Workstations** tab is hidden, and old workstation-page links redirect to
Overview. Admins keep the separate Workstations page and existing controls.
Changing a staff account's role, disabling it, or resetting its password
invalidates its existing dashboard sessions on the next request. Staff can
change their own passwords.

Administrators add workstation names under **Workstations**, open and close
manual records, and enter total pages on **Reports**. The dashboard calculates
the charge at $0.30 per page, or staff can type a charge directly. Clear the
manual charge field and save it to return to the page-based calculation.
The dashboard does not record or process payments.

### Patron printing (experimental)

**Settings > Printing** sets the price per billed page (default **30 cents**).
Double-sided jobs default to **one billed page per sheet**; choose two to bill
each printed side. For example, five document pages printed double-sided cost
three page charges in one-per-sheet mode, or five in per-side mode.
The **Print balances** page provides **Add credit** only; print deductions
are handled by the agent.

The overview's **Live print jobs** feed refreshes every five seconds and shows
at most the 15 newest managed print jobs, starting when print credit is reserved.
It includes time, workstation, document/billed page counts, duplex mode, cost,
and reservation/submission/cancellation status. Older records without a
timestamp show "Not recorded." Operators and admins can view the feed.
Connection failures are shown explicitly while retaining the last received
rows; without JavaScript, use Refresh. No document contents, filenames, patron
names, screen images, or browsing activity are sent to this feed. The agent
temporarily handles document data locally to print it; CLM does not provide
screen or browsing-activity monitoring.

On each standalone Windows workstation, open the elevated agent controls with
**Ctrl+Shift+L** and use **Printing** to name the local CLM capture queue and
select an installed destination printer. The destination must use a Standard
TCP/IP port with a fixed IP address. Enable the Windows **Microsoft XPS
Document Writer** optional feature first. Setup installs the CLM native port
monitor, selects legacy XPS output, denies `LIBRARY GUEST` access to other
installed printer queues, and adds a guest-specific outbound firewall block
for the destination IP. Existing conflicting policies or queue names stop setup.
These changes require Windows administrator approval; do not apply them to a
managed or shared-purpose computer without reviewing its policies.

Patrons select the named CLM queue from their application. The local agent
shows the document, destination, **Current Balance**, and **Balance after current
print**. Print is disabled when the entire job is unaffordable. Initially,
use one copy and one page per sheet; additional copies must be separate jobs.
Only legacy XPS capture is supported; unsupported or mixed-layout jobs are
rejected rather than estimated.

Funds are reserved before dispatch, preventing concurrent jobs from spending
the same credit. The balance is deducted once Windows confirms print
submission. **This is spooler confirmation, not proof that paper came out.**
An uncertain submission is not automatically retried. In the agent's admin
Printing tab, staff must inspect the destination queue before confirming
the print or releasing its hold. Confirmed submissions awaiting a dashboard
response are reconciled automatically. Captured document files are removed
after dispatch/cancellation or before the next guest session.

All non-deleted patron balances reset to the configured starting credit at
the day's closing time, using special hours when present and the dashboard
server's local time zone. A background worker checks closing independently of
page visits and persists the reset date to avoid duplicate resets. Closed days
have no closing event. Once initialized, it catches up after server downtime;
the first upgrade does not apply a retroactive reset from a previous day.
Late reconciliation of an older print reservation does not consume the newly
reset credit.

Print capture, printer permissions, firewall enforcement, duplex output, and
physical printer behavior **have not been runtime-tested**. These are not a
security boundary: printers added later, per-user connections, other network
destinations, printer web interfaces, and existing policy conflicts require
administrator/network controls. Do not deploy this to public workstations
without validating the complete Windows/printer configuration.

To build the capture component, use Visual Studio 2022 C++ Build Tools with
the Windows SDK to build
`src\Clm.Rr.PrintCapture\Clm.Rr.PrintCapture.vcxproj` for Release/x64 before
building or publishing the tray. Its DLL is embedded in the tray executable.
In a Visual Studio Developer PowerShell, run:

```powershell
msbuild src\Clm.Rr.PrintCapture\Clm.Rr.PrintCapture.vcxproj /p:Configuration=Release /p:Platform=x64
```

Administrators can create rooms and draw their layouts under **Settings >
Rooms & maps**. Choose a drawing tool and click or drag on the grid, then save
the map. Place workstations when adding them under **Workstations**, or move
them later in the room editor. Coordinates are optional and use one-based
column and row numbers; workstations can be placed on open space, generic
furniture, tables, round tables, or service desks. The drawing palette also
includes chairs, benches, bookshelves, plants, windows, and stairs. These are
visual map details, not physical device inventory.
Furniture uses local vector illustrations with wood grain, upholstery,
individual books, leafy plants, glass panes, and subtle shadows. The same
illustrations appear in the editor, overview, and placement maps.
Move or remove a room's workstations before deleting the room.

Use **Text block** and click the editor map to position an area name or notes.
Under **Area text blocks**, choose a saved block to edit it, or add a new one;
set its width and height in grid cells and save it. Changes preview on the
editor map. Blocks support up to 160 characters, must stay within the room,
and cannot overlap other text blocks. They appear on overview and placement
maps without blocking computer controls. Save drawing changes before saving
or removing a text block; the map and text-block forms save separately.
Existing room maps keep their layouts and do not require migration.

The overview lists every workstation and shows a selected room map. Green
means the agent recently checked in with no patron session reported, dark blue
means a connected agent reported a patron session, and red means disconnected.
These statuses are not a live Windows inventory. Logoff is a request that
requires the workstation to receive it, not an immediate guarantee.
Operators and admins can click a computer on the overview map to open
**Extend time** and **Log user off** controls. Extend time asks for a positive
number of extra minutes; unavailable or already-pending actions are disabled.
Close the popup with **Close**, Escape, or a click outside it. Room editing and
workstation-placement maps keep their existing behavior.

Reports can be filtered by inclusive dates and workstation. They count
sessions active at any time during those dates, including sessions that began
earlier. Open sessions are counted only through the current time. Dates and
times use the server's local time zone. Printing totals include the full
amount for each matching session, not just pages printed during the period.

Use **Settings > Library hours** to save weekly open hours and date-specific special
hours. Special hours replace the regular schedule for that date. Hours must
begin and end on the same day. The experimental sign-in path checks these
hours before starting a new session.

**On the first launch after this upgrade, existing patron passcode hashes are
removed.** Patron usernames, balances, account status, and history are kept;
pending reservations are cancelled, but active sessions are not ended.
Administrator and staff passwords are unaffected. Backups made before the
upgrade still contain the old password hashes and should be kept private.

Add patron usernames and six-digit passcodes in **Settings > Patron access** individually or
import a UTF-8 CSV with the header `Username,Passcode` or
`Username,Password`, up to 200 rows and 32 KB at a time. Keep leading zeros
in passcodes. Existing usernames are skipped unless the import option to
assign missing passcodes is selected; that option does not overwrite existing
passcodes. Passcodes cannot be viewed or exported. Username exports are CSV;
names that start with `=`, `+`, `-`, or `@` receive a leading apostrophe to
protect spreadsheet users. Keep CSV files containing passcodes private.

Administrators can search, rename, disable, and delete patron accounts in
Settings. Deleted accounts retain their history and reserve the username; an
active session must end before its account can be deleted. Staff can search
for an account under **Print balances** to add credit or record print charges;
charges cannot make the balance negative. New accounts receive the configured
starting print credit. Set the patron sign-in mode in **Settings > Patron access** to require
both username and passcode, username only, or passcode only. Username-only and
six-digit passcode-only sign-in are weaker than requiring both. Before choosing
passcode-only, assign every non-deleted account, including disabled accounts,
a unique passcode. Settings marks missing and duplicate passcodes. Users cannot
sign in with an unassigned passcode in a mode that requires one. Changing modes
cancels pending reservations but does not end active sessions.

Update the Windows agent and patron screen to use the selected mode. Older
workstation software still displays both fields and may require entries in
both; the dashboard enforces the selected mode. Back up
`passcode-index.key` together with its matching dashboard data; losing or
mixing up the key prevents the dashboard from starting. Keep the key and
backups private.

**Settings > Appearance** includes dashboard color choices and notification recipients and event
preferences. These notification settings are saved only; email delivery is
not implemented and no alerts are sent.

The experimental agent uses these cards for guest sign-in and session limits.
Disconnect and extension requests require the agent to check in. These flows,
daily reuse, and credit resets have not been validated.

## Workstation agent

The Windows agent runs as a service and includes experimental session control.
It must not be used to protect patron sessions or data. A self-contained
Windows installer can be built as described below; patron sign-in and session
recovery have not been validated.

1. Make the dashboard available over HTTPS on a stable server IP. The server
   certificate must include that IP address and chain to a certificate
   authority trusted by the Windows workstation. Do not disable certificate
   validation or use plain HTTP.
2. Verify and install the public authority certificate on the workstation as
   described under **Trust the authority on Windows** below.
3. In **Workstations**, choose **Agent setup** for the computer and generate
   its key. Generating a new key disables the previous one. The key is shown
   only once and must be kept private.
4. Build or publish `src\Clm.Rr.Agent` for Windows. Run the resulting agent
   with the `setup` argument from an elevated administrator terminal. Enter
   the HTTPS server URL, workstation ID, and key when prompted. The agent
   saves its configuration using Windows machine data protection and limits
   access to administrators and the system account.
5. Run the agent without arguments to report connectivity, or register it as
   a Windows service using the instructions below. Diagnostic errors are
   written to `C:\ProgramData\CLM-RR-Agent\agent.log`.

### Start the agent with Windows

The [GitHub Releases](https://github.com/cleclair-sudo/CLM-Computer-Management/releases)
page contains the self-contained Windows x64 installer when a release is
available. It is unsigned, so Windows may display a publisher warning.
Trust the verified public authority on the workstation before installing
or configuring the agent, as described below.

To create the standalone installer, use a Windows computer with the .NET 10 SDK.
Run these commands from the project directory:

```powershell
msbuild src\Clm.Rr.WindowsLogon\Clm.Rr.WindowsLogon.vcxproj /p:Configuration=Release /p:Platform=x64
dotnet publish src\Clm.Rr.Agent -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-single
dotnet publish src\Clm.Rr.Agent.Tray -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-tray
dotnet publish src\Clm.Rr.Patron -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-patron-preview
dotnet publish src\Clm.Rr.Agent.Installer -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-installer
```

Run `build-agent-installer\Clm.Rr.Agent.Installer.exe` on the workstation
and approve the Windows administrator prompt. If the authority is not yet
trusted, choose **Install trusted authority** and select its public
`authority.cer`. Obtain the SHA-256 fingerprint separately through a trusted
channel, enter it, and confirm the machine-wide trust prompt. This trust
remains even if agent installation is cancelled or fails. Then enter the
HTTPS URL, workstation ID, and one-time agent key.
Confirm the automatic sign-in, managed guest password, and separate
administrator recovery checkbox before installing.

The installer copies the agent under Program Files and creates an automatic
LocalSystem service. On updates, setup fills in the saved HTTPS URL and
workstation ID. Leave the key blank to keep the existing key, or enter a new
one to replace it. Setup replaces the agent executable and starts the service.
It preserves the staff password and diagnostic logs. A pending guest cleanup
can resume when the service starts; setup only resets the guest profile if an
administrator confirms the destructive reset prompt. Incomplete or
unexpected installations are not overwritten. If setup fails, check the
reported error and the service before retrying.

The guest cleanup task runs as LocalSystem. Its task XML omits `LogonType`;
`ServiceAccount` is a Task Scheduler API value, not a supported XML value.
If an older installer reports `(26,35):LogonType:ServiceAccount`, use the
updated installer and rerun setup. Files or service settings may already have
changed during the failed attempt; a full uninstall is not required for this
XML error.

The installer also sets up staff tray controls if they are not already
installed. On updates, it stops the installed CLM agent, tray, and patron
executables before replacing them and temporarily pauses the CLM cleanup task.
Pending cleanup state is preserved unless an administrator confirms a profile
reset, and may still block guest sign-in after the update. If an update fails
while cleanup is pending, the agent service may be
stopped and its cleanup task may remain disabled for administrator review.
After a successful update it removes leftover
CLM setup temporary files and backups from the installation folder, while keeping
configuration, passwords, and logs. It does not remove an
earlier Windows sign-in provider. Staff controls use dashboard Admin credentials
instead of a separate local staff password. The tray icon
appears after the next Windows sign-in, or you can open
`C:\Program Files\CLM-RR Agent\Clm.Rr.Agent.Tray.exe` directly.

Setup configures the patron screen to run when `LIBRARY GUEST` signs in. It
also installs/updates the CLM Windows sign-in provider and configures the managed
guest password for automatic return after cleanup. Existing Windows autologon
must be disabled before installation; the installer refuses to combine it with
the CLM sign-in provider. Install while LIBRARY GUEST is signed out and restart
Windows once to reload sign-in components. The screen and session flow
and cleanup flow are unvalidated, and desktop lockdown is not implemented.
Setup also enables the machine-wide Windows **Don't launch privacy settings
experience on user logon** policy (`DisablePrivacyExperience`). On supported
Windows editions, fresh profiles skip that privacy setup screen. This does not
choose location-service permissions or suppress every Windows/app first-run
prompt; managed policies can override it. Setup also disables the machine-wide
**Show first sign-in animation** policy (`EnableFirstLogonAnimation = 0`) so
fresh guest profiles do not show the animated "Hi" / "Just a few minutes"
sequence. Windows still initializes each fresh profile before launching the
patron screen; suppressing the animation does not guarantee an instant sign-in.
Install the update while LIBRARY GUEST is signed out for the next sign-in.

Use the Services console or `Get-Service CLMRRAgent` to inspect its status.
Do not install the service on a public workstation as a security control.

### Staff tray controls

The separate Windows tray app can start or stop the installed agent service
and edit its HTTPS URL, workstation ID, and key. To build it:

```powershell
dotnet publish src\Clm.Rr.Agent.Tray -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o build-agent-tray
```

Run `build-agent-tray\Clm.Rr.Agent.Tray.exe` on a workstation where the
agent is already installed. Approve Windows administrator access.
Setup copies the tray app into the protected agent
folder and registers it to start for users at sign-in. After signing in again,
open **Staff Login** from the tray icon or the patron screen, before or during
a patron session. Windows requests administrator approval, then the app
verifies the dashboard staff username/password over the configured HTTPS
connection using workstation credentials. An enabled dashboard Admin account
is required; Operators and the initial unchanged admin password are rejected.
Passwords are not saved locally. Login attempts share the dashboard login
rate limit. The dashboard must be online and updated to support this endpoint;
the agent service can be stopped because authentication does not use its pipe.
Close the controls to end staff access. Ctrl+Shift+L is no longer registered.
Existing local staff-password files are preserved but no longer used.
The lockdown buttons request the app blocklist and Task Manager policy on or
off. The running agent applies the request and reports status in staff controls.
The app blocklist defaults off until staff requests it. Turning off a
CLM-managed Task Manager block writes an explicit allow setting; this may
override less-specific policies. Sign out and back in for Task Manager policy
changes. These controls do not secure the sign-in screen or provide a full
Windows lockdown.

The Windows administrator permission is the security boundary, not the tray
login. Stopping the service is temporary: it starts again after a Windows
restart. Closing the tray does not stop the service. Changes to a running
agent's connection restart the service; a stopped agent stays stopped.
The installer only installs a certificate authority when explicitly requested
and confirmed. The Windows sign-in tile does
not accept the staff tray password; use a Windows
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
server certificate. If the authority changes, update workstation trust too.

New server certificates include an authority key identifier for strict TLS
clients. This change does not alter certificates already issued. If an older
server certificate is rejected for a missing authority key identifier, replace
it with a compatible certificate signed by the trusted authority, or generate
a new authority and server certificate and distribute the new authority.

For direct HTTPS with Kestrel, configure `ASPNETCORE_URLS` with both
`http://127.0.0.1:5080` and `https://0.0.0.0:5443`, and configure
`ASPNETCORE_Kestrel__Certificates__Default__Path` and
`ASPNETCORE_Kestrel__Certificates__Default__Password` for `server.pfx`.
Keep the password in a restricted service configuration, not source code or
shell history. Allow the HTTPS port only on the library network.

### Trust the authority on Windows

The certificate utility does not install trust. A Windows administrator must
decide whether to trust the authority: installing a root certificate affects
all users and applications on that computer, not just CLM-RR. Use **Install
trusted authority** in the agent installer, or use the standalone script:

1. Copy only `authority.cer` and `deploy\Trust-ClmAuthority.ps1` to the
   workstation. Never copy `authority-private.pfx`, `server.pfx`, or their
   passwords to clients.
2. Obtain the authority's SHA-256 fingerprint separately through a trusted
   channel. Use the fingerprint printed when the authority was created. To
   display it again on the server:

   ```sh
   openssl x509 -inform DER -in /private/new-clm-certs/authority.cer -noout -fingerprint -sha256
   ```

3. In an elevated Windows PowerShell window, run the script from its copied
   location, substituting the verified fingerprint and certificate path:

   ```powershell
   .\Trust-ClmAuthority.ps1 -CertificatePath 'C:\secure\authority.cer' -ExpectedSha256 'PASTE_VERIFIED_SHA256_FINGERPRINT'
   ```

   Review and confirm the machine-wide trust prompt. The script rejects a
   mismatched fingerprint, private key, non-CA certificate, or expired
   authority; it installs the verified public certificate into the local
   machine trusted root store. The agent runs as LocalSystem, so trusting
   only the current Windows user is not sufficient.
4. Use the exact IP address included in the server certificate in the agent
   URL, including port `5443` if configured. An untrusted authority, expired
   certificate, IP mismatch, or unreachable server will still cause a
   connection failure. Check `C:\ProgramData\CLM-RR-Agent\agent.log` and the
   certificate chain and firewall rather than bypassing validation.

For managed domain computers, administrators can instead distribute the
verified public authority to the computer trusted root store using
[Group Policy](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/distribute-certificates-group-policy).
If the authority changes, verify and deploy the replacement before switching
the server certificate; remove an old authority only after it is no longer
needed. Avoid trusting an authority whose private key may be compromised.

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
