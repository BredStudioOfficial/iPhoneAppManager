<p align="center"><img src="docs/branding/bred-studio.svg" width="290" alt="Bred Studio"></p>
<h1 align="center">iPhone App Manager</h1>
<p align="center">Install, restore and update iPhone apps from an Apple ID library on Windows.</p>
<p align="center"><a href="https://github.com/BredStudioOfficial/iPhoneAppManager/releases/latest"><img src="https://img.shields.io/github/v/release/BredStudioOfficial/iPhoneAppManager?label=stable&amp;color=3478F6" alt="Stable version"></a> <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-3478F6" alt="Windows x64"> <a href="https://github.com/BredStudioOfficial/iPhoneAppManager/actions/workflows/release.yml"><img src="https://github.com/BredStudioOfficial/iPhoneAppManager/actions/workflows/release.yml/badge.svg?branch=main" alt="Windows build"></a></p>

<p align="center"><a href="https://github.com/BredStudioOfficial/iPhoneAppManager/releases/latest"><b>⬇ Download the latest stable Windows x64 release</b></a></p>
<p align="center"><a href="README.md">Русский</a> · <a href="CHANGELOG.md">Changelog</a> · <a href="docs/REPORT_0.3.0_STABLE.html">Stable release report</a></p>

## Features

- USB device detection, iPhone model, iOS, storage and installed apps.
- Apple ID purchase history and app downloads when Apple makes them available to the account.
- App installation, restoration and update checks, including iOS compatibility and regional availability.
- Search, combined filters, sorting and app details.
- A sequential download/install queue and automatic package caching.
- Separate Apple ID sessions protected with Windows DPAPI.
- Light, dark and system themes.
- Signed GitHub updates with ECDSA, SHA-256 verification and rollback after an unsuccessful launch.

## Screenshots

Real screenshots of the final WPF interface at 1920×1080 with the same window size. **Demonstration data:** the device, account, apps and queue state are synthetic and labelled in every image. No personal Apple IDs, serial numbers or UDIDs are published. No physical iPhone was connected during this screenshot session.

| Light overview | Dark overview |
|---|---|
| ![Light overview](docs/screenshots/stable-0.3.0/overview-light.png) | ![Dark overview](docs/screenshots/stable-0.3.0/overview-dark.png) |
| Installed apps | Apple ID library |
| ![Installed apps](docs/screenshots/stable-0.3.0/installed-light.png) | ![Apple ID library](docs/screenshots/stable-0.3.0/library-dark.png) |
| App updates | Queue |
| ![Updates](docs/screenshots/stable-0.3.0/updates-dark.png) | ![Queue](docs/screenshots/stable-0.3.0/queue-light.png) |
| Light settings | Dark settings |
| ![Light settings](docs/screenshots/stable-0.3.0/settings-light.png) | ![Dark settings](docs/screenshots/stable-0.3.0/settings-dark.png) |

## Requirements

Windows 10 1809+ or Windows 11, x64; a USB cable and Apple's Mobile Device driver / Apple Devices; an unlocked iPhone with computer trust confirmed; Internet access for components, Apple and GitHub. The self-contained package includes the runtime: no .NET SDK or Python is required. Storage needs depend on cached apps and updates.

## Install and start

1. Download the Windows x64 Setup from the [latest stable release](https://github.com/BredStudioOfficial/iPhoneAppManager/releases/latest).
2. Close the app and run Setup. Installing over a previous version preserves user data.
3. Open **Overview** and prepare the components. Downloads are verified against pinned SHA-256 values.
4. Install Apple Devices from an official source if the USB driver is missing.
5. Connect and unlock your iPhone, then confirm **Trust**.
6. Sign in to an authorised Apple ID, complete 2FA and open the app library. The store region is detected during sign-in and can be set in Settings if needed.
7. Install or update from the app row; monitor progress in the queue.

The ZIP is the portable alternative: extract it completely and run `iPhoneAppManager.exe`. A separate checksum file is optional for manual verification.

## Updates and privacy

Use **Settings → Check for updates**. Stable 0.3.0 supports upgrades from 0.2.8 and 0.3.0-rc.2 using the existing signing key. See the [release report](docs/REPORT_0.3.0_STABLE.html) for the exact tests and limits.

State, queue, protected sessions and components are stored under `%LOCALAPPDATA%\iPhoneAppManager`; existing cache paths are preserved. Do not include passwords, 2FA codes, cookies, tokens, UDIDs, databases or purchase histories in issues. [Privacy](docs/PRIVACY_RU.txt) · [Security](SECURITY.md).

## Limitations

Apple controls download availability, account entitlement, signatures, installation and launch. Purchase history does not guarantee that a delisted app can be downloaded again. The app does not bypass FairPlay/DRM, extract installed apps or re-sign packages. It does not promise installation of arbitrary removed apps. Some USB metadata may be unavailable. There is no commercial Windows Authenticode signature, Wi-Fi support, historical-version picker or migration wizard. A startup-close edge case observed in RC2 remains documented in the report; normal update tests wait for app readiness.

## Development and licensing

C# / .NET / WPF. SDK: [global.json](global.json). Product version: [VERSION](VERSION). Build with `./build.ps1 -Sign` and `./build-installer.ps1`; run `dotnet test tests/App.Tests -c Release`.

The owner has not selected a licence for the project's own code. Third-party notices do not license the entire project. [Architecture](ARCHITECTURE.md) · [Updater](docs/UPDATES.md) · [Third-party notices](THIRD_PARTY_NOTICES.md).
