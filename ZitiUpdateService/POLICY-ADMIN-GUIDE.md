# Ziti Desktop Edge for Windows — Administrator Policy Guide

Ziti Desktop Edge for Windows (ZDEW) can be managed by IT administrators via Windows
registry policy keys. Policy can be deployed through Group Policy Objects (GPO), Microsoft
Intune, any MDM tool that writes the registry, or directly with `reg.exe` / PowerShell.

Once policy is applied:

- The **monitor service** (`ziti-monitor`) enforces policy server-side — any attempt to
  change a locked setting via the UI is rejected with `MANAGED_BY_POLICY`.
- The **UI** disables locked controls and shows a **"Managed by your organization"**
  banner on the Automatic Upgrades screen.
- Policy changes are detected **live** — no service restart required.

---

## Quick start

On a test or production endpoint, run this PowerShell snippet **elevated** to set the
most common policies:

```powershell
$reg = 'HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-monitor-service'
New-Item -Path $reg -Force | Out-Null
New-ItemProperty -Path $reg -Name AutomaticUpdatesDisabled -PropertyType DWord  -Value 0 -Force | Out-Null
New-ItemProperty -Path $reg -Name AutomaticUpdateURL       -PropertyType String -Value 'https://get.openziti.io/zdew/stable.json' -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowStart   -PropertyType DWord  -Value 22 -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd     -PropertyType DWord  -Value  6 -Force | Out-Null
```

That pins the update stream, enables automatic updates, and restricts installs to 22:00–06:00 local.

