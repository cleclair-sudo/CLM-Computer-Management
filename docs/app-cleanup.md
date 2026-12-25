---
layout: default
title: Privacy and app cleanup
---

# Privacy and app cleanup

The same-profile reset is experimental and has **not been runtime-tested**.
Do not use it to protect patron data or on a workstation in public service.

## Dashboard settings

Administrators can choose **Settings > Patron cleanup** and enter one
directory per line, relative to the guest profile. For example,
`AppData\Local\ExampleApp\Cache` targets that folder inside `LIBRARY GUEST`.
The contents of each selected directory are permanently deleted. Paths
cannot target another drive, the profile root, or broad `AppData` roots.
Overlapping paths are rejected. The agent snapshots the settings when each
session begins; changes apply to new sessions.

The defaults cover Desktop, Documents, Downloads, Pictures, Music, Videos,
Chrome and Edge user data, Office `UnsavedFiles`, and Windows recent items.
This also removes library-owned files, shortcuts and browser settings in
those folders. Custom paths can remove application settings or Office
credentials. Applications not specifically managed by the cleanup process
are not automatically closed and can cause cleanup to fail or recreate data.

Administrators can enable private browsing for Chrome and Edge in Settings >
Patron cleanup. Enabled browsers keep their profile and settings, use forced
private browsing, disable browser sign-in and sync, and request clearing of
history, cookies, cache, saved passwords and autofill when they close normally.
Edge also clears site permissions. CLM asks the browser to close normally;
cleanup stops if a managed browser remains open. Browser crashes, forced
termination, existing policies or existing data can prevent complete cleanup.
The Edge first-run screen and default-browser prompts are suppressed where
supported; Chrome's first-run or other browser prompts may still appear.
These controls are untested and are not a privacy boundary.

Enabling a browser removes its default profile directory from the cleanup
list. Custom overlapping paths must be removed separately. Disabling a
browser does not add its directory back, so browsing data may remain until
staff change the cleanup settings. Update the dashboard and all agents before
enabling this feature; older agents are blocked from starting new sessions
while it is enabled.

Administrators can also configure curated application baselines. They are
applied for the guest after cleanup and before a new session, not copied from
an existing app profile. Firefox can be forced into private browsing and configured to clear
selected categories at normal exit. The private-mode policy requires Firefox
130 or ESR 128.3 or newer; before Firefox 136 or ESR 140, clearing history
also clears form history. Firefox accounts and its password manager are
disabled. Before and after a managed session, CLM deletes Firefox's saved
login files and recognized local backups from registered profiles inside the
standard Firefox data directory, as well as profiles under its standard
Profiles folder and Microsoft Store Firefox packages. This permanently deletes
any pre-existing saved passwords in those profiles. A registered profile
outside the supported location, an unsafe link, or a deletion failure blocks
session preparation or cleanup; staff must investigate. Certificates and
other Firefox settings are not intentionally deleted. CLM cannot identify
unregistered profiles opened through command-line options, password-manager
extensions, exported passwords, Firefox cloud data, or other backups, so it
cannot guarantee those copies are gone. Conflicting Windows
policies block session preparation; other Firefox policy sources or abnormal
exit can still affect behavior. Firefox must be closed when the session is
prepared so that it picks up the policy on startup.

Office 16 can skip its start screen and limit recent items in Word, Excel
and PowerPoint. Reader DC and LibreOffice can also have recent-item limits.
The Reader preference is reapplied during cleanup and restored to its
previous value when disabled; it is not locked during a session. LibreOffice
support depends on its Windows registry policy backend. Recent-item limits do
not guarantee removal of existing history. Office identity data is not
intentionally changed. Managed Firefox, Reader and LibreOffice windows are
asked to close in the guest session; cleanup fails if they do not exit.
These settings are experimental, version-dependent, and not runtime-tested.
Older agents cannot start sessions after baseline settings have been saved.
Chrome and Edge currently use fixed clearing policies rather than separate
category controls.

## Limitations

The agent attempts cleanup as the guest user and keeps Windows signed in
after a successful reset or a cleanup failure. On failure it blocks the next
CLM sign-in and displays an error, but its screen is bypassable.
It allows cleanup while OneDrive is configured, so deletions in selected
synced folders can remove files online and on other devices. It still refuses
redirected standard guest folders and reparse points in cleanup paths, except
junctions named `My Music`, `My Pictures`, and `My Videos` directly inside Documents. Those junctions'
targets are not verified; they are left in place and never followed. Select
Music, Pictures and Videos separately to clean those folders. Other
synchronization software may not be detected; deletions can propagate to the
cloud. Failure can occur after some files have already been deleted.

Cleanup does not cover unlisted app data, Office recovery files outside the
selected locations, temporary files, clipboard contents or history, cloud
accounts, backups, logs, network shares, USB drives, or other disks. No app
has been verified for complete removal or secure erasure. Office sign-in may
survive but can expire or be lost, and shared Office cloud data may remain
visible to later users.

If cleanup fails or the guest signs out early, the account remains disabled
and staff must review the agent log and pending cleanup state. Do not remove
that state or re-enable the account without investigating. The installer can
offer a destructive profile reset after confirmation. It deletes local files
and sign-ins and may affect cloud-synced data; back up and disconnect sync first.

Only test with fake data in a disposable profile. Back up anything valuable,
keep a separate administrator account, and update the dashboard and agent
together. The existing patron screen is bypassable and does not enforce a
privacy boundary.

The standalone prototype remains separate and retains its own safety checks.
