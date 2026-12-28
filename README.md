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

### Portable mode

To run OficinaOS Diag in **portable mode** (for example, from a USB stick or a dedicated folder), create an `oficinaos-diag.config.json` file (an empty `{}` JSON object is enough) next to `OficinaDiag.exe` in a writable folder. When that file is present and writable, settings (profile, language, theme, cloud URL, shop info, and DPAPI-protected pairing token) are stored beside the executable instead of falling back to `%APPDATA%\OficinaDiag\oficinaos-diag.config.json`, and the built-in self-updater preserves `oficinaos-diag.config.json` across updates.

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

- **AI diagnostic & maintenance reports:** turns scan/maintenance data into a plain-language report generated on the OficinaOS server in the active UI language (opt-in, with explicit privacy confirmation before upload). During the Christmas campaign (until 16 January 2027, or until its budget runs out) it needs no account: 3 analyses a day per computer.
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

```powershell
tools\fetch-tools.ps1          # downloads platform-tools (adb) and scrcpy once
dotnet publish src/OficinaDiag -r win-x64 --self-contained `
  -p:PublishSingleFile=true -o publish
```

The result is `publish\OficinaDiag.exe` with `tools\`, `Data\`, and `Tests\` beside it — portable, just copy the folder (for Microsoft Store MSIX packaging, use `tools\build-store.ps1`).

### Run tests

Pure-logic tests (`OficinaDiag.Core`) run on Windows, Linux, or macOS:

```powershell
dotnet test tests/OficinaDiag.Tests -c Release
```

JS device-test decision tests and Windows WPF UI harness (with visual baselines):

```powershell
npm ci --prefix tests/device-test
node --test tests/device-test/device-test.test.mjs

# Windows only:
dotnet run --project tools/UiShots/UiShots.csproj -c Release -- out-store/ui-shots --baselines tools/UiShots/baselines
```

---

## Windows warning (SmartScreen)

On first run of the portable ZIP, Windows shows "Windows protected your PC" — that's normal:
the exe has no code signature, so SmartScreen has no reputation for it.
Click **"More info" → "Run anyway"** (it only asks once per file). It's not
malware — just a home-grown program without a certificate.

Two ways to end the warning: [Microsoft Store](https://apps.microsoft.com/detail/9P2BM91SFKFM)
(free, Microsoft signature — pipeline ready in [`docs/microsoft-store.md`](docs/microsoft-store.md))
or code-signing the exe (~€100–500/year or Azure Trusted Signing ~$10/month).

## Debug log

Everything shown in the app console plus errors goes to
`%APPDATA%\OficinaDiag\diag.log` (protected locally with DPAPI and rotated at ~1 MB).
DPAPI ties the file to this Windows user and machine, so sending the file itself is
useless — nobody else can read it. If something fails, use the **Send log** button in
the app, which ships the redacted log tail to our server (`cloud.oficinaos.app`) for
analysis. Always opt-in: nothing is sent without the click, and the log contains only
app diagnostic lines (no photos, contacts or phone data beyond what the scan already shows).

## Privacy

The scan runs 100% locally. Nothing leaves the PC unless the user chooses
"Send to shop", "AI", or "Send log" — and even then the first destination is the
OficinaOS server. AI reports go through that OficinaOS server to an external AI
provider, and only after you explicitly accept. What is sent can include failure
logs containing file paths and user names. The Christmas offer also sends a random
number created by the app to count the daily analyses; it is not derived from the
computer or the phone.

## License

MIT — see [LICENSE](LICENSE).

Known surveillance apps come from [stalkerware-indicators](https://github.com/AssoEchap/stalkerware-indicators)
by Echap, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The bundled list keeps only
package names, signing certificates and families, and marks openly sold parental control and tracking apps separately.

Android model names come from
[certified-android-devices](https://github.com/androidtrackers/certified-android-devices)
(MIT); the data and its notice are embedded in the app.
