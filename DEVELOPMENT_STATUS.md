# DriverFlow development status

Last updated 2026-12-26. Version 0.2.3.

The user installed DriverFlow on this PC on 2026-12-25 and has updated 27 real driver packages with it, 26 of them from
Microsoft's Update Catalog, among them Wi-Fi, Ethernet, Bluetooth and Realtek audio. Windows confirmed every new version and
reported no device problems. Four of the last 22 were waiting for a restart when this was written. A session cancelled before installing also ran for real. **Restoring a backup, failed installs,
and uninstalling have not run for real yet.**

## State of each milestone

| Milestone | Code | Checked by |
|---|---|---|
| Device list and problem codes | Done | Real device list on this PC, tests |
| Windows Update search | Done | Interface check against this PC's `wuapi.dll`, tests with invented offers. Real scans by the user on 2026-12-25: 260 devices, 1 recommended package, matched to its device. |
| Microsoft Update Catalog comparison | Done | Tests with invented pages, and run against the real catalog with this PC's devices, see below |
| Installing from the catalog | Done | Tests with stand-ins. 26 real packages installed by the user on 2026-12-26, 19 of them in one session. Each device uses the new version and none has a problem code. |
| Older drivers and maker links | Done | Tests, and the rule was run on this PC's real devices: 11 entries |
| Download sizes: per row, sorted, total | Done | Tests and screens. Windows Update gives an upper limit, the catalog the real size |
| Selection: row, selected, all | Done | Tests from each button to the identities sent |
| Elevated helper and private pipe | Done | Tests over a real pipe, and one real elevated run. No helper process stayed behind. Declining UAC changed nothing. |
| Download, install, verify | Done | Tests with a stand-in for Windows Update, and one real update, see below |
| Backup, restore, restore point | Done | Tests with a stand-in for PnPUtil in temporary folders. One real backup and one real restore point. **Restore has never run for real.** |
| Interface | Done | Real window off screen: every page, light and dark, 100%, 125%, 150% |
| History, settings, report | Done | Tests with temporary files |
| Release folder and portable ZIP | Built | Both were started and measured on this PC |
| Installer | Built | 0.2.3 compiled with Inno Setup 6.7.4. The user installed 0.1.0 (504 files, all owned by administrators), then 0.2.0 to 0.2.3 over it. **Uninstalling has never run.** |
| Code signing | Guide only | Nothing is signed |

## Microsoft Update Catalog

The user asked for results like Driver Easy's. Windows Update offers only what makers target at this PC, so DriverFlow now
also compares drivers with <https://www.catalog.update.microsoft.com>, where makers publish drivers that Microsoft signed.

**Result on this PC, 2026-12-26:** 62 different drivers compared. 26 packages update 53 devices, 172 devices are up to date,
3 storage devices have a newer driver that DriverFlow does not install, 12 devices belong to sets without a common newer
version, and 4 are not in the catalog. Driver Easy listed 63 devices. It took two scans about 5 minutes apart (125 s and
39 s) with 129 requests, because the site was still limiting this connection after a day of testing. A scan from a rested
connection has not been timed with the final code.

**When a catalog package counts as an update** (`CatalogRule.cs`, used by the app and again by the helper):

- It names a hardware ID of the device that is at least as precise as the one the current driver matched.
- It is for 64-bit PCs (some entries are for ARM64 only), for this Windows version, and of the same device class.
- Both its date and its version are newer.
- Parts that share one release today get one common newer version, or none (`CatalogFinder.cs`).
- Windows Update offers nothing for that device itself.

**What is never installed from it:** firmware, storage drivers (Windows may start from them), and packages that do not say
their type. They appear under Left out. Catalog packages are never part of Update all unless the person ticks the option.

**How it is installed:** the app sends the helper a package ID and nothing else. The helper reads the entry again, downloads
from Microsoft's servers over HTTPS into a folder that only administrators can change, checks the SHA-256 value from the
catalog, unpacks it with Windows' `expand.exe`, requires Microsoft's hardware-program signature, the expected class and a
matching device, and passes it to PnPUtil. Windows ranks it and may keep the current driver, which is reported as skipped.

**Limits to know about**

- The catalog is a website without a programming interface. If Microsoft changes its pages, the comparison stops and says so.
  Microsoft's terms neither allow nor forbid automatic lookups. They limit use to personal, non-commercial purposes and
  forbid overloading the site. Get advice before you distribute DriverFlow widely.
