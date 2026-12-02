# Changelog

All notable changes to this project are documented here.
Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) · Versioning: [SemVer](https://semver.org/).

## [Unreleased]

## [0.1.0] - 2026-12-02

### Added
- Lock/unlock one folder with a Deny-Everyone ACE plus Hidden + System attributes.
- Tray app with status window, unlock-code prompt and settings.
- Auto-lock after N minutes, on Windows lock, on sign-out/shutdown, on exit and on start.
- Lock shortcut key (Ctrl+Alt+L by default, changeable in Settings; warns when another app already uses it), Start with Windows, configurable tray name.
- PBKDF2-hashed unlock code with an increasing wrong-code delay.
- Path safety checks, `--lock` and `--tray` command-line options.
- Docs: design, recovery, manual test checklist, AGENTS.md for maintainers.
