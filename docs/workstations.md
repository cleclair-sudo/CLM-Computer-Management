---
layout: default
title: Workstation agent
---

# Workstation agent

The Windows agent runs as a service and communicates with the dashboard over
HTTPS. Its configuration and workstation key are protected on the machine
and restricted to administrators and the system account. The agent log is
`C:\ProgramData\CLM-RR-Agent\agent.log`.

## Installation

The self-contained Windows x64 installer is published on
[GitHub Releases](https://github.com/cleclair-sudo/CLM-Computer-Management/releases)
when a release is available. It is unsigned, so Windows may show a publisher
warning. Build instructions and prerequisites are in the
[README](https://github.com/cleclair-sudo/CLM-Computer-Management#start-the-agent-with-windows).

Setup requires the dashboard HTTPS URL, workstation ID and key, an existing
local non-administrator `LIBRARY GUEST` account, and a separate Windows
administrator account. It configures a managed guest password, a Windows
sign-in provider, and scheduled tasks. Install while the guest is signed out
and restart Windows to reload sign-in components.

The provider attempts to return to the guest account after cleanup. Hold
**Shift** at the Windows sign-in screen to pause automatic sign-in and choose
an administrator account. This recovery path and the provider have not been
runtime-validated. A provider failure could affect Windows sign-in.

## Staff controls

Open **Staff Login** from the patron screen or tray. Windows requests
administrator approval, and the controls then authenticate an enabled
dashboard Admin account over HTTPS. The dashboard must be available.
`Ctrl+Shift+L` is no longer registered.

Staff controls can start or stop the service, update its connection, and
request experimental application blocking or the Task Manager policy.
Stopping the service is temporary: it starts again after a Windows restart.

## Application blocking

Workstations report registered desktop apps and common shortcuts. The
dashboard lets admins select reported identities for an experimental
AppLocker blocklist, which local staff must turn on. Inventory is incomplete,
Store apps are excluded, running apps are not stopped, and other executable
types may not be blocked.

The blocklist is intended for dedicated standalone workstations. Its
allow-all rule may conflict with or weaken other policies; conflict detection
is not a guarantee. Rules can remain if the agent stops. Do not rely on this
feature as a security boundary.
