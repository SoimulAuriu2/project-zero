# Supported Windows Target & References

## Target Edition & Architecture
- **Target OS:** Microsoft Windows 11 Pro (`x64` / `amd64`)
- **Source Policy:** Official, unmodified Microsoft installation media supplied by the user. Never use leaked, pre-modified, or unofficial ISOs, and never bypass Windows licensing or activation.

## Servicing Metadata Strategy
- Zero Builder compares detected image build numbers against `catalog\releases\windows11-releases.json`.
- Because Microsoft does not provide an unauthenticated public JSON feed for Windows 11 release health, the local catalog records verified builds and links directly to official Microsoft Learn documentation so the user can verify current servicing dates before building.

## Official Microsoft Documentation
- Windows Deployment: https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/windows-deployment
- Windows ADK: https://learn.microsoft.com/en-us/windows-hardware/get-started/adk-install
- Modify a Windows Image (DISM): https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/mount-and-modify-a-windows-image-using-dism
- Automate Windows Setup: https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/automate-windows-setup
- Windows 11 Release Information: https://learn.microsoft.com/en-us/windows/release-health/windows11-release-information
