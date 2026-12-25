---
layout: default
title: Patron sessions
---

# Patron sessions

The patron screen runs in the local `LIBRARY GUEST` Windows account. Depending
on the dashboard setting, a patron enters a username, a six-digit passcode,
or both. The dashboard checks configured hours and session availability.

During a session, the patron can use the desktop and select **Exit**. The
agent also handles session expiration and dashboard logoff requests.
These paths have not been validated. The screen and shortcut suppression are
bypassable and are not a Windows lockdown.

During an active patron session, the patron screen attempts to cancel a normal
Windows sign-out request and start CLM cleanup instead. Windows can still force
sign-out, including when the patron screen is not running. Sign-out requests
are not redirected while staff controls are open.

## Experimental reset

Before granting a session, the agent records the dashboard cleanup directories
and temporarily disables guest sign-in. When the session ends, it attempts to
clean those directories in the guest session. If cleanup succeeds, Windows
stays signed in and the patron sign-in screen returns.

A scheduled task can complete a successful cleanup after an unexpected sign-out.
If cleanup fails, the agent leaves Windows signed in, shows an error, and blocks
the next CLM sign-in while it retries. If the Windows session ends before
cleanup succeeds, the guest remains disabled and an administrator must review
the agent log and recovery state. The screen is bypassable and does not
guarantee privacy. Do not delete the state or re-enable the account without
investigating. The installer
can offer a destructive profile reset after confirmation; this deletes local
files and sign-ins and is not a same-profile reset.

Office sign-in may survive but is not guaranteed. This reset has not been
runtime-tested and does not guarantee patron privacy. See
[Privacy and app cleanup](app-cleanup.html) for its scope and limitations.
