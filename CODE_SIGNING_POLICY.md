# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## What is signed

Only `RDP4me.exe` built by the GitHub Actions workflow [`.github/workflows/build.yml`](.github/workflows/build.yml)
from the source code in this repository is signed. Binaries built anywhere else are never signed.
Every release must be manually approved in SignPath before it is signed.

## Team roles

| role | members |
|---|---|
| Committers and reviewers | [Mirekk1312](https://github.com/Mirekk1312) |
| Approvers | [Mirekk1312](https://github.com/Mirekk1312) |

All team members use multi-factor authentication on GitHub and SignPath.

## Privacy policy

RDP4me connects to the RDP4me relay server configured at build time (official releases: the maintainer's own server,
which only lets the maintainer's technicians start sessions)
to register the computer's 7-digit ID and to relay remote sessions.

* A remote session starts only after the user of the controlled computer explicitly approves it in a dialog.
  The user can end the session at any time.
* Screen contents, keyboard and mouse input and clipboard contents (text and copied files) are transmitted only during an approved session.
  They are end-to-end encrypted (ECDH P-256, AES-256, HMAC-SHA256), so the relay server cannot read them.
* The relay server only sees the computer ID, a derived machine key, IP addresses and connection times, which it logs
  for operational purposes. No other data is collected or transferred to any other networked system.
* The technician's connection history (IDs and names) is stored only locally in `%APPDATA%\RDP4me\history.txt`.