- The site answers about a hundred lookups at once and then turns most away for a few minutes. A full scan of this PC
  needs about 130, so the first scan may need a second one 5 to 10 minutes later.
  DriverFlow makes two at a time, slows down when the site is busy, stops after a minute without any answer, and
  remembers answers in `%LOCALAPPDATA%\DriverFlow\catalog.db` (searches 12 hours, packages 30 days). A second scan asks
  only for the rest. The elevated helper never uses remembered answers.
- Lookups send hardware model IDs to Microsoft. No serial numbers, instance IDs or Bluetooth addresses are sent. There is a
  switch in Settings, and PCs with update policies skip the catalog.
- The newest graphics drivers are usually on NVIDIA's, AMD's and Intel's own sites first.

**Where this goes beyond `CLAUDE.md`, at the user's request:** the brief names Windows Update as the only source and its
downloader and installer as the only route. Catalog packages use neither. The other rules still hold: no paths or addresses in
requests, no mirrors, no forced drivers, signatures always checked, approval in the helper.

## First real update, 2026-12-25

Checked in Windows' own records afterwards, without changing anything:

| Step | Evidence |
|---|---|
| Restore point | System Restore event 8194 at 22:56:32, "DriverFlow driver update" |
| Backup | One package, 3 files, in the protected folder at 22:56:44 |
| Install | Windows Update event 19 at 22:56:47: Acer Incorporated Extension Driver Update (1.2.112.0) |
| Active on the device | Windows lists the new extension package, 1.2.112.0, on the Acer base component |
| Afterwards | No device has a problem code, no restart is pending |

This was one small extension package. Larger drivers, network and display drivers are still untried.

## Tests

```powershell
powershell -ExecutionPolicy Bypass -File build\test.ps1
```

Last full run: 324 passed, 0 failed, 0 skipped (2026-12-26, Release). The build has no warnings, and warnings count as errors.

- `tests/DriverFlow.Tests` (271): planner, matching, driver age, catalog, scan, install sequence, messages, backup rules, storage, report,
  view models, the real window, this PC's device list and packages, and the Windows Update interface layout.
- `tests/DriverFlow.Helper.Tests` (53): both ends of the helper conversation, start arguments, folder protection, backup
  and restore, the catalog install route, and the approval window. It is a separate project because WPF allows one application per process.

## Measurements

Acer laptop with i7-13700HX, 16 GB, NVMe SSD, mains power, Balanced plan. Release files from `build\publish.ps1`, measured
with `build\measure.ps1` before the older-drivers view was added: 5 starts per run and 11 device checks in the last one. Run 1 used the
release folder, run 2 the unpacked portable ZIP. Only wording changed between them.

| | Run 1 | Run 2 | Goal |
|---|---|---|---|
| First window, first start of new files | 1.4 s | 4.6 s | none |
| First window, warm starts | 1.0 to 1.1 s | 2.2 to 2.3 s | 2 s |
| Local results after pressing | 0.21 to 0.33 s | 0.25 to 1.05 s | 3 s |
| Idle CPU time in 10 s | 62 ms | 0 ms | no polling |
| Working set after 1 and 11 checks | 146, 157 MB | 146, 158 MB | none |

**The 2 s start goal is met in run 1 and missed in run 2.** In an earlier breakdown, slow starts
took about twice as long in every stage, which points to the processor's power state. That is not proven. An earlier build needed 7.9 s for its very first start.
The time of an online search has not been measured.

## Problems found and fixed late

- **Hidden progress bar kept animating.** It used CPU time while idle. The animation now runs only during a scan.
- **"Clear history" left text on disk** in SQLite's write-ahead file. It is now emptied too, and a test reads the files.
- **The report contained names people choose**, such as a phone's name. Those are now left out.
- **A failed progress reading marked a package as failed** although it might have installed. It now only hides the number.
- **An unexpected helper error left Progress running forever.** The session now ends as "unknown, scan again".
- **The folder protection check ran on the UI thread** in installed copies. It now runs in the background.

- **The SDK changed the user account.** Its first run added two folders to the user's `PATH` and a `localhost` certificate,
  and created `%USERPROFILE%\.dotnet`. All of it was removed on 2026-12-25. `build\dotnet-env.ps1` now prevents it.

