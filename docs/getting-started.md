---
layout: default
title: Getting started
---

# Getting started

## Components

| Component | Purpose | Runs on |
| --- | --- | --- |
| Dashboard | Staff interface, records, sessions, and settings | Windows or Linux |
| Workstation agent | Connects a workstation to the dashboard | Windows |
| Patron screen | Presents sign-in and session controls | Windows guest session |
| Staff controls | Manages the local agent and selected policies | Windows, with administrator approval |

These features are experimental, and the dashboard and workstation software
must be updated together. Do not deploy them as privacy or security controls.

## Run the dashboard locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
and, from the repository directory on Windows, run:

```powershell
dotnet run --project src\Clm.Rr.Dashboard
```

Open `http://127.0.0.1:5080` on that computer. The initial username and
password are both `admin`. The first login is local-only and requires changing
the password to at least 12 characters.

## Connect a workstation

1. Make the dashboard available on a stable HTTPS address with a valid,
   trusted certificate. Do not disable certificate validation.
2. Verify and install the public certificate authority on the workstation.
   Trusting an authority affects the whole computer.
3. Add a workstation in the dashboard and use **Agent setup** to generate its
   ID and one-time key. A new key disables the previous one.
4. On the workstation, run the Windows installer with administrator approval
   and enter the HTTPS address, ID, and key.
5. Keep a separate Windows administrator account for recovery.

The installer configures the existing local, non-administrator `LIBRARY
GUEST` account for the experimental patron screen and managed sign-in.
Installation, certificate trust, and Windows policy changes need administrator
review. See [Workstation agent](workstations.html) and the
[README installation instructions](https://github.com/cleclair-sudo/CLM-Computer-Management#workstation-agent)
before making changes.

## Hosting on Ubuntu

The repository includes a systemd service and an nginx example. The service
listens on loopback by default; an HTTPS reverse proxy can expose it to the
library network. Complete the initial password change locally or through an
SSH tunnel, restrict network access, and protect the data directory and TLS
keys. Follow the [Ubuntu instructions in the README](https://github.com/cleclair-sudo/CLM-Computer-Management#host-the-dashboard-on-ubuntu).
