<div align="center">

<img src="docs/assets/zippy-head.png" width="96" alt="Zippy, the ClickDrop mascot">

# ClickDrop

**Your Android phone and Windows PC, paired once.**<br>
Files, copied text and links move between them on your own Wi-Fi. No account, no cloud, and no internet needed (it's used only to check for ClickDrop updates, which you can switch off).

[**⬇ Download the latest release**](https://github.com/HarshAggarwal18/ClickDrop/releases/latest) &nbsp;·&nbsp; [How to use it](#how-to-use-it) &nbsp;·&nbsp; [Security](docs/SECURITY.md) &nbsp;·&nbsp; [What's next](PROGRESS.md)

</div>

<br>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/overview-dark.svg">
  <img src="docs/assets/overview-light.svg" alt="ClickDrop at a glance. How it works: 1 pair once, 2 send, 3 verified, 4 lands safely. What it does: send files, copy and paste, browse files (off by default), security, daily use, and your control." width="100%">
</picture>

## Get started in 3 steps

| | On the PC | On the phone |
|:-:|---|---|
| **1. Install** | Download `ClickDrop.exe` from [Releases](https://github.com/HarshAggarwal18/ClickDrop/releases/latest) and run it. Windows warns about unsigned apps: **More info → Run anyway**. Allow **Private networks** at the firewall prompt. | Download `ClickDrop.apk` from the same page and open it. Allow your file manager to install apps. Open ClickDrop and allow notifications. |
| **2. Pair** | Right-click the amber bolt near the clock → **Pair a phone…** | Tap **Scan code**, point at the PC screen, and check that both show the **same six digits**. |
| **3. Use** | Select files in File Explorer → **Ctrl + Shift + S** | Any app → **Share → ClickDrop** |

> **Tip for Galaxy phones:** Settings → Apps → ClickDrop → Battery → **Unrestricted**, so files can arrive while the phone is in your pocket.
> **Tip for Windows:** set your Wi-Fi to *Private* (Settings → Network & internet → Wi-Fi → your network). Campus and public Wi-Fi often block devices from seeing each other; your phone's hotspot works instead.

## How to use it

Click a section to open it.

<details>
<summary><b>📤 Send files</b> — both ways, original quality</summary>

<br>

| From the PC | From the phone |
|---|---|
| Select files or folders in File Explorer, press **Ctrl + Shift + S** | Gallery, Files or any app → **Share → ClickDrop** |
| Drag them onto the ClickDrop window | ClickDrop → **Send files**, the photo button, or the folder button |
| Right-click → **Send to → ClickDrop** | |

- Any size and type, byte for byte. Photos and videos are never compressed.
- Folders keep their subfolders. Sending a second folder with the same name gives it its own copy (“Trip (1)”), never a merge.
- A small progress bar shows above the taskbar: **Cancel**, **Try again**, **Show in folder**.
- Received on the PC: `Downloads\ClickDrop` (change it in Settings). On the phone: ClickDrop's **Inbox**, until you save them to the Gallery.
- **Receive without asking** is set per device. Turn it off and each send waits for you to accept it.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screens/pc-popups-dark.png">
  <img src="docs/assets/screens/pc-popups-light.png" alt="PC pop-ups: sending progress, a link from the phone, and a request to accept files" width="560">
</picture>
</details>

<details>
<summary><b>📋 Copy here, paste there</b> — text, links, code and images</summary>

<br>

| | Phone → PC | PC → phone |
|---|---|---|
| **Send** | Select text → **Send to PC** or **Share → ClickDrop**, or copy it and tap **Send copied** in the ClickDrop notification (or the Quick Settings tile) | Select text and press **Ctrl + Shift + C** |
| **Paste** | It's already on the PC's clipboard: **Ctrl + V** (or **Ctrl + Shift + V** in any app) | It's already on the phone's clipboard: paste as usual |

- **Only when you ask:** your normal Ctrl + C and Ctrl + V never send anything. ClickDrop reads the clipboard only when you press Ctrl + Shift + C or tap Send.
- **Text and links only:** no files, no pictures. Send those as files (Ctrl + Shift + S, or Share → ClickDrop).
- **Straight onto the clipboard:** what you send lands on the other device's clipboard, ready for a normal paste. On the PC this can be switched off (Settings → Clipboard); then use Ctrl + Shift + V, which pastes the phone's text and puts your own copied text back.
- **Links pop up** on the other device with **Open**. Plain `http://` links say *Not secure*, and look-alike web addresses are shown in their real form.
- **Never an old paste:** items expire after 2 minutes (1–10 in Settings). After that, Ctrl + Shift + V tells you instead of pasting something stale.
- **Private stays private:** passwords and one-time codes that their app marks as sensitive are never sent. History is off unless you turn it on, and it is never saved to disk.
- Pasting several lines into a terminal asks first.
- Your usual Ctrl + C and Ctrl + V don't change.
</details>

<details>
<summary><b>🔐 Browse files</b> — read-only, off until you turn it on</summary>

<br>

Look through the other device's shared folders and copy what you need.

| Let the PC browse the phone | Let the phone browse the PC |
|---|---|
| Phone: **Settings → Let your PC browse** → **Add folder** → **Turn on…** | PC: **Files → Let your phone browse this PC** → **Add folder…** → **Turn on…** |
| Enter your browsing password, then your fingerprint or screen lock | Enter your browsing password, then Windows Hello |
| On the PC, open **Files** and click **Download** | On the phone, tap **Browse** on Home, then **Get** |

- **Read-only:** list folders and copy files. Nothing can be changed, deleted, uploaded, opened or run.
- **Narrow:** the phone shares only folders you pick. The PC shares chosen folders (or your user folders and other drives). Never shared: the Windows drive, app data, hidden or system files, and key or password files.
- **Switches itself off** after 5–60 minutes, when the PC locks or sleeps, when the phone's screen turns off, and after unusual activity. It is also off after every restart.
- **Visible:** a banner on the PC and a notification on the phone while it's on, and a list of every folder and file opened.
- **The password is never stored**, only a slow, salted, encrypted fingerprint of it. Five wrong tries lock it for 15 minutes.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screens/pc-files-dark.png">
  <img src="docs/assets/screens/pc-files-light.png" alt="The Files page on the PC" width="720">
</picture>
</details>

<details>
<summary><b>🗂 Daily use</b> — history, connection check, gaming mode</summary>

<br>

- **History:** every transfer, searchable (PC: **History** tab; phone: **History** on Home). Kept on the device; you can turn it off and clear it.
- **Check connection:** Devices (PC) or Settings (phone) → **Check**. It tests the network, whether both are on the same network, whether Windows calls the network *Public*, and an encrypted ping, then says what to fix.
- **Gaming mode:** pop-ups stay quiet in full-screen games and transfers are capped (10 MB/s by default). Settings → *Gaming mode*: Off, In full-screen games, or Always on.
- **Clear errors:** every failure says what to do next, such as “The connection dropped. When both devices are back on the same Wi-Fi, choose Try again.”
- **Start with Windows** and **Send to menu** are opt-in in Settings.
- **Easy on the battery:** nothing runs on a timer while idle. The phone only wakes when the PC actually connects, and holds Wi-Fi awake only during a transfer. The PC checks whether the phone is reachable every 30 s only while ClickDrop's window is open, otherwise every 10 minutes (15 on battery), and never while the PC is locked or asleep.
- **Updates:** Settings → Updates → **Check for updates**, on the PC and the phone. ClickDrop downloads the new version from this repository's releases, checks it against the release's checksums (and, on the phone, that it's signed with the same key), then installs it over the current copy, keeping your pairing. A daily check tells you when one is out; switch it off in the same place. Phone updates need the permanent signing key set up once (see [For developers](#for-developers)).
</details>

<details>
<summary><b>⌨️ Shortcuts</b> — all changeable</summary>

<br>

| Keys | What it does |
|---|---|
| **Ctrl + Shift + S** | Send the files selected in File Explorer (in other apps it stays their own shortcut, such as Save As) |
| **Ctrl + Shift + V** | Paste the latest item shared from the phone |
| **Ctrl + Shift + C** | Send the selected text or link to the phone |
| **Ctrl + Shift + X** | Pause or resume every connection (emergency stop) |
| **Ctrl + Shift + R** | Open the received-files folder |

While ClickDrop runs, Ctrl + Shift + V, C, X and R are ClickDrop's in every app. That replaces, for example, "paste as plain text" (Ctrl + Shift + V) or reload without cache (Ctrl + Shift + R) in browsers. In terminals, Ctrl + Shift + C still copies.

To change one: **Settings → Shortcuts → Change**, then press the keys you want. ClickDrop tells you straight away if Windows or another ClickDrop shortcut already uses them, or you can choose **Pick a free one**. A shortcut needs at least two of Ctrl, Alt and Shift (or the Windows key), so normal typing is never affected.

Limit: ClickDrop can only see system-wide shortcuts. If your keys do something else inside one particular app (a game, an editor), pick different keys.
</details>

<details>
<summary><b>🛡 Security</b> — what protects you, and the honest limits</summary>

<br>

- **Pairing:** each device has its own key (phone: Android's secure hardware; PC: encrypted for your Windows account). You pair once, with a 2-minute QR code and six digits you compare on both screens.
- **Every connection** is encrypted (TLS 1.3), and both sides check the other's key. Unknown devices are refused. Only local network addresses are used.
- **Every file** is checked with SHA-256 before it's kept. Existing files are never overwritten.
- **Nothing opens by itself.** PC: received files carry Windows' “from another computer” mark, and programs, scripts, archives and disguised files wait in `Review (held)`. Phone: app installers are refused, and files wait unopened in a private Inbox.
- **An infected PC can't** install, run or open anything on the phone, or read it while browsing is off.
- **Honest limit:** while you have browsing on, malware on the device doing the browsing could copy what you shared. A valid-looking photo or PDF can still exploit a bug in the app that opens it, so keep Windows, Defender and your phone updated.

Full details: [docs/SECURITY.md](docs/SECURITY.md).
</details>

<details>
<summary><b>🧰 Troubleshooting</b></summary>

<br>

| Problem | Try this |
|---|---|
| “Can't reach your phone” | Both on the same Wi-Fi or hotspot? Run **Check connection**. On campus Wi-Fi, use the phone's hotspot. |
| Files only arrive when the phone is open | Galaxy: Settings → Apps → ClickDrop → Battery → **Unrestricted**. |
| The PC isn't found at all | Windows Wi-Fi set to **Private**? Did you allow ClickDrop at the firewall prompt? |
| A file is in `Review (held)` | It's a program, script, archive or doesn't match its name. Look at it before moving it out. |
| Ctrl + Shift + V says “expired” | Share it again from the phone, or allow longer in Settings → Clipboard. |
| A new phone version won't install | Test builds use a temporary signing key: uninstall the old ClickDrop first, then pair again. |
</details>

## Screens

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screens/pc-home-dark.png">
  <img src="docs/assets/screens/pc-home-light.png" alt="ClickDrop on Windows: Home" width="100%">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screens/phone-dark.png">
  <img src="docs/assets/screens/phone-light.png" alt="ClickDrop on Android: Home, Inbox, Browse PC and a request to accept files" width="100%">
</picture>

## First test

1. Pair. Then turn off the internet on the router (or unplug its internet cable), but keep Wi-Fi on.
2. On the PC, select a video in File Explorer and press **Ctrl + Shift + S**.
3. On the phone, select several photos in Gallery → **Share → ClickDrop**. They appear in `Downloads\ClickDrop`.
4. ClickDrop already checks every file's SHA-256. To check yourself, send the video back from the phone's Inbox and compare in PowerShell:
   ```powershell
   Get-FileHash "C:\path\to\original.mp4", "$env:USERPROFILE\Downloads\ClickDrop\original.mp4"
   ```

## Downloads and checksums

Every release is built and tested by GitHub Actions from the published code, and `SHA256SUMS.txt` lists the files' checksums. In PowerShell: `Get-FileHash .\ClickDrop.exe`, then compare.

| File | For |
|---|---|
| `ClickDrop.exe` | Windows 10 or 11, 64-bit. Includes everything it needs, nothing else to install. |
| `ClickDrop.apk` | Android 8 or newer. |

## For developers

<details>
<summary>Build, test and release</summary>

<br>

- **Windows app:** .NET 10 SDK. `dotnet test windows/tests/ClickDrop.Core.Tests`, then `dotnet publish windows/src/ClickDrop.App -c Release -o out`.
- **Android app:** JDK 17+ and the Android SDK. `cd android && ./gradlew :core:test :app:assembleRelease`.
- `ClickDrop.exe --selftest <folder>` checks the Windows-only parts and renders every screen to PNG.
- `./gradlew :app:connectedDebugAndroidTest` (emulator or phone attached) runs the on-device tests and captures every screen.
- The overview picture is drawn by `python3 docs/assets/overview.py`.

**Releasing:** set the same version in `windows/Directory.Build.props` (`<Version>`) and `android/app/build.gradle.kts` (`versionName`, and raise `versionCode`), and write `docs/releases/vX.Y.Z.md`. When that reaches `main` and every test passes, GitHub Actions publishes release `vX.Y.Z` with the exe, the APK and checksums. 0.x versions are marked as pre-releases.

**Phone updates without reinstalling (one-time setup):** Android installs an update over ClickDrop only when both are signed with the same key. On a Windows PC, double-click `tools/Set up phone updates.cmd`. It makes the key on that PC (a backup goes to *Documents\ClickDrop signing key*), then opens GitHub twice so you can paste it into two encrypted repository secrets, `CLICKDROP_KEYSTORE_BASE64` and `CLICKDROP_KEYSTORE_PASSWORD`. Every later release is signed with it. Never commit the key or its password.

**Layout:** `windows/` (.NET core, WPF app, CLI, tests), `android/` (Kotlin core and Compose app), `docs/`. The two cores talk the same protocol, and a test pairs and transfers between them on every build.
</details>

## Design

Calm surfaces with one warm accent. Amber (#FFB01F) is only for the main action on a screen, teal only for the live “connected” dot, green only for “verified”. Zippy, the mascot, appears at most once per screen, and only at moments (ready, sending, delivered, held, offline).

Fonts: [Inter](https://github.com/rsms/inter) by The Inter Project Authors, under the SIL Open Font License 1.1 (`windows/src/ClickDrop.App/Assets/Fonts/OFL.txt`, `android/app/src/main/assets/licenses/Inter-OFL.txt`).
