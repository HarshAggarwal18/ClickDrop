# ClickDrop

Pair your Android phone and Windows PC once, then move files between them over your own network: no account, no cloud, no internet.

**This build (0.2):** send files and whole folders both ways in original quality; copy on one device and paste on the other; links pop up with Open; read-only file browsing behind a password (off by default); history, connection check and gaming mode. Encrypted, and nothing ever opens automatically.

| On the PC | On the phone |
|---|---|
| Select files in File Explorer, press **Ctrl + Alt + S** | **Share → ClickDrop** from any app (Gallery, Files…) |
| Or drop files on the ClickDrop window, or right-click → Send to → ClickDrop | Or open ClickDrop → **Send files** |
| Received files go to `Downloads\ClickDrop` | Received files wait in ClickDrop's **Inbox** until you save them |

## Install

Download `ClickDrop.exe` (PC) and `ClickDrop.apk` (phone) from the repository's [**Releases**](https://github.com/HarshAggarwal18/ClickDrop/releases) page. Each release is built and tested by GitHub Actions from the tagged code, and `SHA256SUMS.txt` lists the files' checksums. To check a download in PowerShell: `Get-FileHash .\ClickDrop.exe` and compare with that file.

Newer, untagged builds are in the **Actions** tab: open the latest green **Build and test** run and download `ClickDrop-Windows` and `ClickDrop-Android` under *Artifacts* (you need to be signed in to GitHub).

**Windows 10/11 (64-bit):**
1. Run `ClickDrop.exe` (unzip it first if it came from the Actions tab). It's unsigned, so SmartScreen warns: **More info → Run anyway**.
2. When Windows Firewall asks, allow **Private networks** only.
3. Make sure your Wi-Fi is set to *Private*: Settings → Network & internet → Wi-Fi → (your network) → **Private network**. Do the same if you use your phone's hotspot.
4. ClickDrop lives in the notification area (the amber bolt near the clock). Settings → turn on **Start with Windows** if you want it always ready.

**Android 8 or newer (tested target: Samsung Galaxy, One UI):**
1. Open `ClickDrop.apk` (unzip it first if it came from the Actions tab), and allow your file manager to install apps when asked.
2. Open ClickDrop, allow notifications.
3. Settings tab → **Allow** background use. On Galaxy phones also: Settings → Apps → ClickDrop → Battery → **Unrestricted**. Without this, Samsung may stop ClickDrop in your pocket.

## Pair (once)

1. PC: right-click the ClickDrop tray icon → **Pair a phone…** A QR code appears.
2. Phone: open ClickDrop → **Scan code**.
3. Both screens show the same six digits. If they match, tap/click **Codes match** on both. If not, choose *They're different*: someone else may be on your network.
4. Leave **Receive without asking** on if you want files to arrive while your phone is in your pocket. You can change it per device later.

## First test (from the brief)

1. Pair. Then turn off the internet on the router (or unplug its internet cable) but keep Wi-Fi on.
2. On the PC, select a video in File Explorer and press **Ctrl + Alt + S**. Watch the capsule above the taskbar.
3. On the phone, open Gallery, select several photos → **Share → ClickDrop**. They appear in `Downloads\ClickDrop` on the PC.
4. Check the copies are identical. ClickDrop already checks every file's SHA-256 before it reports success; to check yourself, send the video back from the phone's Inbox (**Share → ClickDrop**) and compare on the PC in PowerShell:
   ```powershell
   Get-FileHash "C:\path\to\original.mp4", "$env:USERPROFILE\Downloads\ClickDrop\original.mp4"
   ```
   The two hashes must be the same.

## Copy here, paste there

- **Phone → PC:** copy something on the phone, then tap **Send copied** on ClickDrop's Home, the **Send copied** Quick Settings tile, or **Share → ClickDrop** / **Send to PC** in the text menu. On the PC, press **Ctrl + Alt + V** in any app. Items expire after 2 minutes (change it in Settings); after that, Ctrl + Alt + V says so instead of pasting something old.
- **PC → phone:** copy as usual, press **Ctrl + Alt + C**. The phone shows a notification with **Copy** (and **Open** for links).
- Text, links, code and images. Items their app marks as private (passwords, one-time codes) are never sent. Your normal Ctrl + C and Ctrl + V don't change.

## Browse files (off until you turn it on)

