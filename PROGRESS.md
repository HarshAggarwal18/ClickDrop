# Progress

## Version 1: send files both ways
- [x] Protocol: TLS with pinned keys, QR pairing with six-digit check, push-only transfers, SHA-256 verification
- [x] Windows app: tray, Ctrl+Alt+S from File Explorer, drag and drop, Send to menu, pairing window, progress capsule, approvals, save folder, Review (held), Mark of the Web, pause, start with Windows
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

## Version 2: copy here, paste there
- [ ] Ctrl+Alt+V pastes the latest text/link/image shared from the phone (expires after 2 min, never an older item)
- [ ] Phone: Share text → ClickDrop and a quick tile; Ctrl+Alt+C sends the PC clipboard to the phone
- [x] Changeable shortcuts (Settings → Shortcuts → Change; clash check, "pick a free one", turn off, default)
- [ ] Clipboard history off by default; skip passwords and other sensitive content
- [ ] Clipboard stays fast during big transfers (separate connection)

## Version 3: daily use
- [ ] Resume interrupted transfers without duplicates
- [ ] Queue for an offline device, cancel before delivery
- [ ] Clear recovery steps for low storage, lost file access, unreachable device
- [ ] Battery-friendly vs instant mode; reachability indicator refinements
- [ ] Daily-use test: 2 GB video with the screen off, paste a link mid-transfer, Wi-Fi drop and resume

## Later
- Photo or document scan requested from the PC (confirmed on the phone)
- Shared space for files, screenshots and links
- Continue a browser tab
- Direct connection without a router; more devices
- Mascot touches still open: Zippy on the lock-screen progress card, a sending animation in Share → ClickDrop
- Signed builds (a signing key stored as a GitHub secret, so updates install over each other)
