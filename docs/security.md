---
layout: default
title: Security and data
---

# Security and data

CLM-RR is unfinished and is not a security boundary. Patron sign-in, profile
cleanup, app blocking, printing restrictions, and recovery have not been
validated for public use.

## Dashboard access

- Change the initial admin password before network access and create separate
  staff accounts with appropriate roles.
- Use HTTPS for network access. Verify the public authority certificate
  through a separate trusted channel before installing it.
- Restrict the dashboard and HTTPS port to the library network. A reverse
  proxy must replace untrusted forwarded headers.
- Protect dashboard data, authentication keys, certificates, and backups.
  Keep the certificate authority's private key off workstations.

## Workstations

Use a local non-administrator `LIBRARY GUEST` account and keep a separate
Windows administrator account for recovery. The guest screen and shortcut
handling can be bypassed. The Windows administrator approval prompt is the
boundary for staff controls; a dashboard password does not replace it.

Application blocking and printing restrictions are experimental, may conflict
with existing policies, and do not cover every application or printer.
Review machine-wide certificate and Windows policy changes before setup.

## Privacy limits

Current cleanup attempts to empty configured guest-profile directories. It
does not securely erase storage or remove unlisted files, online data, backups,
or system logs. An app's local and cloud data can have different lifetimes.
See [Privacy and app cleanup](app-cleanup.html) for details.

The shared library Office account can expose its OneDrive files to patrons
using that account. Removing local files does not remove cloud copies.