- **PC → phone:** on the phone, Settings → **Let your PC browse** → add folders → **Turn on…** (password, then fingerprint or screen lock). On the PC, open **Files** and download what you need.
- **Phone → PC:** on the PC, **Files** → **Let your phone browse this PC** → add folders → **Turn on…** (password, then Windows Hello). On the phone, tap **Browse** on Home.
- Read-only both ways. It switches itself off after the time you choose, and when the browsed device locks (the phone: when its screen turns off). See [docs/SECURITY.md](docs/SECURITY.md#file-browsing-off-by-default) for the full rules and the honest limits.

## Shortcuts (PC)

| Keys | Action |
|---|---|
| Ctrl + Alt + S | Send the files selected in File Explorer |
| Ctrl + Alt + V | Paste the latest item shared from the phone |
| Ctrl + Alt + C | Send this PC's clipboard to the phone |
| Ctrl + Alt + X | Pause / resume all connections (emergency stop) |
| Ctrl + Alt + R | Open the received-files folder |

These are the defaults. To change one: **Settings → Shortcuts → Change**, then press the keys you want. ClickDrop says straight away if Windows or another app already uses them, or choose **Pick a free one**. You can also turn a shortcut off or go back to the default. A shortcut needs at least two of Ctrl, Alt and Shift (or the Windows key), so normal typing and Ctrl + C / Ctrl + V always keep working.

Limit: ClickDrop can only detect clashes with system-wide shortcuts. A shortcut that works only inside one app (a game, an editor) isn't visible to it; if pressing yours does something else in that app, pick different keys.

## Security in one minute

- Each device has its own key (phone: in Android's secure hardware; PC: encrypted for your Windows account). Pairing exchanges them once, confirmed by six digits on both screens.
- Every connection is TLS-encrypted and both sides check the other's key. Unknown devices are refused. Local network addresses only.
- ClickDrop **pushes** files and copied items. Browsing the other device is off until you turn it on there with a password plus Windows Hello or the fingerprint, is read-only, and switches itself off. Nothing can be opened, installed or run on the other device.
- Every file is verified with SHA-256 before it's kept. Existing files are never overwritten.
- PC: received files carry Windows' "from another computer" mark; programs, scripts, archives and files whose contents don't match their name go to `Review (held)`.
- Phone: app installers are refused; files wait unopened in a private Inbox and are never thumbnailed or auto-opened.

Details and known limits: [docs/SECURITY.md](docs/SECURITY.md). What's next: [PROGRESS.md](PROGRESS.md).

## Build from source

- Windows app: .NET 10 SDK. `dotnet test windows/tests/ClickDrop.Core.Tests` then `dotnet publish windows/src/ClickDrop.App -c Release -o out`.
- Android app: JDK 17+ and the Android SDK. `cd android && ./gradlew :core:test :app:assembleRelease`.
- `ClickDrop.exe --selftest <folder>` checks the Windows-only parts and renders every screen to PNG.
- `./gradlew :app:connectedDebugAndroidTest` (with an emulator or phone attached) also captures every Android screen to `/data/local/tmp/screens`.

## Publish a release

1. Set the same version in `windows/Directory.Build.props` (`<Version>`) and `android/app/build.gradle.kts` (`versionName`, and raise `versionCode`), and write `docs/releases/vX.Y.Z.md`.
2. On GitHub: **Releases → Draft a new release → Choose a tag**, type `vX.Y.Z`, target `main`, then **Publish release** (pushing a `vX.Y.Z` tag works too).
3. GitHub Actions builds and tests everything, then attaches `ClickDrop.exe`, `ClickDrop.apk` and `SHA256SUMS.txt` and fills in the notes. 0.x versions are marked as pre-releases.

## Design

Calm surfaces, one warm accent: amber (#FFB01F) only for the main action on a screen, cap teal only for the live "connected" dot, green only for "verified". Zippy, the mascot, appears once per screen at most, and only at moments (ready, sending, delivered, held, offline), never in lists, buttons or tabs. Small icons (tray, notifications) use a flat bolt so they stay sharp at 16 px.

Fonts: [Inter](https://github.com/rsms/inter) by The Inter Project Authors, bundled under the SIL Open Font License 1.1 (`windows/src/ClickDrop.App/Assets/Fonts/OFL.txt`, `android/app/src/main/assets/licenses/Inter-OFL.txt`).