- **"A restore point could not be created" was wrong.** Windows had created it (System Restore event 8194), but its list of
  points shows a new one only later, and the app compared that list. It now uses `SRSetRestorePoint`, which returns the
  number of the point. A point that Windows reuses also counts, so the question appears only for a real failure. The new call
  ran for real with 0.2.2 on 2026-12-26 and the updates went on to install.

- **Downloads failed and were called "Cancelled".** Microsoft's download server has an IPv6 and an IPv4 address. From the
  user's network the IPv6 one did not answer, and .NET waited for it until the 15 second limit. It reports that limit as a
  cancellation, so the app showed the wrong word and no reason. `FastConnect.cs` now tries the other address after 0.4
  seconds, downloads are tried four times, and only the person's own cancel is called cancelled.
- **No report at the end.** A summary now lists every package with its result and the reason.

## Known gaps

1. **Optional drivers.** The search adds `DeploymentAction='OptionalInstallation'`. That value exists in the API, but the
   search documentation does not list it. Windows on this PC accepts it: the real scan ended without the notice about
   missing optional drivers. Where Windows rejects it, the app repeats the documented search and shows that notice.
   No optional driver has been offered yet, so labelling one is untested for real.
2. **`IsAssigned` is not used.** It is a search filter and cannot be read from a result. Recommended means: BrowseOnly is
   false and the package is not an optional deployment. Anything unreadable counts as optional.
3. **Offered versions are unknown.** Windows Update gives a driver date but no version, so the app shows "Version not given".
4. **Verification is by change.** The app checks that a device now uses a different driver than before. It cannot prove
   that this driver came from the installed package. For add-on (extension) packages it only says that the driver version
   stays the same, although Windows does list them in `DEVPKEY_Device_ExtendedConfigurationIds`.
5. **Support links.** All open except two that could not be confirmed: Lenovo shows a bot check and Canon refused the
   connection. Open those two by hand. A maker without a link falls back to the PC or mainboard maker.
6. **Helper and .NET variables.** The helper ignores `DOTNET_ROOT` and start-up hooks. .NET still obeys profiler variables,
   so a program that already runs as the same user could try to load code into the helper. A small native launcher that
   clears them would close this.
7. **Experimental WPF theme.** The approval window uses WPF's `ThemeMode`, which .NET 10 still marks as experimental.
8. **Release size** is about 206 MB, mostly the private .NET runtime.
9. **No license.** The project needs its own license or end-user terms before anyone else gets it.

## Choices worth knowing

- **Inno Setup is project-local.** The user approved the download. `innosetup-6.7.4.exe` came from the maker's GitHub
  releases, its SHA-256 and signature were checked, and it was unpacked in portable mode to `.tools\InnoSetup`. It added
  no shortcuts, file associations or uninstall entry.
- **Folder protection check on real programs.** On this PC it accepts normally installed programs, including ones made
  with Inno Setup, and rejects folders with files that other people can change.
- **What counts as an older driver** (`DriverAge.cs`): a maker's own driver, dated a year ago or more, for real hardware in
  a category whose makers publish drivers. Windows' built-in drivers, virtual devices and placeholder dates are left out.
  Devices on the same driver release share one entry, and all chipset parts share one that leads to the PC maker.
- **Private runtime instead of `--self-contained`.** The runtime packages were not among the approved downloads. The SDK
  already contains the same runtime, so `build/publish.ps1` copies that. See `docs/BUILDING.md`.
- **Generated COM interfaces, not COMReference.** COMReference does not work with `dotnet build`. A test compares every
  interface with the type library in `wuapi.dll`.
- **Device details come from one SetupAPI pass.** No WMI query per device is needed.
- **Start-up profile.** The app stores a list of method names in `%LOCALAPPDATA%\DriverFlow\startup.profile`, which makes
  later starts faster.

10. **Older is not outdated.** No official source lists the newest version for every maker, so the app shows a driver's age
    and links to the maker. It never says that a newer driver exists, and it cannot install one from a maker's site.

## Next steps

1. Restart, scan again, and check that Wi-Fi, Bluetooth, sound and camera work and that no package is offered twice.
2. Confirm add-on packages after an install by reading `DEVPKEY_Device_ExtendedConfigurationIds`.
3. Work through the rest of `docs/VM-TEST-PLAN.md` in a disposable VM, above all restore, cancel, restart and uninstall.
4. Choose a license and sign the files before giving DriverFlow to other people.
5. Optional: allow the package `Microsoft.NETCore.App.Crossgen2.win-x64` from nuget.org. It compiles the app ahead of
   time, which should shorten the first start. This is untested.
