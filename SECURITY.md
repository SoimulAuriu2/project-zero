# Security Policy

## Supported Versions

Only the latest release is actively maintained; check it before reporting an issue in an older build.

## Verifying Releases

Official releases contain `ZeroBuilder-win-x64.zip` and `SHA256SUMS.txt`.
They are currently unsigned, so Windows SmartScreen may warn on first run.

Before running a download:

1. Check the public [GitHub Actions release workflow](https://github.com/SoimulAuriu2/project-zero/actions/workflows/build.yml)
   run for the release tag and confirm it produced the release files.
2. Download `SHA256SUMS.txt`; its entry is a lowercase SHA-256 hash, two spaces, then `ZeroBuilder-win-x64.zip`.
3. Compare that hash with the output of:

   ```powershell
   Get-FileHash .\ZeroBuilder-win-x64.zip -Algorithm SHA256
   ```

4. Or compile from source using the build steps in the README.

Only bypass a SmartScreen warning when the download came from this repository and the checksum matches.

## Reporting a Vulnerability

Please report security issues privately with GitHub's **Report a vulnerability** button on the repository's Security tab. Do not open a public issue first.

Include the Project Zero version, your Windows 11 build, clear reproduction steps, expected and actual behavior, and useful logs or screenshots.
Remove passwords, product keys, personal files, and other private data first.

## Scope

Security issues include unsafe privilege escalation or unintended system or file modification by Zero Builder, its WinPE installer, or its first-boot scripts.
Examples include a build changing files outside the selected output, running an unrequested command as administrator, or making a generated installation less safe in a way a user did not choose.

Normal bugs, feature requests, and SmartScreen false positives belong in regular GitHub Issues instead.
