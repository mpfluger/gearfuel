# Security

Please report vulnerabilities privately through [Report a vulnerability](https://github.com/mpfluger/gearfuel/security/advisories/new), not in a public issue.

Gearfuel starts with Windows and updates itself from this repository's releases, so problems with the installer or the update are as welcome as ones in the app.

Only the latest release is supported: installed copies update to it within a day.

Each release's installer and update packages carry a signed attestation of where they were built. To check a download:

```powershell
gh attestation verify Gearfuel-win-Setup.exe --repo mpfluger/gearfuel
```
