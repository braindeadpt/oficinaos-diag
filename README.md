# OficinaOS Diag

Windows USB diagnostics for Android and iPhone/iPad — with **Personal**, **Shop**, and **Technician** profiles, free local scans and tools, and optional Pro workflows via [oficinaos-cloud](https://github.com/braindeadpt/oficinaos-cloud) for repair shops using [OficinaOS](https://github.com/braindeadpt/OficinaOS).

> **Ecosystem:** this is 1 of 4 repositories (`OficinaOS` shop app, `oficinaos-cloud`, `oficinaos-website`, and `oficinaos-diag`). The canonical ecosystem map lives in [`docs/ecosystem.md`](https://github.com/braindeadpt/OficinaOS/blob/main/docs/ecosystem.md).

---

## Download

- **Microsoft Store (recommended — no SmartScreen warning, automatic updates):**  
  [Get OficinaOS Diag on the Microsoft Store](https://apps.microsoft.com/detail/9P2BM91SFKFM)
- **Portable ZIP (GitHub Releases, self-updating with offline ECDSA signature verification):**  
  Download `oficinaos-diag-v<version>-win-x64.zip` from the [latest release](https://github.com/braindeadpt/oficinaos-diag/releases/latest).

### First launch (portable ZIP)

1. Unzip the entire archive (keep `OficinaDiag.exe` together with `tools\`, `Data\`, and `Tests\` beside it).
2. Run `OficinaDiag.exe` (if Windows shows a SmartScreen prompt on the unsigned ZIP, see [SmartScreen](#windows-warning-smartscreen)).
3. **Android:** enable **USB debugging** in Developer Options and connect via a data cable.
4. **iPhone / iPad:** install the Apple USB driver (iTunes or the **Apple Devices** app from the Microsoft Store) and tap **Trust this computer** on the phone.

---

## Profiles & Workflow

On first launch, choose your language (**Português, English, Español, Français**) and profile. You can switch profiles, language, and theme (**Light**, **Dark**, or **Follow Windows**) at any time in **Settings** (or via the header profile switcher):

- **Personal (`Particular`)** — plain-language device checkup and local report export.
- **Shop (`Balcão`)** — counter intake and delivery workflow: scan, physical zone inspection, reversible maintenance, Coruja setup, client-facing view, and before/after delivery report.
- **Technician (`Técnico`)** — unlocks the integrated **Workbench** (`Bancada`) and advanced/non-reversible actions after accepting an explicit on-screen responsibility notice (stored locally by text version, no PIN).

### Main views

- **Home:** detects connected USB devices automatically (including firmware/service modes such as EDL, Odin, DFU, and Recovery) and runs the initial diagnostic scan.
- **State:** overall **Health Score (0–100)** and **A–D grade**, interactive phone zone diagram showing test coverage and physical issues, **Physical Checklist** by zone, and a **Show to customer** button that opens a clean customer summary (automatically placed on a second monitor when present).
- **Resolve:** translates measured findings into safe, auditable maintenance recipes (with before/after verification) or flags hardware items for repair quotes.
- **Install (Coruja):** guided, cryptographically signed installation workflow with device compatibility check, optional shop voucher/access check, and explicit reset warnings.
- **Deliver:** compares the current scan against a previous reading of the same serial, previews and exports client/insurance reports, prints thermal labels, shares the client report over LAN via QR code, and records local delivery.
- **Workbench (Technician mode):** direct access to live battery/thermal telemetry, `scrcpy` Android screen mirroring, Android & iOS app managers, performance/battery stress profiling, service templates, and raw diagnostic console.

---

## What it does

### Free — always local, no account, no server

- **USB hardware & software scan:** model lookup (`Data/models.json`), serial, OS version, battery (level, temperature, cycles, real vs. design capacity where exposed), storage, RAM, sensors, crash/stability indicators, root/bootloader flags (Android), and activation/carrier/lockdown status (iPhone/iPad).
- **Health Score (0–100) + A–D Grading:** weighted index across battery, storage, security, stability, temperature, and on-device tests; unavailable/skipped checks redistribute their weight so platforms with fewer exposed metrics are not penalized.
- **On-device screen, touch & hardware tests:** serves a local web test page (`TestServer`, over `adb reverse` on Android or LAN QR on iPhone) for dead pixels, touch grid, front/rear cameras, WebGL GPU stress, GPS, brightness, and touch sampling rate. Unsupported APIs or denied permissions are honestly recorded as `skipped`, never fabricated as `fail`.
- **Performance & battery stress profile:** configurable 1–15 min WebGL/Canvas2D workload paired with live host telemetry (current, voltage, cell/SoC temperature, Android CPU frequency, and USB drop detection).
- **Android screen mirroring (`scrcpy`):** launches bundled, SHA-256-verified `scrcpy` using the app's bundled `adb` server to avoid ADB version conflicts.
- **App management (Android & iOS):** searchable inventory of installed apps on Android (`adb`) and iOS (`ideviceinstaller` via `com.apple.mobile.installation_proxy`, no jailbreak), including confirmed user-app removal (system apps protected).
- **Reports, labels & local history:** themed Light/Dark HTML reports (printable to PDF), raw JSON, insurance forms, thermal labels, QR LAN sharing, and local scan history in `%APPDATA%\OficinaDiag` with configurable retention (30 days, 90 days, or unlimited).

### Pro — optional via `oficinaos-cloud`

- **AI diagnostic & maintenance reports:** turns scan/maintenance data into a plain-language report generated on the OficinaOS server in the active UI language (opt-in, with explicit privacy confirmation before upload).
- **Send to shop (intake + offline outbox):** sends a diagnostic to a shop's OficinaOS instance using a shop code, backed by a durable local outbox (`CloudOutbox`) that retries automatically when connectivity returns.
- **Shop pairing:** enter a one-time pairing code (`XXXX-YYYY` from the shop's OficinaOS app) in **Settings** to exchange it for a `diag`-scoped token protected locally via Windows DPAPI.

---

## Device support

| Platform | Bundled / Verified Tooling | Phone requirements | PC drivers |
|---|---|---|---|
| **Android** | Bundled `adb.exe` (`platform-tools`) + `scrcpy` v5.0.1 (SHA-256 pinned, Apache-2.0) | USB debugging enabled | None (standard USB) |
| **iPhone / iPad** | `iMobileDevice-net` 1.3.17 (50 native binaries SHA-256 verified) | Tap "Trust this computer" | Apple USB driver (iTunes or Apple Devices app) |
| **Service modes** | Windows USB PnP detection (`System.Management`) | EDL / Odin / DFU / Recovery | OEM / Apple USB drivers |

---

## Build & Test

**Requirements:** [.NET 10 SDK](https://dotnet.microsoft.com/download) (`global.json` targets `10.0.100`), PowerShell 7+ (Windows), and Node.js (for JS tests and CI guardrails).

### Fetch bundled tools & publish portable ZIP (Windows)

