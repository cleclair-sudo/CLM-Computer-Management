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

Windows controls the sign-out and sign-in transition, so the reset message
cannot hide every Windows screen and there is no fixed reset time.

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