Within ~30 seconds (next update-timer tick) the running service picks up the change. The
user sees a "Managed by your organization" banner in the ZDEW UI. See
[Verifying policy is applied](#verifying-policy-is-applied).

---

## Registry layout

Policy lives under three subkeys of `HKLM\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge
for Windows\`:

| Subkey | Consumer | Purpose |
|---|---|---|
| `ziti-monitor-service` | `ziti-monitor` service | Update/install behavior |
| `ui` | ZDEW UI | UI-only settings (e.g. default ext-auth provider) |
| `ziti-edge-tunnel` | `ziti` service and ZDEW UI | Identity policies: networks to join, add and remove locks |

The parent path (`HKLM\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows`) is
the Windows standard managed-policy hive. Admins don't need to create it manually; ADMX
ingestion (GPO / Intune) or the `New-Item -Force` PowerShell creates it on first use.

Registry writes are ACL'd such that only administrators can modify them — this is
standard `HKLM\SOFTWARE\Policies\...` protection from Windows.

---

## Settings reference

### `ziti-monitor-service` subkey

| Value name | Type | Units / range | Default | Effect when set |
|---|---|---|---|---|
| `AutomaticUpdatesDisabled` | DWORD | `0` or `1` | `0` (enabled) | `1` = master kill-switch: no update checks, no installs, update UI hidden |
| `AutomaticUpdateURL` | String | URL | OpenZiti stable stream | Pin the release-stream JSON the service fetches |
| `UpdateTimer` | DWORD | seconds, min 600 | 600 (10 min) | How often the service polls for updates (values < 600 are clamped to 600) |
| `InstallationReminder` | DWORD | seconds | 86400 (24 h) | How often to re-remind the user about a pending update |
| `InstallationCritical` | DWORD | seconds | 604800 (7 d) | Age at which a pending update becomes "critical" and auto-installs without user action |
| `AlivenessChecksBeforeAction` | DWORD | count, min 1 | 12 | Consecutive ziti-edge-tunnel health-check failures before forcing a restart |
| `DeferInstallToRestart` | DWORD | `0` or `1` | `0` | `1` = don't install immediately; stage the installer to run at next system restart |
| `MaintenanceWindowStart` | DWORD | hour 0–23 | unset | Start hour (local time) of the allowed install window |
| `MaintenanceWindowEnd` | DWORD | hour 0–23 | unset | End hour (local time) of the allowed install window |
| `MaintenanceWindowFrequency` | DWORD | `0`=Daily, `1`=Weekly, `2`=Monthly | `0` (Daily) | Cadence on which the maintenance window applies |
| `MaintenanceWindowDayOfWeek` | DWORD | `0`=Sun .. `6`=Sat | unset | Day of week (Weekly, or Monthly+ByWeekday) |
| `MaintenanceWindowDayOfMonth` | DWORD | `1`-`28`, or `32` = last day | unset | Day of month (Monthly+ByDate only) |
| `MaintenanceWindowMonthlyMode` | DWORD | `0`=ByDate, `1`=ByWeekday | `0` (ByDate) | Selects which Monthly sub-pattern to use |
| `MaintenanceWindowMonthlyOrdinal` | DWORD | `1`=First..`4`=Fourth, `5`=Last | unset | Nth-weekday selector (Monthly+ByWeekday only) |

### `ui` subkey

| Value name | Type | Effect |
|---|---|---|
| `DefaultExtAuthProvider` | String | Pins the default external authentication provider in the identity enrollment screen. User cannot change it. |

### `ziti-edge-tunnel` subkey

| Value name | Type | Effect |
|---|---|---|
| `DisableAddIdentity` | DWORD | Nonzero turns adding identities off, except for the networks under `Networks`. |
| `DisableRemoveIdentity` | DWORD | Nonzero turns removing off for identities on a `Networks` controller. |
| `Networks` (subkey) | String values, any names | One network per value: an enrollment link or a network JWT. |
| `AllowedCAs` (subkey) | String values, any names | One CA SHA-256 fingerprint per value. Only networks whose CA bundle chains to a listed CA are allowed. |
| `InterceptOnly` | DWORD | Nonzero stops the device hosting services, 0 lets it host. Absent leaves the user's choice. |

See [Identity policies](#identity-policies) for the behavior.

### Value type notes

- **DWORD** — 32-bit integer. In `reg.exe`: `/t REG_DWORD`. In PowerShell:
  `New-ItemProperty ... -PropertyType DWord`.
- **String** — plain text. In `reg.exe`: `/t REG_SZ`. In PowerShell:
  `-PropertyType String`.
- Writing the wrong type is silently ignored (the service stays on its default). ADMX
  templates enforce correct types automatically.

---

## Identity policies

The identity policies live under `HKLM\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for
Windows\ziti-edge-tunnel`, in the GPO editor under **NetFoundry → Ziti Desktop Edge for Windows →
Identities**. They match the managed app configuration of Ziti Desktop Edge for macOS (`networks`,
`disableAddIdentity`, `disableRemoveIdentity`, `allowedCAs`).

Both the `ziti` service and the UI read the key, every time they need it: the service on each add,
enroll, load or remove command, the UI each time its window is activated and before each add, enroll
or forget. A change applies to the next action with no restart.

### Networks

Each String value under the `Networks` subkey is one network, whatever its name (the ADMX list names
them `1`, `2`, ...). A value is either:

- an enrollment link, `ziti://enroll?controller=<https URL>[&provider=<name>][&type=cert|token]`, the
  same link a user can open from a browser. A blank `provider` or `type` counts as not set, or
- a network JWT, as the controller serves it from `/edge/client/v1/network-jwts` or
  `ziti edge list network-jwts`. A one-time enrollment token is invalid here, since one policy is
  shared by many devices.

A controller matches when its host (case ignored) and port (443 when not given) are equal. A network
JWT's controller is its `iss` claim. An identity is on a configured network when any controller URL
in its config file matches.

Each network with no identity yet shows a row at the top of the identity list with the controller's
host, its URL and a **PENDING** toggle. Nothing enrolls until the user clicks the row: a link entry
runs the same flow as opening the link, with its provider and type. A network JWT entry runs that
flow for the JWT's controller, and the user picks the provider and type. A pending row works while
adding identities is turned off. Opening a link or JWT for a configured network that already has an
identity opens that identity and adds nothing.

An invalid value (neither a link nor a network JWT, a one-time token, or not a String) is skipped and
logged at WARN with its value name. The other values still apply. When two values name the same
controller, the first by value name (sorted without case) wins.

### Locks

- `DisableAddIdentity` nonzero: the **ADD** button is grayed with the tooltip "Adding identities is
  managed by your organization." A link or JWT for any network not under `Networks` is refused with
  that message. The `ziti` service refuses the add, enroll and load commands for such a controller too,
  so adding without the UI fails the same way, logged at INFO with the controller.
- `DisableRemoveIdentity` nonzero: for an identity on a configured network, **Forget This Identity** is
  replaced by "Managed by your organization", and the `ziti` service refuses to remove it with
  "Removing this identity is turned off by your organization.", logged at INFO with the identifier.
  Identities on other networks can still be forgotten.

Unlike the update settings, a `DisableAddIdentity` or `DisableRemoveIdentity` value of the wrong type
counts as on, so a mistake in the policy does not lift a lock. A policy key that exists but cannot be
read also keeps both locks on.

Deleting the key lifts both locks. Every identity stays enrolled, including the ones added for
`Networks`.

### What the locks do not do

- A user can still turn an identity off, or disconnect the tunnel.
- `DisableRemoveIdentity` covers only identities on a `Networks` controller.
- An identity is never enrolled or removed by the policy itself: PENDING rows wait for the user's click, and
  removing a network from `Networks` leaves its identity in place.

```powershell
$reg = 'HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-edge-tunnel'
New-Item -Path "$reg\Networks" -Force | Out-Null
New-ItemProperty -Path $reg -Name DisableAddIdentity    -PropertyType DWord -Value 1 -Force | Out-Null
New-ItemProperty -Path $reg -Name DisableRemoveIdentity -PropertyType DWord -Value 1 -Force | Out-Null
New-ItemProperty -Path "$reg\Networks" -Name 1 -PropertyType String -Value 'ziti://enroll?controller=https://ctrl.example.com' -Force | Out-Null
```

### Allowed networks

Each String value under the `AllowedCAs` subkey is the SHA-256 fingerprint of one CA certificate,
whatever its name (the ADMX list names them `1`, `2`, ...). Hex in any case, colons optional:
`5C2E80D5...` and `5c:2e:80:d5:...` are the same entry. An invalid value is skipped and logged at WARN
with its value name.

An identity is allowed when its network's CA bundle is not empty and every certificate in it is
listed, or chains within the bundle to a listed one. Listing a network's root CA therefore allows its
intermediates. A chain is checked at times inside each certificate's own validity, so an expired
certificate in the bundle does not block on its own. Only the `ziti` service reads `AllowedCAs`, on
every check:

- Load: a blocked identity is not loaded, logged at INFO with its identifier and the CA that is not
  allowed. Its files are kept. The UI shows "Blocked by your organization" in place of its on/off
  state, and turning it on is refused with "This network isn't allowed by your organization."
- Add and enroll: the network's published CA bundle is checked before any sign-in, and the enrolled
  identity again when enrollment finishes. A refused enrollment keeps no key or certificate, and the
  UI shows "This network isn't allowed by your organization."
- Refresh: when the controller sends a new CA bundle that is not allowed, the identity stops until the
  service restarts.

A subkey with no values turns the policy off, as no subkey does. A subkey whose values are all invalid
allows no network. Deleting the subkey allows every network again,
and the identities it blocked load at the next service restart, with none lost. A policy change
applies to the next load, add, enroll, turn-on or refresh: identities already running keep running
until the service restarts.

To get a fingerprint, take the CA certificates from whoever runs the network. A controller also
serves its bundle, base64 PKCS#7, at `https://<controller>/.well-known/est/cacerts`, usually under a
certificate Windows does not trust: a copy fetched that way (`curl.exe -k -o cacerts.b64 <URL>`) must
match the operator's before it is listed. This lists each certificate's SHA-256 (Windows PowerShell
5.1):

```powershell
$bundle = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2Collection
$bundle.Import([Convert]::FromBase64String((Get-Content -Raw .\cacerts.b64)))
$bundle | ForEach-Object { $_.Subject + '  ' + $_.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) }
```

The self-signed entry (subject equal to issuer) is the root to list. For a CA certificate in a PEM
file, convert it to DER first, since `certutil -hashfile` hashes the file as it is:

```powershell
certutil -decode root-ca.pem root-ca.der
certutil -hashfile root-ca.der SHA256
```

`openssl x509 -in root-ca.pem -noout -fingerprint -sha256` gives the same value with colons.

To rotate a network's CA, add the new CA's fingerprint before the controller starts serving the new
bundle, keep the old one until every identity has refreshed to the new bundle, then remove the old one.
During the overlap the bundle holds both CAs, and each must be listed or chain to a listed one.

```powershell
$reg = 'HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-edge-tunnel'
New-Item -Path "$reg\AllowedCAs" -Force | Out-Null
New-ItemProperty -Path "$reg\AllowedCAs" -Name 1 -PropertyType String -Value '5C2E80D57C3BCEEFB4EED15C1ECC900590C39CC92979626F8F1DF13DCA9F6EAA' -Force | Out-Null
```

### Intercept only

An intercept-only device reaches services but hosts none, whatever its identities may bind. Users turn
it on and off with **Intercept Only** in Tunnel Config, which the `ziti` service saves. The
`InterceptOnly` DWORD overrides that choice:

- Nonzero, or a value that is not a DWORD: intercept only is on.
- `0`: intercept only is off, and the device hosts what its identities may bind.
- Absent: the user's saved choice applies.

When the value is set, the **Intercept Only** box shows it, is disabled, and has the tooltip "Managed
by your organization". The service refuses a change from any client, the UI or `ziti-edge-tunnel
set_intercept_only`, with "Intercept only is set by your organization.", and leaves the user's saved
choice as it was. Unlike the other identity policies, the service watches this value: writing or
deleting it switches the mode within seconds, and deleting it brings back the user's choice.

While intercept only is on, the main window shows "Connected (intercept only)" under the connected
time, and a service an identity may bind shows "BIND (not hosted)".

A service started with `run-intercept` never hosts, so `0` does not make it host.

```powershell
$reg = 'HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-edge-tunnel'
New-ItemProperty -Path $reg -Name InterceptOnly -PropertyType DWord -Value 1 -Force | Out-Null
```

---

## Precedence

For every setting the effective value is resolved in this order:

1. **Registry policy** (if present) — locks the setting; user cannot change it via UI.
2. **`settings.json`** (user-changeable via the UI) — whatever the user last saved.
3. **`App.config` default** (shipped with the installer) — fallback.

Remove a policy value and the setting falls through to whatever `settings.json` held
most recently, or to the `App.config` default if the user never set it.

---

## Maintenance window

The maintenance window constrains **when installs actually run**. It does not affect
update-check polling.

- Both `MaintenanceWindowStart` and `MaintenanceWindowEnd` are hours in local time
  (0–23).
- `start == end` (e.g. both `0`, or both `10`) means **"any time"** — install whenever.
- `start < end` — install window is `start ≤ hour < end` (for example, `9`–`17` is
  09:00–17:00, including 09:xx but not 17:xx).
- `start > end` — window crosses midnight (for example, `22`–`6` is 22:00–06:00,
  excluding 06:xx).
- If only one of `Start`/`End` is set, the service treats the window as "any time"
  (both must be set to take effect).

When a user clicks **Perform Update** outside the window, the install is deferred
and scheduled for the next window opening. The UI status shows
**"Update scheduled for maintenance window"**.

### Frequency: Daily / Weekly / Monthly

The hour-of-day window above defines **when** within a qualifying day. The cadence
fields decide **which** calendar days qualify:

- `MaintenanceWindowFrequency=0` (Daily) -- every day qualifies. Most fleets that want
  nightly updates use this.
- `MaintenanceWindowFrequency=1` (Weekly) -- only the day matching
  `MaintenanceWindowDayOfWeek` qualifies (0=Sunday .. 6=Saturday). Typical for agencies
  with a weekly change window (e.g. Sunday night).
- `MaintenanceWindowFrequency=2` (Monthly) -- behavior depends on
  `MaintenanceWindowMonthlyMode`. See "Monthly: ByDate vs ByWeekday" below.

### Cadence vs SLA

The cadence chooses the **preferred** install slot. The SLA backstop is
`InstallationCritical`: once a release age crosses that threshold the install
force-fires within 30 seconds **regardless of cadence**, even if the qualifying
day is weeks away. Use cadence for "when we'd rather patch" and `InstallationCritical`
for "but no later than." See the "Recommended settings for regulated fleets" appendix
below for framework-aligned presets (CJIS 30d, DISA STIG 21/30, PCI 30d, NIST 800-53
30d, NERC CIP 35d).

### Monthly: ByDate vs ByWeekday

Mirrors SCCM Maintenance Window's "Monthly by date" / "Monthly by day of week" split.

`MaintenanceWindowMonthlyMode=0` (ByDate) uses `MaintenanceWindowDayOfMonth`. Valid
values are `1`-`28` plus `32` (sentinel = last day of current month). Range stops at
28 so February is always representable; `32` lets the evaluator resolve to the actual
last day at runtime, so the same policy works in Feb (28/29) and Dec (31). Common in
financial / billing-aligned change windows, K-12 SLED, "1st of month" / EOM patterns.

`MaintenanceWindowMonthlyMode=1` (ByWeekday) uses `MaintenanceWindowMonthlyOrdinal`
(1=First .. 4=Fourth, 5=Last) combined with `MaintenanceWindowDayOfWeek` to express
"Nth weekday of month." Common in SCCM-managed shops, public safety / PSAP, CJIS-bound
agencies, DoD/DISA, HITRUST.
*Third Tuesday* (Ordinal=3, DayOfWeek=2) = Patch Tuesday. *Last Friday* (Ordinal=5,
DayOfWeek=5) is a common remediation slot. **"Last" is NOT equivalent to "Fourth"**:
roughly a third of months have a fifth weekday-of-X, and "Fourth Friday" in those
months fires a week early.

When an update is detected outside a qualifying day, the install waits for the next
qualifying day's window. **The `InstallationCritical` age threshold still wins**: once
a release age crosses that threshold the install force-fires regardless of cadence.

Example -- "Patch Tuesday + 7 (third Wednesday), 22:00-06:00 local, with a 30-day
hard SLA":

```powershell
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2  -Force | Out-Null  # Monthly
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 1  -Force | Out-Null  # ByWeekday
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyOrdinal -PropertyType DWord -Value 3  -Force | Out-Null  # Third
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfWeek      -PropertyType DWord -Value 3  -Force | Out-Null  # Wednesday
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value 22 -Force | Out-Null  # 22:00
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value  6 -Force | Out-Null  # 06:00 (crosses midnight)
New-ItemProperty -Path $reg -Name InstallationCritical            -PropertyType DWord -Value 2592000 -Force | Out-Null  # 30 d
```

Example -- "Last Sunday of the month, 02:00-04:00 (PSAP overnight slot)":

```powershell
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2  -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 1  -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyOrdinal -PropertyType DWord -Value 5  -Force | Out-Null  # Last
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfWeek      -PropertyType DWord -Value 0  -Force | Out-Null  # Sunday
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value  2 -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value  4 -Force | Out-Null
```

---

## Deferred-install-to-restart

When `DeferInstallToRestart=1` and the user clicks **Perform Update** (or an install is
triggered automatically), the service does **not** run the installer immediately.
Instead:

1. The installer EXE is downloaded and hash-verified in the background.
2. A Task Scheduler task is registered at
   `Task Scheduler Library\NetFoundry\ZitiDesktopEdge-PendingUpdate`. Trigger:
   "At system startup". Run as: SYSTEM. Run level: Highest.
3. On the next system reboot, the task fires the installer silently before the user
   logs in.
4. When the service starts back up it detects and removes the stale task.

Use this when you want to avoid disrupting user sessions with ziti-monitor restarts
during work hours.

---

## Critical-install threshold

`InstallationCritical` (seconds, default 7 days) controls at what age a release
becomes "critical". Once `now > release_publish_time + InstallationCritical`, the
service auto-installs the release without waiting for a user click.

- Set low (e.g. `86400` = 1 day) to force fast rollout of security fixes.
- Set high to give users plenty of lead time.

> **Warning — `InstallationCritical=0` is dangerous.** A value of `0` means *every*
> release becomes immediately critical, because the check `now > publish + 0` is
> always true. Every published version auto-installs on the next poll cycle, with no
> opportunity for staged rollout. Use a non-zero value unless you specifically want
> this.

### Suppress all automatic installs (911 / PSAP / air-gapped lockdown)

For fleets that must never auto-install updates without manual approval (911 / PSAP
dispatch, classified air-gapped, regulatory hold), combine an astronomically large
`InstallationCritical` with `DeferInstallToRestart`:

```powershell
$reg = "HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-monitor-service"
# ~68 years -- no release ever ages into "critical"
New-ItemProperty -Path $reg -Name InstallationCritical  -PropertyType DWord -Value 2147483647 -Force | Out-Null
# Never install live; always stage for next restart
New-ItemProperty -Path $reg -Name DeferInstallToRestart -PropertyType DWord -Value 1          -Force | Out-Null
```

What this does:
- Updates are still detected, downloaded, verified, and signature-checked on the normal poll cadence.
- The user is still notified that an update is available.
- The installer is staged via the `NetFoundry\ZitiDesktopEdge-PendingUpdate` scheduled task,
  which only fires on next system restart — and only if the admin has not removed the policy.
- The `InstallationCritical` age threshold never trips, so the critical-bypass path that would
  otherwise force-install never executes either.
- There is no server-side signal that can override this. Removing the policy (or lowering
  `InstallationCritical`) is the only way to permit installs again.

Pair this with `AutomaticUpdatesDisabled=0` (or unset) so the *detection* side keeps working —
otherwise the client doesn't even know an update exists.

---

## Deployment methods

### 1. Group Policy (ADMX)

ADMX/ADML templates are included in `ZitiUpdateService\windows\gpo\`.

1. On a domain controller (or any machine with GPMC):
   - Copy `NetFoundry.ZitiMonitorService.admx` to
     `C:\Windows\PolicyDefinitions\` (or your central store:
     `\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions\`).
   - Copy `en-US\NetFoundry.ZitiMonitorService.adml` to the matching `en-US`
     subfolder.
   - Repeat for `NetFoundry.ZitiDesktopEdgeUI.admx` / `.adml`.
2. Open **Group Policy Management Editor** for the target GPO.
3. Navigate to **Computer Configuration → Policies → Administrative Templates →
   NetFoundry → Ziti Desktop Edge for Windows**.
4. Configure the settings you want to enforce.
5. Run `gpupdate /force` on a test endpoint and verify.

### 2. Microsoft Intune

Intune can ingest the same ADMX files:

1. **Microsoft Intune admin center → Devices → Configuration profiles → Create
   profile → Windows 10 and later → Templates → Custom**.
2. Under **OMA-URI**, add an entry that ingests the ADMX (using the
   `./Vendor/MSFT/Policy/ConfigOperations/ADMXInstall/...` path), or use
   **Import ADMX** under **Settings Catalog** if available.
3. Once ingested, the NetFoundry settings appear in the Settings Catalog
   picker. Create a policy and assign it to device groups.

With a custom OMA-URI, the identity policies are set under
`./Device/Vendor/MSFT/Policy/Config/NetFoundry~Policy~CAT_ZitiDesktopEdgeIdentities/`, data type String:

| OMA-URI ends with | Value |
|-------------------|-------|
| `ZDEID_DisableAddIdentity` | `<enabled/>` or `<disabled/>` |
| `ZDEID_DisableRemoveIdentity` | `<enabled/>` or `<disabled/>` |
| `ZDEID_InterceptOnly` | `<enabled/>` or `<disabled/>` |
| `ZDEID_Networks` | `<enabled/><data id="Networks_List" value="..."/>` |
| `ZDEID_AllowedCAs` | `<enabled/><data id="AllowedCAs_List" value="..."/>` |

The `value` of a list is pairs: a name, then the network or fingerprint, each separated by `&#xF000;`. The name
becomes the registry value name. An odd number of entries fails with error 500. Write a `&` in a link as `&amp;`.
For example:

```xml
<enabled/><data id="Networks_List" value="company&#xF000;ziti://enroll?controller=https://ctrl.example.com&amp;type=cert&#xF000;partner&#xF000;ziti://enroll?controller=https://partner.example.com"/>
<enabled/><data id="AllowedCAs_List" value="company&#xF000;5C2E80D57C3BCEEFB4EED15C1ECC900590C39CC92979626F8F1DF13DCA9F6EAA"/>
```

Each assignment replaces the whole list. Removing the assignment deletes the policy's values.

### 3. Mobile Device Management (generic MDM)

Any MDM that supports writing arbitrary registry values can set these keys directly.
The target path is:

```
HKLM\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\{subkey}
```

### 4. Direct registry (scripts / manual)

Useful for testing, lab deployments, or scenarios without MDM/AD. PowerShell:

```powershell
$reg = 'HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-monitor-service'
New-Item -Path $reg -Force | Out-Null
New-ItemProperty -Path $reg -Name AutomaticUpdatesDisabled -PropertyType DWord -Value 1 -Force
```

Or `reg.exe`:

```cmd
reg add "HKLM\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-monitor-service" ^
    /v AutomaticUpdatesDisabled /t REG_DWORD /d 1 /f
```

A helper script is included at
`ZitiUpdateService\windows\gpo\Set-PolicyRegistryValues.ps1` that wraps these registry
writes with parameter validation.

---

## How policy changes are detected at runtime

The `ziti-monitor` service uses two mechanisms to pick up policy changes without
requiring a restart:

- **WMI registry tree watcher** — registered against
  `HKLM\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\`. Fires on any
  value create / modify / delete anywhere under that key. Debounced to 500 ms so
  rapid changes (e.g. writing many values in sequence) collapse into one reload.
- **Startup poll timer** — when the service starts and the policy key doesn't exist
  yet (common during boot, before Group Policy has applied), it polls every 5 s for
  up to 2 minutes. As soon as the key appears, policy is loaded and the update
  check proceeds.

### One important caveat

If the policy key is **absent** when the service starts (or is deleted at runtime),
the WMI watcher is torn down — there's no key to watch. The watcher is re-created on
the next update-timer cycle if the key is detected. So **the very first policy write
after a wipe (or from scratch) can take up to one update-timer interval (default
~10 min) to take effect**. Subsequent writes to an existing key are detected in
~1 second.

---

## Verifying policy is applied

### Service log

The monitor service logs every policy reload. Find the log at:

```
C:\Program Files (x86)\NetFoundry Inc\Ziti Desktop Edge\logs\ZitiMonitorService\ZitiUpdateService.log
```

Look for:

```
INFO  Policy overrides loaded: AutomaticUpdatesDisabled=False, AutomaticUpdateURL=<your URL>, ...
```

Every registry value you wrote should appear in this line. Values not written show
as `(not set)`.

### UI

Open ZDEW → hamburger menu → **Automatic Upgrades**. With policy applied:

- A **"Managed by your organization"** banner appears at the top.
- Locked controls are greyed out and non-interactive.
- Effective values shown in the UI reflect the policy values, not the user's
  `settings.json`.

### PowerShell check

```powershell
Get-ItemProperty 'HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-monitor-service'
```

Returns the values you wrote.

---

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| Banner doesn't appear after writing policy | Service hasn't polled yet, or watcher was dormant | Wait up to one `UpdateTimer` interval (default 10 min) for first-apply; subsequent changes are live. |
| Policy value shows in registry but not in `Policy overrides loaded:` log | Wrong value type (e.g. REG_SZ for a DWORD field) | Match the type in the [settings reference](#settings-reference). |
| `UpdateTimer < 600` not honored | Clamped to 600 (10 min) minimum by design | This is intentional to avoid pathological polling. Dev builds with `ALLOWFASTINTERVAL` bypass the clamp. |
| Install doesn't happen at the scheduled maintenance-window time | Clock skew, timezone confusion, or service was stopped during the window | Confirm local-time clock and check the log around the expected install time. |
| Installer runs but UI doesn't reopen after upgrade | UI wasn't running at the time of install; the relaunch sentinel is started by the UI, not the service | Launch the UI manually after the install; see [Known limitations](#known-limitations). |
| `Policy registry watcher unavailable` in log | WMI subsystem not yet ready at boot | Self-heals on the next `CheckUpdate` tick. |

---

## Known limitations

- **Cross-midnight maintenance windows are reviewed in code but not runtime-verified.**
  The wrap-around logic (e.g. 22–06) uses `hour >= start || hour < end` — review
  confirms this is correct.
- **Critical install bypasses `DeferInstallToRestart`.** A release that crosses the
  `InstallationCritical` threshold installs immediately regardless of
  `DeferInstallToRestart`. Future fix planned.
- **UI auto-relaunch post-install only works if the UI was already running.** The
  "upgrade sentinel" that relaunches the UI is started from the UI itself in response
  to the "Upgrading" service event. If the UI is closed when the install fires, the
  sentinel never starts and the user must manually relaunch ZDEW after the upgrade.
- **Toast notifications do not re-fire when policy clears.** Toast reappearance waits
  for the next `InstallationReminder` interval (default 24 h). The in-UI badge /
  button state restores immediately regardless.
- **`InstallationCritical=0` means "install every release immediately".** Not a bug
  but a sharp edge — see the warning under
  [Critical-install threshold](#critical-install-threshold).

---

## Further reading

- `ZitiUpdateService\windows\gpo\README.md` — specifics of the ADMX templates.
- `ZitiUpdateService\windows\gpo\DEPLOYMENT.md` — step-by-step deployment walkthroughs
  for GPO and Intune.
- `ZitiUpdateService\CONFIGURATION.md` — lower-level reference for the
  non-policy configuration files (`App.config`, `settings.json`).
- `ZitiUpdateService\test-run.md` — engineering test runbook (for developers, not admins).

---

## Recommended settings for regulated fleets

Copy-paste presets that satisfy common framework SLAs. The cadence picks the
**preferred** install slot; `InstallationCritical` is the **non-negotiable** SLA
backstop -- if a release stays pending past that age it force-installs within 30
seconds even if the next qualifying day is weeks away. Each block uses
Patch-Tuesday-anchored ByWeekday Monthly + the relevant `InstallationCritical` hard
cap; adjust hours to match your local change window.

### CJIS-aligned (law enforcement, dispatch)

CJIS Security Policy 5.9.2: critical patches within 30 days, others within 90. The
30-day cap is the controlling constraint for ZDEW (we ship security updates).
Third-Sunday overnight is the dominant PSAP / dispatch slot.

```powershell
$reg = 'HKLM:\SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-monitor-service'
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2       -Force | Out-Null  # Monthly
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 1       -Force | Out-Null  # ByWeekday
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyOrdinal -PropertyType DWord -Value 3       -Force | Out-Null  # Third
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfWeek      -PropertyType DWord -Value 0       -Force | Out-Null  # Sunday
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value 2       -Force | Out-Null  # 02:00
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value 6       -Force | Out-Null  # 06:00
New-ItemProperty -Path $reg -Name InstallationCritical            -PropertyType DWord -Value 2592000 -Force | Out-Null  # 30 d
```

### DISA STIG / DoD-aligned

DISA General OS STIG: Cat I within 21 days, Cat II within 30. We target the tighter
21-day bound. Anchored to Second Wednesday (Patch Tuesday + 1 day for WSUS cushion).

```powershell
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 1       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyOrdinal -PropertyType DWord -Value 2       -Force | Out-Null  # Second
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfWeek      -PropertyType DWord -Value 3       -Force | Out-Null  # Wednesday
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value 22      -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value 6       -Force | Out-Null
New-ItemProperty -Path $reg -Name InstallationCritical            -PropertyType DWord -Value 1814400 -Force | Out-Null  # 21 d
```

### PCI-DSS 4.0 aligned (financial / retail)

Req 6.3.3: critical patches (CVSS >=7) within one month. ZDEW security updates are
all in scope. Most PCI shops run by-date "1st of month" or "15th" change calendars
divorced from Microsoft's cadence, so we use ByDate.

```powershell
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 0       -Force | Out-Null  # ByDate
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfMonth     -PropertyType DWord -Value 1       -Force | Out-Null  # 1st
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value 1       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value 5       -Force | Out-Null
New-ItemProperty -Path $reg -Name InstallationCritical            -PropertyType DWord -Value 2592000 -Force | Out-Null  # 30 d
```

### NIST 800-53 / FedRAMP Moderate

SI-2 control: critical within 30 days, high within 30, moderate within 30 (FedRAMP
Moderate tightens NIST's 30/90/180 split). Anchored to Third Tuesday.

```powershell
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 1       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyOrdinal -PropertyType DWord -Value 3       -Force | Out-Null  # Third
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfWeek      -PropertyType DWord -Value 2       -Force | Out-Null  # Tuesday
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value 22      -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value 6       -Force | Out-Null
New-ItemProperty -Path $reg -Name InstallationCritical            -PropertyType DWord -Value 2592000 -Force | Out-Null  # 30 d
```

### NERC CIP-007 R2.3 (electric utilities)

35 calendar days from vendor patch release for applicable patches. Slightly looser
than the others. Last-Sunday slot is common in utility operations centers.

```powershell
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 1       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyOrdinal -PropertyType DWord -Value 5       -Force | Out-Null  # Last
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfWeek      -PropertyType DWord -Value 0       -Force | Out-Null  # Sunday
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value 2       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value 6       -Force | Out-Null
New-ItemProperty -Path $reg -Name InstallationCritical            -PropertyType DWord -Value 3024000 -Force | Out-Null  # 35 d
```

### HITRUST / HIPAA-aligned (healthcare)

HIPAA itself has no numeric SLA; HITRUST CSF Control 10.m maps to 30/90. Third
Tuesday + 30 d cap is the closest mainstream pattern.

```powershell
New-ItemProperty -Path $reg -Name MaintenanceWindowFrequency      -PropertyType DWord -Value 2       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyMode    -PropertyType DWord -Value 1       -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowMonthlyOrdinal -PropertyType DWord -Value 3       -Force | Out-Null  # Third
New-ItemProperty -Path $reg -Name MaintenanceWindowDayOfWeek      -PropertyType DWord -Value 2       -Force | Out-Null  # Tuesday
New-ItemProperty -Path $reg -Name MaintenanceWindowStart          -PropertyType DWord -Value 22      -Force | Out-Null
New-ItemProperty -Path $reg -Name MaintenanceWindowEnd            -PropertyType DWord -Value 6       -Force | Out-Null
New-ItemProperty -Path $reg -Name InstallationCritical            -PropertyType DWord -Value 2592000 -Force | Out-Null  # 30 d
```
