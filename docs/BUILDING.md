# Building DriverFlow

You need Windows 11 x64 and a .NET 10 SDK (10.0.4xx, see `global.json`). Nothing below needs administrator rights.
The scripts use the project-local SDK in `.dotnet` when it is there, and an installed one otherwise.

Inno Setup is needed for the installer only. To keep it inside this folder, run its setup file with
`/PORTABLE=1 /CURRENTUSER /DIR="<this folder>\.tools\InnoSetup"`.

## Build and test

```powershell
powershell -ExecutionPolicy Bypass -File build\test.ps1
```

Use the script and not `.dotnet\dotnet.exe` directly. The first run of a .NET SDK otherwise adds a folder to your `PATH`,
installs a certificate for `localhost` and sends usage data to Microsoft. `build\dotnet-env.ps1` turns that off.

The tests never elevate, search online, install a driver or change a setting. Some read this PC's device list and
driver packages; they print counts only. Set `DRIVERFLOW_SNAPSHOTS` to a folder to save a picture of every page.

In Visual Studio 2026, open `DriverFlow.sln` and make **DriverFlow.App** the startup project. A copy that runs from a
build folder can scan, but it refuses to install drivers. That is intended: see "Why updates need the installer".

## Release files

```powershell
powershell -ExecutionPolicy Bypass -File build\publish.ps1
```

This writes to `artifacts\release`:

| File | Contents |
|---|---|
| `DriverFlow\` | App, helper and a private .NET runtime. This is the installer's input. |
| `DriverFlow-<version>-portable-win-x64.zip` | The same without the helper, so it can only scan. |
| `DriverFlow-<version>-setup.exe` | Only when Inno Setup 6.3 or later is found in `.tools\InnoSetup` or Program Files, or given with `-Iscc <path to ISCC.exe>`. |
| `SHA256SUMS.txt` | Checksums of the files above. |

The release does not need .NET on the target PC. The script copies the runtime that came with the SDK into `runtime\`
and points both programs at it (`AppHostRelativeDotNet`). This gives the same result as `--self-contained`, without
separate runtime packages. Update the SDK before each release, because the private runtime gets security fixes only
from a new DriverFlow release.

`build\measure.ps1` measures start-up, local results, memory and idle CPU of the published app.

## Why updates need the installer

Installing a driver needs administrator rights. DriverFlow gives them only to a small helper that Windows starts through
UAC. If another program could replace the helper or a file it loads, that program would get those rights. The app
therefore starts the helper only from Program Files, and only when nobody but administrators can change any file there.

| | Installed copy | Portable or build-folder copy |
|---|---|---|
| Device list, problem codes, online scan, reports | Yes | Yes |
| Install updates, back up, restore | Yes | No, and the app says why |

## Signing

Release files made by the script are **not signed**. Unsigned files show "Unknown publisher" in UAC and can trigger
SmartScreen. Before giving DriverFlow to other people:

1. Get a code-signing certificate, for example through Azure Artifact Signing or a certificate authority. Current rules
   require the key to stay on a hardware token or in a cloud service, so never store it in this repository.
2. Write a small script that signs the files it receives. For example:

   ```powershell
   param([string[]]$Files)
   signtool sign /fd SHA256 /tr <timestamp URL> /td SHA256 /a $Files
   if ($LASTEXITCODE -ne 0) { throw 'signtool failed' }
   ```

3. Set `DRIVERFLOW_SIGN` to that script's path and run `build\publish.ps1`. It signs DriverFlow's own files before they
   are packed, then the installer. In Inno Setup, also configure `SignTool` with `SignedUninstaller=yes`, so that the
   uninstaller is signed too.
4. Check the result with `signtool verify /pa /all <file>`.

## Licenses

`THIRD-PARTY-NOTICES.txt` is generated from the packages that ship. The .NET runtime comes under the Microsoft .NET
Library License (`runtime\LICENSE.txt`). It allows shipping the runtime with your app but sets conditions, for example
that the people who receive it agree to terms that protect it equally. DriverFlow has no license or end-user terms of
its own yet. Choose them before you give it to others.

## Release checklist

1. Raise `Version` in `Directory.Build.props` and in both `app.manifest` files.
2. Update the SDK and packages, then restore, build and test.
3. Run `build\publish.ps1` with signing on.
4. Go through [VM-TEST-PLAN.md](VM-TEST-PLAN.md) with the new installer.
5. Create a GitHub release with the tag `v<version>`. Attach the installer under the name `DriverFlow-setup.exe`, without a
   version, because the download link in `README.md` always points to that name in the latest release. Attach
   `SHA256SUMS.txt` with the same name in it.
