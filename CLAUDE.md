# DriverFlow | Claude Code project brief

Build a free Windows 11 x64 desktop utility in this folder. Open straight to **Scan Now**. A user can update a single driver, tick several and choose **Update Selected (n)**, or choose **Update All** for eligible recommended updates. Use original branding. Keep the entire workflow free of logins, payment, ads, telemetry, artificial delays, throttling and cloud accounts. No backend or resident service is needed.

## How to work

- Inspect the workspace, git status, existing instructions and installed SDKs first. Preserve user changes. Create real project files, build, run safe tests and fix failures as you go. A plan alone does not complete this task.
- Use native Windows for Windows runtime tests. Use installed .NET skills where relevant. Missing optional plugins should never block progress. Check Microsoft Learn for API contracts before using them.
- During development, never elevate, install, download or remove real drivers, accept licenses, alter Windows Update settings, create restore points, reboot, run the installer or schedule persistent tasks on this computer. Implement these features in code. Use fakes for all modifying tests. A real online scan requires explicit user initiation.
- Track completed work, test commands, failures, unverified items and the next step in DEVELOPMENT_STATUS.md. On resumption inspect the actual files and continue where work stopped. Build the core flow first. Do not ship fake progress, sample devices, hardcoded versions, empty actions or test providers in release builds.

## Stack and project layout

Use C# and .NET 10 with WPF (net10.0-windows), nullable reference types, CommunityToolkit.Mvvm and a lightweight composition root. Create DriverFlow.sln in Visual Studio solution format. With .NET 10 use `dotnet new sln --format sln --name DriverFlow` if needed. Prefer a small set of projects.

- src/DriverFlow.App for WPF, views and view models
- src/DriverFlow.Core for device records, matching, selection, queue and results. Keep this project Windows-independent where possible.
- src/DriverFlow.Windows for Windows APIs, persistence and provider implementations
- src/DriverFlow.Helper for the short-lived elevated worker
- tests/DriverFlow.Tests for fast offline tests, plus Windows-specific tests if needed

Use WPF-UI for Fluent controls if compatible, Microsoft.Data.Sqlite for local history, and Microsoft.Windows.CsWin32 for supported native bindings where useful. Keep native interop behind narrow interfaces. Choose compatible package versions, pin them and document any preview dependencies. Verify that the solution builds with the .NET CLI. Do not assume that COMReference works under dotnet build. Pick a tested interop approach.

## Implementation order

### 1. Get a real scan on screen

Build the smallest complete path from app launch through inventory and Windows Update search to results. Show the window before doing slow work. Scan only when requested by default. Use SetupAPI and Configuration Manager to enumerate present devices. Use targeted WMI queries for missing data. Capture instance ID, hardware and compatible IDs, class, status, problem code, manufacturer, driver provider, version, date and published INF where available.

Show local inventory even offline. Separate device health from available updates. Code 28 means missing drivers. Describe other codes accurately, including disabled devices. Never infer corruption from a device error alone. When a device lacks a compatible offer show a manual support action, with the hardware ID available to copy.

Use the Windows Update Agent (WUA) session and configured Windows update service. Respect enterprise policy and hidden updates. Start with the supported criteria `IsInstalled=0 and IsHidden=0 and Type='Driver'`. Verify optional offer coverage and classify using documented metadata such as BrowseOnly and IsAssigned. Handle partial results, cancellation, unavailable services and access denied separately from a successful empty scan. Display the source and last successful scan time. Never promise complete manufacturer coverage.

Read IWindowsDriverUpdate data and match hardware or compatible IDs against inventory. Do not match by display name or assume the highest version or latest date wins. Treat versions as unknown when unavailable. Keep unmatched or ambiguous packages out of automatic installation. Deduplicate by UpdateID and RevisionNumber and resolve conflicts per device. Prevent two competing packages for one device. If a package can affect multiple devices, list all known targets before approval.

### 2. Make selection precise

- A row's **Update** or **Install** action prepares only that package, independent of checked boxes.
- **Update Selected (n)** prepares exactly the checked packages. Disable it at zero. Filter and sort by stable identity. Indicate hidden selections and show them in the confirmation. Select All operates on visible eligible rows.
- **Update All (n)** prepares every eligible recommended package across filters. Show scope and count. Optional packages require explicit opt-in. If only optional updates exist, make the individual and checkbox actions easy to find.
- Keep ignored items, incompatible updates, ambiguous matches, firmware, BIOS and uncertain package types out of the queue. Use reliable metadata and fail closed. Do not rely only on title keywords.
- Calculate counts from the actual planned packages. Reuse a single tested planner for all three actions. Freeze the approved set. Never substitute a different revision silently.

### 3. Download, install and verify

Use a normal-user UI and a short-lived helper elevated through Windows UAC only for privileged actions. Protect the installed worker and its dependencies against replacement. Keep the portable build scan-only if a secure privileged workflow is unavailable. Document the difference.

