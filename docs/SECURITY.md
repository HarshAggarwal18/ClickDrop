# ClickDrop security model

The goal: a trusted, always-connected phone and PC must not become a path for malware or data theft, even if one of them is compromised.

## What protects you

| Threat | Protection |
|---|---|
| Someone on the same Wi-Fi reads or changes transfers | TLS 1.3 (1.2 on older Android), mutual authentication with keys pinned at pairing |
| A stranger's device pretends to be your PC or phone | Each side checks the other's public-key fingerprint on every connection; unknown keys are refused before any file data |
| A man-in-the-middle during pairing | One-time, 2-minute QR token + six-digit code derived from both keys; you compare it on both screens |
| Your device key is copied | Phone: non-exportable key in Android Keystore. PC: key encrypted with Windows DPAPI for your account |
| Corrupted or tampered files | SHA-256 of every file checked before it's kept; mismatches are deleted |
| Overwriting your files | Never; duplicates become "name (1).ext" |
| Infected PC pushes an app to the phone | `.apk` and other installers are refused by the phone |
| Infected PC tries to read phone files | Not possible: the protocol has no read, browse, open, run or install command |
| Booby-trapped files run on arrival | Nothing is opened automatically. Phone: private Inbox, no thumbnails. PC: Mark of the Web; programs, scripts, archives and disguised files go to `Review (held)` |
| Flood of files | More than 12 offers a minute needs your approval; size, count and free-space limits |
| Something feels wrong | Ctrl + Alt + X (PC) or Pause (phone) closes every connection at once; removing a device revokes it immediately |
| Data leaving through backups | Android backup and device transfer are disabled for ClickDrop |

## Limits (honest)

- **A fully compromised device can still misuse ClickDrop.** Malware running as you on the PC can read your files anyway, and could use ClickDrop to push files to the phone. That's why the phone refuses installers, keeps files unopened in the Inbox, and you can turn off "Receive without asking".
- **A valid-looking photo or PDF can still exploit a bug** in the app that opens it. ClickDrop can't prove a file is safe; it only avoids opening it for you. Keep Windows, Microsoft Defender and your phone updated.
- **Another app on the phone could hand files to ClickDrop's share screen.** Every send shows a notification with Cancel, and the PC still applies its checks.
- PC key protection uses DPAPI (your Windows account), not the TPM yet.
- Builds are unsigned test builds. Install only builds from this repository's Actions runs.
