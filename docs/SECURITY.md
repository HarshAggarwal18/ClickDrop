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
| Infected PC tries to read phone files | Refused unless **you** turned browsing on, on the phone, for that PC (see below). Never: open, run, install, write, rename or delete |
| Booby-trapped files run on arrival | Nothing is opened automatically. Phone: private Inbox, no thumbnails. PC: Mark of the Web; programs, scripts, archives and disguised files go to `Review (held)` |
| Flood of files | More than 12 offers a minute needs your approval; size, count and free-space limits |
| Something feels wrong | Ctrl + Alt + X (PC) or Pause (phone) closes every connection at once; removing a device revokes it immediately |
| Data leaving through backups | Android backup and device transfer are disabled for ClickDrop |

## File browsing (off by default)

Browsing lets one paired device list folders and copy files from the other. It is the one feature that lets a device *read* from the other, so it is locked down:

- **Off by default, and off after every restart.** The "on" state lives only in memory: editing a settings file can't switch it on.
- **Turning it on needs two things on the device being browsed:** your browsing password, then Windows Hello (PC) or the fingerprint / screen lock (phone). The phone refuses without a screen lock. If Windows Hello isn't set up, the PC says only the password protected it.
- **The password is never stored.** Only a salted PBKDF2-HMAC-SHA256 hash (600,000 rounds) is kept, and that record is encrypted: DPAPI for your Windows account on the PC, an AES key inside Android Keystore on the phone. Five wrong tries lock it for 15 minutes.
- **It switches itself off** after 5, 15, 30 or 60 minutes; when the PC locks, sleeps or signs out; when the phone's screen turns off or it locks; when the device is removed; and after unusual use (more than 200 files or 20 GB in one session, or 300 requests a minute).
- **Read-only.** The only requests are "list this folder" and "send me a copy of this file"; the copy is an ordinary transfer, verified with SHA-256 and held in Review when unusual. There is no write, upload, rename, delete, open or run.
- **Narrow by design.** PC: folders you choose, or your user folders and non-Windows drives; never the Windows drive, your whole user folder, app data, hidden or system items, links/junctions, or key and password files (.kdbx, .pfx, .pem, .key, .ssh, …). Phone: only folders you picked with Android's folder picker; ClickDrop has no "all files" permission. Every path is checked one name at a time, so `..` and similar tricks fail.
- **Visible.** A banner (PC) or an ongoing notification (phone) shows while it's on, with Turn off; every folder opened and file copied is listed.

## Limits (honest)

- **While browsing is on, a compromised browsing device could copy what you shared.** If malware controls your PC while the phone lets it browse, it can read the shared phone folders until browsing switches off. Keep it on only while you need it, and share the smallest folders that work.
- **The password doesn't stop malware already running as you on the same device.** It could watch you type, or ask DPAPI to decrypt the record. That's why Windows Hello / the fingerprint is also required, and why it switches itself off.

- **A fully compromised device can still misuse ClickDrop.** Malware running as you on the PC can read your files anyway, and could use ClickDrop to push files to the phone. That's why the phone refuses installers, keeps files unopened in the Inbox, and you can turn off "Receive without asking".
- **A valid-looking photo or PDF can still exploit a bug** in the app that opens it. ClickDrop can't prove a file is safe; it only avoids opening it for you. Keep Windows, Microsoft Defender and your phone updated.
- **Another app on the phone could hand files to ClickDrop's share screen.** Every send shows a notification with Cancel, and the PC still applies its checks.
- PC key protection uses DPAPI (your Windows account), not the TPM yet.
- Builds are unsigned test builds. Install only builds from this repository's Actions runs.