Use authenticated, access-controlled local IPC with strict message schemas. Do not accept executable paths, arbitrary commands, URLs, raw search expressions or unchecked files. Independently resolve each requested identity through WUA, recheck class, policy, applicability, target devices, exclusions and conflicts in the helper. Show the authoritative final package list for confirmation before changes. Require specific consent for license terms. Handle UAC denial cleanly.

Use WUA downloader and installer APIs. Keep Windows signature checks in effect. Never force a driver, disable security features, scrape mirrors or change Windows Update policy. Warn about temporary network or display disruption. Prefer staging the selected downloads before installing network updates. Install sequentially. Handle busy installers, pending reboots, disk space, dropped connections and partial failure. Allow safe retries. Cancellation stops pending work and leaves active installation to finish safely.

Show actual progress or an indeterminate stage. Record per-package results, HRESULT, restart status and actionable errors. A successful batch call alone is insufficient. Rescan after completion and distinguish installation results from verified active driver changes. If restart is needed, offer Restart Later and an explicitly confirmed Restart Now. Never reboot automatically or silently resume installations after restarting.

### 4. Complete the Windows interface

Use a clean Windows 11 layout with a collapsible sidebar, system/light/dark themes, accessible text, keyboard navigation and high-DPI support. Use clear icons and plain status labels. Check layout at 100%, 125% and 150% scaling. Avoid inflated problem counts and warning banners on healthy PCs.

- Dashboard with Scan Now, current scan stage, last scan and device summary
- Results with search, filters, checkboxes, device, current and offered versions, source, size when known, status, details, ignore or restore, row action and pinned batch controls
- Progress view with per-item states, retry and restart guidance
- Backup and recovery, History, System Information, Settings and About

Store settings, ignored revisions and scan or install history locally per user. Include a clear-history action, backup location, opt-in scan at launch, optional scheduling disabled by default, notifications and theme. Support redacted system report export. Never log serial numbers, raw hardware IDs or account data by default. Explain that online searches use the configured Windows update service.

### 5. Backup, recovery and distribution

Support selected and all eligible third-party package exports with PnPUtil and a local manifest. Distinguish driver store packages from active device drivers. Validate exports, restrict elevated file operations to controlled paths and protect against path redirection. Offer an optional restore point when available. Clearly explain failures before proceeding. Restore only validated, signed, compatible packages with explicit confirmation. Respect Windows ranking. Explain when a previous package cannot become active and show Device Manager rollback steps when appropriate. Never delete a working driver to force a rollback.

Keep provider interfaces ready for documented OEM integrations. For unsupported devices, offer verified official support pages where possible. Do not bundle driver packs or invent vendor APIs.

Provide a self-contained win-x64 release, an Inno Setup script, app icon, portable ZIP, clean uninstall, build instructions, code signing guidance and a Windows VM test checklist. Report exactly which artifacts were produced and which were verified. Never publish externally.

## Performance targets and proof

- Aim for first interactive window within 2 seconds on a warm Release launch and first local rows within 3 seconds of Scan Now on a typical SSD laptop. Treat these as goals. Report measurements with hardware, build type and sample count.
- Keep COM, device enumeration, file I/O and SQLite work off the UI thread. Respect COM apartment and object lifetime requirements. Run independent inventory and online discovery concurrently when safe. Use one inventory pass, indexed matching, bounded work, virtualized rows and batched UI changes. Prevent overlapping scans and discard stale callbacks.
- Show local results while online search is pending. Measure online time separately. No fixed promise for Windows Update latency. Avoid polling loops at idle. Measure idle CPU, working set and repeated scan behavior before tuning.
- Add reproducible offline tests for row actions, checked subsets, filters, conflicts, duplicate offers, optional-only results, shared packages, firmware exclusion, changed revisions, access denial, offline mode, cancellation, error recovery, partial success and reboot handling. Use temporary test storage. Verify the production wiring never selects fakes.
- Document a separate disposable Windows VM test plan for actual elevation, driver installation, backup, rollback, reboot and uninstall. Never mark these verified based only on mock tests.

## Primary references

- [WUA search criteria](https://learn.microsoft.com/en-us/windows/win32/api/wuapi/nf-wuapi-iupdatesearcher-search)
- [Driver metadata](https://learn.microsoft.com/en-us/windows/win32/api/wuapi/nn-wuapi-iwindowsdriverupdate)
- [WUA search, download and install](https://learn.microsoft.com/en-us/windows/win32/wua_sdk/searching--downloading--and-installing-updates)
- [WUA permissions](https://learn.microsoft.com/en-us/windows/win32/wua_sdk/secured-methods-and-properties-in-the-wua-api)
- [Device troubleshooting](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/troubleshooting-device-and-driver-installations)
- [PnPUtil](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax)
- [WPF UI](https://github.com/lepoco/wpfui) · [MVVM Toolkit](https://github.com/CommunityToolkit/dotnet) · [CsWin32](https://github.com/microsoft/CsWin32)
