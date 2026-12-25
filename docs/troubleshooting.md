---
layout: default
title: Troubleshooting
---

# Troubleshooting

## Workstation is not ready

Check `C:\ProgramData\CLM-RR-Agent\agent.log`, the `CLMRRAgent` Windows
service, dashboard connectivity, and pending profile cleanup. The agent
keeps CLM sign-in unavailable while recovery is pending. Do not manually
delete the cleanup state or re-enable the guest account without reviewing
the profile and the failure.

When cleanup is pending, the installer offers an optional guest profile reset.
If confirmed, it attempts to delete and recreate the guest profile, including
its local files, app data and sign-ins. Cloud-synced deletions can also affect
online files. Back up important data and disconnect sync first. Declining
preserves the pending state. If recovery fails, the state is retained and the
agent service may be stopped and its cleanup task disabled. The recovery path
is experimental and has not been runtime-tested.

The guest normally remains signed in after cleanup succeeds or fails. The
agent displays an error and retries failed cleanup. Windows or a person can
still end the Windows session. There is no fixed reset time.

## Administrator recovery

At the Windows sign-in screen, hold **Shift** to pause the CLM automatic guest
sign-in and choose the separate Windows administrator account. The provider
and this recovery path are unvalidated. If automatic sign-in fails, inspect the
log and guest credentials before retrying setup.

## Dashboard connection or certificate errors

Confirm the dashboard is reachable over HTTPS, the server certificate covers
the exact address, and its verified authority is trusted in the Windows
computer store. Check certificate expiration and firewall rules. Do not
bypass certificate validation.

The Ubuntu service listens on loopback by default; review the proxy and
service logs if connecting from another computer. See the
[server setup notes](https://github.com/cleclair-sudo/CLM-Computer-Management#host-the-dashboard-on-ubuntu).

## Printing

For an uncertain print submission, inspect the destination queue before
confirming or releasing the hold in staff controls. Do not assume a spooler
confirmation means paper was printed.

## App blocking

Check staff controls and the agent log for policy conflicts or application
identity errors. AppLocker rules can remain active if the service stops.
The inventory and blocklist are incomplete and do not secure every launch path.
