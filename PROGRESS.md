# Progress

## Version 1: send files both ways
- [x] Protocol: TLS with pinned keys, QR pairing with six-digit check, push-only transfers, SHA-256 verification
- [x] Windows app: tray, Ctrl+Shift+S from File Explorer, drag and drop, Send to menu, pairing window, progress capsule, approvals, save folder, Review (held), Mark of the Web, pause, start with Windows
- [x] Android app: QR pairing, Share → ClickDrop (no picker with one PC), Send files, private Inbox (save, share, delete), approvals, pocket service, battery setting
- [x] Automated tests (run on every push by GitHub Actions):
  - 45 .NET tests on Windows (Windows TLS): pairing, both directions, impostors, refusals, limits
  - Kotlin ↔ .NET on Windows and Linux: pairing and transfers between the two implementations
  - Windows self-test: DPAPI key, Mark of the Web, Review holding, byte-identical copies, all screens rendered
  - Android 14 emulator: Keystore keys + Android TLS, pairing, transfers both ways, installers refused; every screen captured in light and dark
- [x] Design: Zippy mascot, Inter, amber accent, light and dark on both apps; photo-picker shortcut on the phone
- [x] Release v0.1.0 (pre-release): tagging `vX.Y.Z` builds, tests and publishes the exe, APK and checksums
- [ ] Permanent Android signing key in GitHub secrets (`CLICKDROP_KEYSTORE_BASE64`, `CLICKDROP_KEYSTORE_PASSWORD`, `CLICKDROP_KEY_ALIAS`, `CLICKDROP_KEY_PASSWORD`) so phone updates install without a reinstall
- [ ] **Real-device test**: pair, internet off, video PC → phone, photos phone → PC, hashes match
- [ ] Check on the Galaxy: receiving with the screen off, after a restart, on hotspot

## Version 2: copy here, paste there (v1.0.0)
- [x] Ctrl+Shift+V pastes the latest text, link or image shared from the phone; expired or nothing shared → it says so, never an older item
- [x] Phone: Share → ClickDrop for text, "Send to PC" in the text menu, Quick Settings tile, "Send copied" on Home; Ctrl+Shift+C sends the PC selection to the phone
- [x] Links pop up on the other device with Open (http links marked "Not secure", look-alike addresses shown as xn--)
- [x] Changeable shortcuts (Settings → Shortcuts → Change; clash check, "pick a free one", turn off, default)
- [x] History off by default (memory only); items marked private by their app (passwords, one-time codes) are never sent
- [x] Guard before pasting several lines into a terminal
- [x] Copied items use their own short connection, so they stay fast during big transfers
- [ ] **Real-device test**: paste a link on the PC while a 2 GB video is moving

## Version 3: daily use (v1.0.0 part)
- [x] Recovery steps in every error (moved file, no access, no space, connection dropped)
- [x] Check connection: network, same subnet, Windows "Public" network, encrypted ping, with a hotspot suggestion
- [x] Send whole folders (subfolders kept; a second folder of the same name is never merged)
- [x] Full transfer history with search (on by default, can be turned off and cleared)
- [x] Gaming mode (quiet pop-ups in full-screen games) and a speed limit
- [ ] Resume interrupted transfers without duplicates
- [ ] Queue for an offline device, cancel before delivery
- [ ] Battery-friendly vs instant mode
- [ ] Daily-use test: 2 GB video with the screen off, paste a link mid-transfer, Wi-Fi drop and resume

## File browsing (v1.0.0, off by default)
- [x] Read-only browsing both ways: list folders and copy a file; no write, rename, delete, upload or run
- [x] Turning it on needs your browsing password (only a salted PBKDF2 hash is stored, encrypted with DPAPI / Android Keystore; 5 wrong tries = 15-minute lock) plus Windows Hello or the phone's fingerprint / screen lock
- [x] Off after every restart; switches itself off after 5–60 min, when the device locks / sleeps / the phone screen turns off, and after unusual use (200 files, 20 GB or 300 requests a minute)
- [x] PC: chosen folders, or your user folders and other drives (never the Windows drive, app data, hidden/system files or key files). Phone: only folders you pick (no all-files permission)
- [x] Banner and ongoing notification while on; every folder opened and file copied is listed
- [ ] **Real-device test**: browse the Galaxy from the PC and the PC from the Galaxy; lock each device and check browsing stops

## Updates (v1.4.0)
- [x] PC: Settings → Updates downloads the newest release, checks its SHA-256 against SHA256SUMS.txt and replaces the installed copy in place (one app, pairing kept); daily check, can be switched off
- [x] Phone: same, plus a check that the APK carries the installed app's signing key, then Android's Update screen
- [ ] Store the permanent phone signing key (`tools/Set up phone updates.cmd`), then one last uninstall; after that phone updates install from inside the app
- [ ] **Real-device test**: update the PC from 1.4.0 to the next release from Settings → Updates

## Later
- Photo or document scan requested from the PC (confirmed on the phone)
- Shared space for files, screenshots and links
- Continue a browser tab
- Direct connection without a router; more devices
- Mascot touches still open: Zippy on the lock-screen progress card, a sending animation in Share → ClickDrop
- Signed builds (a signing key stored as a GitHub secret, so updates install over each other)
