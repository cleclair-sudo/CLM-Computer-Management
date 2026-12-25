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
credentials. Applications other than Chrome, Edge and selected Office apps
are not automatically closed and can cause cleanup to fail or recreate data.

## Limitations

The agent attempts cleanup as the guest user and keeps the Windows profile.
It refuses detected OneDrive accounts, redirected standard guest folders,
and reparse points in cleanup paths. Other synchronization software may not
be detected; deletions can propagate to the cloud. Do not test with sync
enabled. Failure can occur after some files have already been deleted.

Cleanup does not cover unlisted app data, Office recovery files outside the
selected locations, temporary files, clipboard contents or history, cloud
accounts, backups, logs, network shares, USB drives, or other disks. No app
has been verified for complete removal or secure erasure. Office sign-in may
survive but can expire or be lost, and shared Office cloud data may remain
visible to later users.

If cleanup fails or the guest signs out early, the account remains disabled
and staff must review the agent log and pending cleanup state. Do not remove
that state or re-enable the account without investigating. Existing pending
profile-deletion resets must be resolved before upgrading.

Only test with fake data in a disposable profile. Back up anything valuable,
keep a separate administrator account, and update the dashboard and agent
together. The existing patron screen is bypassable and does not enforce a
privacy boundary.

The standalone prototype remains separate and retains its own safety checks.
