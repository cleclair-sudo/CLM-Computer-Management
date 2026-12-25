---
layout: default
title: Dashboard and staff
---

# Dashboard and staff

## Staff roles

Admins can manage dashboard settings, workstations, rooms, reports, and staff
accounts. Operators can use the overview, request session extensions or
logoff, and manage print balances. Changing a staff role, disabling an
account, or resetting its password invalidates existing dashboard sessions
on their next request.

The workstation **Staff Login** requires both Windows administrator
approval and a dashboard Admin account. Dashboard credentials alone do not
currently elevate the local controls.

## Rooms and workstations

Use **Settings > Rooms & maps** to draw rooms and place workstations. Text
blocks can label areas. Save map edits before saving or removing a text block.
Move or remove a room's workstations before deleting the room.

The overview shows room maps and workstation status: green for a recently
connected agent with no reported patron session, blue for a connected agent
reporting a patron session, and red for disconnected. These are reported
states, not a live inventory. Logoff and extension are requests; the
workstation must receive them.

## Patron access and hours

Under **Settings > Patron access**, create patron accounts individually or
import a UTF-8 CSV with `Username,Passcode` or `Username,Password` headers.
Passcodes have six digits. Keep input files private.

Sign-in can require a username and passcode, a username only, or a passcode
only. Single-factor modes are weaker; passcode-only requires unique
passcodes for every non-deleted account, including disabled accounts.
Changing modes cancels pending reservations but does not end active sessions.

Configure regular and special hours under **Settings > Library hours**.
Special hours replace regular hours for the date, and opening and closing
must be on the same day. The dashboard server's local time zone is used.

Admins can configure guest-profile directories under **Settings > Patron
cleanup**. These experimental settings apply to new sessions and permanently
delete the contents of the selected directories. See
[Privacy and app cleanup](app-cleanup.html) before testing.

## Reports and notifications

Reports filter by inclusive dates and workstation and include sessions active
during the selected period. Print totals cover the complete matching session.
The dashboard does not process payments.

Appearance and notification preferences can be saved, but **email delivery
is not implemented** and no alerts are sent.
