# Known Issues & Milestone 1 Limitations

1. **Administrator Privileges Required for DISM Image Operations:**
   - Windows 11 requires elevation (exit code `740`) for `dism.exe /Get-WimInfo` and `/Mount-Image`. Zero Builder handles this gracefully and offers a **Restart as Administrator** button.
2. **Consumer ISOs Use `install.esd` (Export Cache Required):**
   - `DISM /Mount-Image` does not support `.esd` files. Deep inspection exports the chosen edition index to a cached `.wim` inside the configured `work\` directory, requiring ~15–20 GB of temporary free disk space and a few minutes on the first run per ISO/edition.
3. **Offline DISM vs. Runtime Windows State:**
   - Mounting an offline WIM reveals Provisioned AppX packages, Optional Features, Capabilities, and Servicing Packages. Runtime-only services, scheduled tasks, and user-profile registry settings cannot be observed by DISM alone and are explicitly marked as Milestone 2 offline-policy targets rather than falsely reported as detected.
4. **4K Wallpapers Integrated (`wallpapers\1.png` and `2.png`):**
   - Replaced placeholder JPEGs with full 4K PNGs resolved dynamically via `WallpaperAssetResolver`.
5. **ISO Creation Engine & Build Modes:**
   - Zero Builder now builds bootable **UEFI** Windows 11 ISOs out of the box via built-in Windows `IMAPI2` (`UDF 1.02`, `PlatformId = 0xEF`) without requiring Windows ADK. Installing Windows ADK `oscdimg.exe` is optional and adds Legacy BIOS dual-boot alongside UEFI.
   - **Fast ISO Mode** (default) avoids the ~25 GB DISM WIM unpack by applying approved changes via `autounattend.xml` (`specialize`) + `$OEM$` scripts. **Full Offline WIM + ISO** mode still requires ~18–25 GB temporary space and Administrator privileges because DISM expands `install.wim`.
   - Virtual Machine installation validation (Milestone 4) has not yet been executed against a full 8 GB generated ISO. Note: WMI reported `SLAT = False` on the current dev host; verify hypervisor support before Milestone 4 VM automation.
6. **Project Naming:**
   - "Google Project Zero" is an existing well-known security research team. Perform a trademark and naming check before any public release.
