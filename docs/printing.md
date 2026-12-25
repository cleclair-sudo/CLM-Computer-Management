---
layout: default
title: Printing
---

# Printing

Printing, printer restrictions, capture, and billing are experimental and
have not been runtime-tested. Windows spooler confirmation does not prove a
physical page was printed.

## Configure pricing

Under **Settings > Printing**, set the price per billed page; the default is
30 cents. Duplex jobs can be billed per sheet or per printed side. Print
balances reset to the configured starting credit at the library's closing
time, using special hours and the dashboard server's local time zone.

## Configure a workstation

An administrator uses the elevated workstation controls to name the CLM
capture queue and select an installed destination printer. The destination
must use a Standard TCP/IP port with a fixed IP address, and the Windows
**Microsoft XPS Document Writer** optional feature must be enabled.

Setup changes printer permissions, installs a native port monitor, and adds
a guest-specific outbound firewall block for the destination IP. Review
existing policies first; these controls do not cover every printing path.

## Patron flow

The patron selects the CLM queue in their application. The agent shows the
job cost and balance and reserves the full cost before submission. Initially,
use one copy and one page per sheet; unsupported or mixed-layout jobs are
rejected.

If submission is uncertain, it is not automatically retried. Staff should
inspect the destination queue before resolving the hold in the workstation's
Printing controls. The dashboard's live feed shows recent managed job
metadata, not document contents or filenames.
