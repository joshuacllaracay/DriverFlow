# Windows VM test plan

These checks change drivers, elevate or restart Windows. Run them only in a disposable Windows 11 x64 VM with a
snapshot, never on a PC you need. **The plan has not been run in a VM yet.** One install and one small update worked on a real
PC, see `DEVELOPMENT_STATUS.md`. The automated tests use stand-ins for these steps and prove nothing about them.

## Prepare

1. Create a Windows 11 x64 VM (build 22000 or later) with internet access. Hyper-V or VMware both work.
2. Turn on System Protection for drive C, or restore points cannot be made.
3. Build the installer with `build\publish.ps1` on a machine that has Inno Setup, and copy it into the VM.
4. Take a snapshot called "clean".

Most VMs get few driver offers. To get one, remove a driver in Device Manager with "Attempt to remove the driver" ticked,
or pass a USB device through to the VM. A spare physical PC finds more.

Write down for each step: Windows build, result, and the HRESULT if there is one.

## 1. Installer

- [ ] Setup asks for UAC and installs to `C:\Program Files\DriverFlow` without asking for a folder.
- [ ] The app starts after setup as a normal user (Task Manager, Details, Elevated: No).
- [ ] `icacls "C:\Program Files\DriverFlow"` shows no write access for Users, and the owner is Administrators, SYSTEM or TrustedInstaller.
- [ ] Backup and recovery does not say that this copy can only scan.
- [ ] Installing a newer build over it works, also while the app is open.

## 2. Scan

- [ ] **Scan now** lists devices first and offers later. Compare the offers with Settings, Windows Update, Advanced options, Optional updates.
- [ ] Note whether the notice about optional drivers appears. It means Windows rejected `DeploymentAction='OptionalInstallation'`.
- [ ] Recommended and optional labels agree with what Windows shows. The app uses BrowseOnly and the deployment action.
- [ ] Without a network, devices still appear and the message says the PC is offline.
- [ ] Cancel during a search returns within a few seconds, and a second scan works.
- [ ] With the Windows Update service disabled, the app says so instead of "no updates".

## 3. Elevation and approval

- [ ] Declining UAC changes nothing and says so.
- [ ] The helper window lists exactly the confirmed packages. Cancel has the focus, and Enter does not approve.
- [ ] A package with license terms cannot be approved until its box is ticked.
- [ ] From a standard user account with another administrator's password, the update still works.
- [ ] Give Users write access to one file in the program folder. The app must refuse to start the helper. Undo it afterwards.
- [ ] Set `DOTNET_ROOT` for the user to an empty folder. App and helper must still start.
- [ ] Ending the app during a download stops the helper after the current step. No helper process stays behind.

## 4. Install and verify

- [ ] One package with **Update**: only that package is installed. Other ticked rows are untouched.
- [ ] Several with **Update selected**, including one hidden by the filter.
- [ ] A network driver goes last. The download of the others is already complete when the connection drops.
- [ ] Device Manager agrees with the version that the app calls verified.
- [ ] A package that needs a restart shows "restart needed", offers Restart later and Restart now, and never restarts by itself.
- [ ] After the restart, a new scan no longer offers the package, and nothing continues on its own.
- [ ] Cancel during an installation: the current package finishes and the rest are marked cancelled.
- [ ] Start an update while Windows Update is installing something. The app says Windows is busy.
- [ ] With a restart pending, the app asks for the restart first.

## Catalog packages

- [ ] A package marked "Newer version" installs, and the row shows the new version afterwards.
- [ ] `C:\ProgramData\DriverFlow\Downloads` is empty after the session, also after a cancelled download.
- [ ] When Windows keeps its own driver, the package is shown as skipped with the reason.
- [ ] Storage and firmware packages have no Update button.
- [ ] With `DoNotConnectToWindowsUpdateInternetLocations` set to 1 by policy, the catalog is not used and the app says so.
- [ ] Pull the network cable during a catalog download. The package fails with a reason, and the others continue.

## 5. Restore point, backup and restore

- [ ] The restore point appears in `rstrui.exe`. A second one within 24 hours makes the app ask whether to continue without it.
- [ ] With System Protection off, the app explains this and asks.
- [ ] **Back up selected** and **Back up all** create a folder in `C:\ProgramData\DriverFlow\Backups`, and Users cannot write to it.
- [ ] Change one byte of a backed-up file as administrator. Restore must refuse it.
- [ ] Before the first backup, create `C:\ProgramData\DriverFlow` as a normal user. The app must refuse to use it.
- [ ] Restore an older package. If Windows keeps the newer driver, the app says so and points to Roll Back Driver.
- [ ] Device Manager, Driver, Roll Back Driver works after an update.

## 6. Schedule and uninstall

- [ ] Turning on the weekly scan creates one task without highest privileges. Turning it off removes it.
- [ ] Uninstall removes the program folder, shortcuts and the weekly scan task.
- [ ] It asks about settings and about backups, and keeps both when the answer is No.
- [ ] Installed drivers still work after uninstalling.

Revert to the "clean" snapshot when done.
