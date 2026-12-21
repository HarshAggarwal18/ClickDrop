@echo off
rem Makes ClickDrop's permanent Android signing key and helps you store it in GitHub (one time).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0make-android-signing-key.ps1"
pause
