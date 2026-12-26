# DriverFlow

A free Windows 11 app that lists your PC's devices, finds newer drivers and installs the ones you pick. Drivers come from Windows Update and Microsoft's Update Catalog. No account, ads, tracking or paid features.

<img src="docs/images/icon.png" width="96" alt="DriverFlow icon">

## Download

### [Download DriverFlow for Windows (setup.exe)](https://github.com/joshuacllaracay/DriverFlow/releases/latest/download/DriverFlow-setup.exe)

1. Run `DriverFlow-setup.exe` and choose **Yes** when Windows asks.
2. Open **DriverFlow** from the Start menu.

Needs 64-bit Windows 11 on an Intel or AMD PC. It is not made for Snapdragon (Arm) PCs.

The setup is not code-signed, so Windows may show "Windows protected your PC". If you trust this download, choose **More info**, then **Run anyway**. If Windows blocks it completely, stop there and do not turn off your protection.

While this repository is private, the link works only when you are signed in to GitHub with an invited account. The green **Code** button downloads the source code, not the app.

## Before you update anything

**This is an early test version.** So far it has updated drivers on one laptop. A wrong driver can stop sound, Wi-Fi or the screen from working.

- Save your work first. Do not use it on a work or school PC.
- Keep both boxes ticked: **Create a restore point first** and **Back up the drivers these devices use now**.
- Start with one small update, then do a few at a time. Leave Wi-Fi and graphics for last.
- Restart when it asks you to.

If something stops working, open Device Manager, open the device, and choose **Driver**, then **Roll Back Driver**. You can also go back with the restore point: press **Windows + R**, type `rstrui` and press Enter.

## Use it

1. Press **Scan now**. Your devices appear within seconds. The online search can take a few minutes. If it says that some drivers were not compared, scan again 5 to 10 minutes later.
2. Open **View results**. Each update shows your version, the new version and the download size.
3. Tick what you want and press **Update selected**.
4. A second window shows the final list. Nothing is installed until you approve it there.
5. A summary tells you what was installed, what was not, and why.

![Results page with invented example devices](docs/images/results.png)

| Tab | What it shows |
|---|---|
| Updates | Newer drivers that DriverFlow can install |
| Up to date | Drivers with nothing newer at Microsoft, and drivers that come with Windows |
| Older drivers | Drivers over a year old, with a link to the maker's site |
| Needs attention | Devices that Windows reports a problem with |
| Left out | Packages it does not install, such as firmware and storage drivers |

It cannot find every driver. The newest graphics drivers are usually on the NVIDIA, AMD or Intel site first.

## Privacy

DriverFlow sends the model IDs of your devices to Microsoft to look for drivers. It does not send serial numbers, your name or your files. History and settings stay on your PC. You can turn off the catalog search in **Settings**.

## Report a problem

Open an [issue](https://github.com/joshuacllaracay/DriverFlow/issues) with a screenshot of the summary and your PC's make and model. **System information** can save a report that leaves out serial numbers and account names.

## Build it yourself

See [docs/BUILDING.md](docs/BUILDING.md). What is tested and what is not is in [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md).

DriverFlow is not made or endorsed by Microsoft. It has no license yet, so please do not share it further.
