#include "WinPEUi.h"
#include <algorithm>
#include <objidl.h>
namespace Gdiplus
{
    using std::min;
    using std::max;
}
#include <gdiplus.h>
#include <commdlg.h>
#include <cmath>
#include <cstdio>
#include <memory>
#include <mutex>
#include <thread>

#pragma comment(lib, "gdiplus.lib")
#pragma comment(lib, "comdlg32.lib")

namespace pz::winpe
{
    namespace
    {
        enum class ScreenStep
        {
            Edition = 0,
            Drive = 1,
            Installing = 2,
            Done = 3
        };

        struct HitControl
        {
            std::wstring Id;
            Gdiplus::RectF Bounds;
            bool Enabled = true;
            int ListIndex = -1;
        };

        struct DriveRow
        {
            bool IsDiskHeader = false;
            int DiskIndex = -1;
            int PartitionIndex = -1;
            bool IsUnallocated = false;
            bool CanInstall = false;
            bool IsMediaDisk = false;
            int DiskNumber = 0;
            int PartitionNumber = 0;
            std::wstring Title;
            std::wstring Subtitle;
            std::wstring RightMeta;
        };

        struct AppState
        {
            HINSTANCE Instance = nullptr;
            std::mutex HwndMutex;
            HWND Hwnd = nullptr;
            bool PreviewMode = false;
            float OsDpiScale = 1.0f;
            float DpiScale = 1.0f;

            ScreenStep Step = ScreenStep::Edition;
            ScreenStep PrevStep = ScreenStep::Edition;
            double StepAnimT = 1.0;
            int StepDirection = 1;
            DWORD LastTick = 0;

            // Media & Editions (scrollable)
            std::wstring MediaRoot;
            std::wstring ImagePath;
            std::vector<WimEdition> Editions;
            int SelectedEditionIdx = 0;
            float EditionScrollY = 0.0f;
            float EditionMaxScrollY = 0.0f;

            // Storage & Partitions
            std::vector<DiskEntry> Disks;
            std::vector<DriveRow> DriveRows;
            int SelectedDriveRow = 0;
            float DriveScrollY = 0.0f;
            float DriveMaxScrollY = 0.0f;

            // Inline bars & notices
            bool BusyWorking = false;
            bool ShowConfirmBar = false;
            int ConfirmAction = 0; // 1=clean wipe install, 2=format part, 3=delete part, 4=partition install
            std::wstring ConfirmText;

            bool ShowNewPartBar = false;
            int NewPartDiskNumber = 0;
            double NewPartMaxUsableGb = 30.0;
            double NewPartDefaultGb = 29.0;
            std::wstring NewPartSizeInput = L"29.0";
            bool NewPartHasSysAlready = false;

            std::wstring StatusNotice;
            bool StatusIsError = false;

            // Async worker result
            std::mutex AsyncMutex;
            bool AsyncSuccess = false;
            bool AsyncReloadEditions = false;
            bool AsyncReloadDisks = false;
            std::vector<WimEdition> AsyncEditions;
            std::vector<DiskEntry> AsyncDisks;
            std::wstring AsyncMediaRoot;
            std::wstring AsyncImagePath;
            int AsyncPreferredIndex = 0;
            std::wstring AsyncNotice;
            bool AsyncSelectFirstPrimaryOnDisk = false;
            int AsyncTargetDisk = -1;
            std::vector<std::wstring> LoadedDriverInfs;
            std::wstring AsyncAddedDriverInf;
            std::weak_ptr<AppState> SelfWeak;

            // Install progress
            std::mutex ProgressMutex;
            bool InstallRunning = false;
            bool InstallFinished = false;
            bool InstallFailed = false;
            int TargetPct = 0;
            float VisualPct = 0.0f;
            std::wstring StageText = L"Preparing disk partitions...";
            std::wstring InstallError;
            std::wstring InstallWarning;
            int RebootCountdownSec = 8;
            bool RebootTriggered = false;
            DWORD RebootTickStart = 0;

            // Pointer state
            std::wstring HoveredId;
            std::wstring PressedId;
            std::vector<HitControl> HitControls;

            // Cached fonts & bitmaps (eliminates per-frame CPU overhead in VirtualBox)
            std::unique_ptr<Gdiplus::PrivateFontCollection> FontCollection;
            Gdiplus::FontFamily* SemiFamily = nullptr;
            Gdiplus::FontFamily* RegFamily = nullptr;
            std::unique_ptr<Gdiplus::Font> FontBrand;
            std::unique_ptr<Gdiplus::Font> FontHeading;
            std::unique_ptr<Gdiplus::Font> FontBody;
            std::unique_ptr<Gdiplus::Font> FontLabel;
            std::unique_ptr<Gdiplus::Font> FontRowTitle;
            std::unique_ptr<Gdiplus::Font> FontRowTitleIdle;
            std::unique_ptr<Gdiplus::Font> FontRowSub;
            std::unique_ptr<Gdiplus::Font> FontBtnPrimary;
            std::unique_ptr<Gdiplus::Font> FontBtnSecondary;
            std::unique_ptr<Gdiplus::Font> FontSmallLink;

            std::unique_ptr<Gdiplus::Bitmap> ArtGlobeScaled;
            std::unique_ptr<Gdiplus::Bitmap> ArtDriveScaled;
            std::unique_ptr<Gdiplus::Bitmap> ArtAccountScaled;

            std::unique_ptr<Gdiplus::Bitmap> StaticBgCache;
            int CachedBgW = 0;
            int CachedBgH = 0;
            std::unique_ptr<Gdiplus::Bitmap> BackBuffer;
            int BackBufW = 0;
            int BackBufH = 0;

            void ReleaseGdiResources()
            {
                FontBrand.reset();
                FontHeading.reset();
                FontBody.reset();
                FontLabel.reset();
                FontRowTitle.reset();
                FontRowTitleIdle.reset();
                FontRowSub.reset();
                FontBtnPrimary.reset();
                FontBtnSecondary.reset();
                FontSmallLink.reset();
                ArtGlobeScaled.reset();
                ArtDriveScaled.reset();
                ArtAccountScaled.reset();
                StaticBgCache.reset();
                BackBuffer.reset();
                delete SemiFamily; SemiFamily = nullptr;
                delete RegFamily; RegFamily = nullptr;
                FontCollection.reset();
            }
        };

        void PostToWindow(const std::shared_ptr<AppState>& st, UINT msg, WPARAM wp = 0, LPARAM lp = 0)
        {
            if (!st) return;
            std::lock_guard<std::mutex> lk(st->HwndMutex);
            if (st->Hwnd && IsWindow(st->Hwnd))
            {
                PostMessageW(st->Hwnd, msg, wp, lp);
            }
        }

        std::wstring GetExeDir()
        {
            wchar_t path[MAX_PATH]{};
            GetModuleFileNameW(nullptr, path, MAX_PATH);
            std::wstring s(path);
            size_t pos = s.find_last_of(L"\\/");
            return pos == std::wstring::npos ? L"." : s.substr(0, pos);
        }

        std::unique_ptr<Gdiplus::Bitmap> LoadAndPrescaleArt(const std::wstring& filename, int targetPx)
        {
            std::wstring exeDir = GetExeDir();
            std::wstring candidates[] = {
                exeDir + L"\\" + filename,
                exeDir + L"\\..\\..\\..\\Assets\\Setup\\" + filename,
                L"X:\\Windows\\System32\\ProjectZero\\" + filename
            };
            for (const auto& p : candidates)
            {
                if (GetFileAttributesW(p.c_str()) != INVALID_FILE_ATTRIBUTES)
                {
                    auto src = std::make_unique<Gdiplus::Bitmap>(p.c_str());
                    if (src->GetLastStatus() == Gdiplus::Ok)
                    {
                        auto scaled = std::make_unique<Gdiplus::Bitmap>(targetPx, targetPx, PixelFormat32bppPARGB);
                        Gdiplus::Graphics sg(scaled.get());
                        sg.SetInterpolationMode(Gdiplus::InterpolationModeHighQualityBicubic);
                        sg.SetSmoothingMode(Gdiplus::SmoothingModeHighQuality);
                        sg.Clear(Gdiplus::Color(255, 255, 255, 255));
                        sg.DrawImage(src.get(), 0, 0, targetPx, targetPx);
                        return scaled;
                    }
                }
            }
            return nullptr;
        }

        float ComputeAdaptiveScale(int winW, int winH, bool previewMode, float osDpiScale)
        {
            if (winW <= 0 || winH <= 0) return std::max(0.65f, osDpiScale);
            float fit = previewMode
                ? std::min((winW * 0.86f) / 960.0f, (winH * 0.86f) / 620.0f)
                : std::min((winW * 0.78f) / 960.0f, (winH * 0.78f) / 620.0f);
            float maxScale = previewMode ? std::max(1.0f, osDpiScale) : 2.50f;
            return std::clamp(fit, 0.65f, maxScale);
        }

        void RebuildFontsForScale(AppState& st)
        {
            float s = st.DpiScale;
            INT semiStyle = st.SemiFamily->IsStyleAvailable(Gdiplus::FontStyleRegular) ? Gdiplus::FontStyleRegular : Gdiplus::FontStyleBold;
            INT regStyle = Gdiplus::FontStyleRegular;

            st.FontBrand        = std::make_unique<Gdiplus::Font>(st.SemiFamily, 13.0f * s, semiStyle, Gdiplus::UnitPixel);
            st.FontHeading      = std::make_unique<Gdiplus::Font>(st.SemiFamily, 25.0f * s, semiStyle, Gdiplus::UnitPixel);
            st.FontBody         = std::make_unique<Gdiplus::Font>(st.RegFamily,  13.5f * s, regStyle,  Gdiplus::UnitPixel);
            st.FontLabel        = std::make_unique<Gdiplus::Font>(st.SemiFamily, 12.5f * s, semiStyle, Gdiplus::UnitPixel);
            st.FontRowTitle     = std::make_unique<Gdiplus::Font>(st.SemiFamily, 13.0f * s, semiStyle, Gdiplus::UnitPixel);
            st.FontRowTitleIdle = std::make_unique<Gdiplus::Font>(st.RegFamily,  13.0f * s, regStyle,  Gdiplus::UnitPixel);
            st.FontRowSub       = std::make_unique<Gdiplus::Font>(st.RegFamily,  12.0f * s, regStyle,  Gdiplus::UnitPixel);
            st.FontBtnPrimary   = std::make_unique<Gdiplus::Font>(st.SemiFamily, 13.0f * s, semiStyle, Gdiplus::UnitPixel);
            st.FontBtnSecondary = std::make_unique<Gdiplus::Font>(st.RegFamily,  12.5f * s, regStyle,  Gdiplus::UnitPixel);
            st.FontSmallLink    = std::make_unique<Gdiplus::Font>(st.RegFamily,  12.5f * s, regStyle,  Gdiplus::UnitPixel);
        }

        void InitTypography(AppState& st)
        {
            st.FontCollection = std::make_unique<Gdiplus::PrivateFontCollection>();
            std::wstring exeDir = GetExeDir();
            wchar_t winDir[MAX_PATH]{};
            GetWindowsDirectoryW(winDir, MAX_PATH);
            std::wstring winFonts = std::wstring(winDir) + L"\\Fonts\\";

            const wchar_t* regCandidates[] = {
                L"segoeui.ttf"
            };
            for (const auto* f : regCandidates)
            {
                std::wstring p1 = exeDir + L"\\" + f;
                std::wstring p2 = winFonts + f;
                if (GetFileAttributesW(p1.c_str()) != INVALID_FILE_ATTRIBUTES) st.FontCollection->AddFontFile(p1.c_str());
                else if (GetFileAttributesW(p2.c_str()) != INVALID_FILE_ATTRIBUTES) st.FontCollection->AddFontFile(p2.c_str());
            }
            std::wstring sb1 = exeDir + L"\\seguisb.ttf";
            std::wstring sb2 = winFonts + L"seguisb.ttf";
            if (GetFileAttributesW(sb1.c_str()) != INVALID_FILE_ATTRIBUTES) st.FontCollection->AddFontFile(sb1.c_str());
            else if (GetFileAttributesW(sb2.c_str()) != INVALID_FILE_ATTRIBUTES) st.FontCollection->AddFontFile(sb2.c_str());

            int famCount = st.FontCollection->GetFamilyCount();
            if (famCount > 0)
            {
                std::vector<Gdiplus::FontFamily> fams(static_cast<size_t>(famCount));
                int found = 0;
                st.FontCollection->GetFamilies(famCount, fams.data(), &found);
                for (int i = 0; i < found; ++i)
                {
                    wchar_t name[LF_FACESIZE]{};
                    fams[i].GetFamilyName(name);
                    if (_wcsicmp(name, L"Segoe UI Semibold") == 0)
                    {
                        st.SemiFamily = fams[i].Clone();
                    }
                    else if (_wcsicmp(name, L"Segoe UI") == 0)
                    {
                        st.RegFamily = fams[i].Clone();
                    }
                }
            }

            if (!st.RegFamily)
            {
                auto sysReg = new Gdiplus::FontFamily(L"Segoe UI");
                st.RegFamily = sysReg->IsAvailable() && sysReg->IsStyleAvailable(Gdiplus::FontStyleRegular)
                    ? sysReg
                    : (delete sysReg, Gdiplus::FontFamily::GenericSansSerif()->Clone());
            }
            if (!st.SemiFamily)
            {
                auto sysSemi = new Gdiplus::FontFamily(L"Segoe UI Semibold");
                st.SemiFamily = sysSemi->IsAvailable() && sysSemi->IsStyleAvailable(Gdiplus::FontStyleRegular)
                    ? sysSemi
                    : (delete sysSemi, st.RegFamily->Clone());
            }

            RebuildFontsForScale(st);
        }

        void RebuildScaledResources(AppState& st, float newScale)
        {
            if (st.FontHeading && std::fabs(newScale - st.DpiScale) <= 0.01f) return;
            st.DpiScale = newScale;
            if (!st.RegFamily || !st.SemiFamily)
            {
                InitTypography(st);
            }
            else
            {
                RebuildFontsForScale(st);
            }

            int artPx = std::max(140, static_cast<int>(std::round(276.0f * st.DpiScale)));
            st.ArtGlobeScaled = LoadAndPrescaleArt(L"art-globe.png", artPx);
            st.ArtDriveScaled = LoadAndPrescaleArt(L"art-drive.png", artPx);
            st.ArtAccountScaled = LoadAndPrescaleArt(L"art-account.png", artPx);
            st.StaticBgCache.reset();
            st.CachedBgW = 0;
            st.CachedBgH = 0;
            st.BackBuffer.reset();
            st.BackBufW = 0;
            st.BackBufH = 0;
        }

        void TrySwitchToBestDisplayMode()
        {
            int curW = GetSystemMetrics(SM_CXSCREEN);
            int curH = GetSystemMetrics(SM_CYSCREEN);
            unsigned long long curArea = (curW > 0 && curH > 0)
                ? static_cast<unsigned long long>(curW) * static_cast<unsigned long long>(curH)
                : 0ULL;

            DEVMODEW best{};
            unsigned long long bestArea = curArea;
            bool bestWide = false;

            DEVMODEW dm{};
            dm.dmSize = sizeof(dm);
            for (DWORD i = 0; EnumDisplaySettingsW(nullptr, i, &dm); ++i)
            {
                if (dm.dmBitsPerPel != 32) continue;
                if (dm.dmPelsWidth < 800 || dm.dmPelsHeight < 600) continue;
                if (dm.dmPelsWidth > 3840 || dm.dmPelsHeight > 2160) continue;

                unsigned long long area = static_cast<unsigned long long>(dm.dmPelsWidth) * static_cast<unsigned long long>(dm.dmPelsHeight);
                bool wide = (dm.dmPelsWidth * 9 == dm.dmPelsHeight * 16) || (dm.dmPelsWidth * 10 == dm.dmPelsHeight * 16);
                if (area > bestArea || (area == bestArea && wide && !bestWide))
                {
                    DEVMODEW probe = dm;
                    probe.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL;
                    if (ChangeDisplaySettingsW(&probe, CDS_TEST) == DISP_CHANGE_SUCCESSFUL)
                    {
                        best = probe;
                        bestArea = area;
                        bestWide = wide;
                    }
                }
                ZeroMemory(&dm, sizeof(dm));
                dm.dmSize = sizeof(dm);
            }

            if (bestArea > curArea && best.dmPelsWidth > 0)
            {
                ChangeDisplaySettingsW(&best, 0);
            }
        }

        void SyncFullscreenToDisplay(AppState& st)
        {
            if (st.PreviewMode || !st.Hwnd) return;
            int sw = GetSystemMetrics(SM_CXSCREEN);
            int sh = GetSystemMetrics(SM_CYSCREEN);
            if (sw <= 0 || sh <= 0) return;
            SetWindowPos(st.Hwnd, nullptr, 0, 0, sw, sh, SWP_NOZORDER | SWP_NOACTIVATE);
            RebuildScaledResources(st, ComputeAdaptiveScale(sw, sh, false, st.OsDpiScale));
            InvalidateRect(st.Hwnd, nullptr, FALSE);
        }

        double EaseOutCubic(double t)
        {
            double inv = 1.0 - std::clamp(t, 0.0, 1.0);
            return 1.0 - (inv * inv * inv);
        }

        void AddRoundedRectPath(Gdiplus::GraphicsPath& path, float x, float y, float w, float h, float r)
        {
            float d = std::min(r * 2.0f, std::min(w, h));
            if (d <= 0.5f) { path.AddRectangle(Gdiplus::RectF(x, y, w, h)); return; }
            path.AddArc(x, y, d, d, 180.0f, 90.0f);
            path.AddArc(x + w - d, y, d, d, 270.0f, 90.0f);
            path.AddArc(x + w - d, y + h - d, d, d, 0.0f, 90.0f);
            path.AddArc(x, y + h - d, d, d, 90.0f, 90.0f);
            path.CloseFigure();
        }

        std::wstring FormatSizeInput(double gb)
        {
            wchar_t buf[32]{};
            swprintf_s(buf, L"%.1f", gb);
            return buf;
        }

        void SelectDefaultEditionAndScroll(AppState& st, int preferredIdx)
        {
            st.SelectedEditionIdx = 0;
            if (st.Editions.empty()) return;

            bool matched = false;
            if (preferredIdx > 0)
            {
                for (size_t i = 0; i < st.Editions.size(); ++i)
                {
                    if (st.Editions[i].Index == preferredIdx)
                    {
                        st.SelectedEditionIdx = static_cast<int>(i);
                        matched = true;
                        break;
                    }
                }
            }
            if (!matched)
            {
                for (size_t i = 0; i < st.Editions.size(); ++i)
                {
                    if (st.Editions[i].Name.find(L"Windows 11 Pro") != std::wstring::npos &&
                        st.Editions[i].Name.find(L"Pro N") == std::wstring::npos &&
                        st.Editions[i].Name.find(L"Workstations") == std::wstring::npos &&
                        st.Editions[i].Name.find(L"Education") == std::wstring::npos)
                    {
                        st.SelectedEditionIdx = static_cast<int>(i);
                        break;
                    }
                }
            }

            float s = st.DpiScale;
            float rowStride = 62.0f * s;
            float viewH = 278.0f * s;
            float itemTop = st.SelectedEditionIdx * rowStride;
            if (itemTop + rowStride > viewH)
            {
                st.EditionScrollY = std::max(0.0f, itemTop - viewH * 0.5f);
            }
            else
            {
                st.EditionScrollY = 0.0f;
            }
        }

        void RebuildDriveRows(AppState& st, int selectFirstPrimaryOnDisk = -1)
        {
            st.DriveRows.clear();
            bool uefi = IsUefiFirmware();
            int mediaDisk = st.PreviewMode ? -1 : FindPhysicalDiskForPath(st.MediaRoot);
            int autoSelectIdx = -1;

            for (size_t di = 0; di < st.Disks.size(); ++di)
            {
                const auto& d = st.Disks[di];
                bool isMediaDisk = d.DiskNumber == mediaDisk;
                DriveRow header;
                header.IsDiskHeader = true;
                header.DiskIndex = static_cast<int>(di);
                header.DiskNumber = d.DiskNumber;
                header.CanInstall = d.SizeGb >= 16.0 && !isMediaDisk;
                header.Title = L"Disk " + std::to_wstring(d.DiskNumber) + L"  " + d.FriendlyName;
                header.Subtitle = uefi
                    ? L"Clean installation prepares UEFI GPT (EFI, Windows, Recovery)"
                    : L"Clean installation prepares BIOS MBR (System, Windows)";
                if (isMediaDisk) header.Subtitle = L"Installation media - cannot be used as the install target";
                header.RightMeta = d.SizeText;
                st.DriveRows.push_back(header);

                for (size_t pi = 0; pi < d.Partitions.size(); ++pi)
                {
                    const auto& p = d.Partitions[pi];
                    DriveRow pr;
                    pr.IsDiskHeader = false;
                    pr.DiskIndex = static_cast<int>(di);
                    pr.PartitionIndex = static_cast<int>(pi);
                    pr.DiskNumber = d.DiskNumber;
                    pr.PartitionNumber = p.PartitionNumber;
                    pr.IsUnallocated = p.IsUnallocated;
                    pr.CanInstall = p.CanInstall && !isMediaDisk;
                    pr.IsMediaDisk = isMediaDisk;
                    if (p.IsUnallocated)
                    {
                        pr.Title = L"Unallocated space";
                        pr.Subtitle = isMediaDisk ? L"On the installation media disk"
                            : p.CanInstall ? L"Click New to configure size, or Install cleanly on disk" : L"Too small for Windows installation";
                    }
                    else
                    {
                        pr.Title = L"Partition " + std::to_wstring(p.PartitionNumber) + (p.Label.empty() ? L"" : L"  " + p.Label);
                        pr.Subtitle = p.Type + (p.FileSystem.empty() ? L"" : L"  " + p.FileSystem);
                    }
                    pr.RightMeta = p.SizeText;
                    int rowIdx = static_cast<int>(st.DriveRows.size());
                    st.DriveRows.push_back(pr);

                    if (selectFirstPrimaryOnDisk == d.DiskNumber && !p.IsUnallocated && pr.CanInstall && autoSelectIdx < 0)
                    {
                        autoSelectIdx = rowIdx;
                    }
                }
            }

            if (st.DriveRows.empty()) st.SelectedDriveRow = -1;
            else if (autoSelectIdx >= 0) st.SelectedDriveRow = autoSelectIdx;
            else if (st.SelectedDriveRow < 0 || st.SelectedDriveRow >= static_cast<int>(st.DriveRows.size()))
            {
                int firstInstallable = -1;
                for (size_t i = 0; i < st.DriveRows.size(); ++i)
                {
                    if (st.DriveRows[i].CanInstall && !st.DriveRows[i].IsDiskHeader)
                    {
                        firstInstallable = static_cast<int>(i);
                        break;
                    }
                }
                if (firstInstallable < 0)
                {
                    for (size_t i = 0; i < st.DriveRows.size(); ++i)
                    {
                        if (st.DriveRows[i].CanInstall) { firstInstallable = static_cast<int>(i); break; }
                    }
                }
                st.SelectedDriveRow = firstInstallable >= 0 ? firstInstallable : 0;
            }
        }

        std::vector<WimEdition> BuildPreviewEditionsMulti()
        {
            return {
                { 1, L"Windows 11 Home", L"Standard consumer edition", L"24.0 GB", 24.0 },
                { 2, L"Windows 11 Home N", L"Standard edition without media features", L"23.3 GB", 23.3 },
                { 4, L"Windows 11 Education", L"Academic edition", L"24.9 GB", 24.9 },
                { 6, L"Windows 11 Pro", L"Project Zero target edition", L"24.9 GB", 24.9 },
                { 8, L"Windows 11 Pro for Workstations", L"Workstation edition", L"24.9 GB", 24.9 }
            };
        }

        void RefreshStorageAndMediaSync(AppState& st)
        {
            if (st.PreviewMode)
            {
                st.MediaRoot = L"D:\\";
                st.ImagePath = L"D:\\sources\\install.wim";
                st.Editions = BuildPreviewEditionsMulti();
                st.Disks = BuildPreviewDisks();
                SelectDefaultEditionAndScroll(st, 6);
                RebuildDriveRows(st);
                return;
            }

            st.MediaRoot = FindInstallMediaRoot(st.ImagePath);
            std::wstring err;
            if (!st.ImagePath.empty())
            {
                st.Editions = QueryWimEditions(st.ImagePath, err);
            }
            else
            {
                err = L"Insert USB media containing Windows installation files, then click Rescan media.";
            }
            if (!err.empty()) { st.StatusNotice = err; st.StatusIsError = true; }
            else { st.StatusNotice.clear(); st.StatusIsError = false; }

            int pref = FindPreferredEditionIndex(st.MediaRoot);
            SelectDefaultEditionAndScroll(st, pref);

            std::wstring dErr;
            st.Disks = QueryDisksAndPartitions(dErr);
            if (!dErr.empty()) { st.StatusNotice = dErr; st.StatusIsError = true; }
            RebuildDriveRows(st);
        }

        void OpenNewPartitionBarForRow(AppState& st, const DriveRow& r)
        {
            double freeGb = 0.0;
            bool hasSys = false;
            if (r.DiskIndex >= 0 && r.DiskIndex < static_cast<int>(st.Disks.size()))
            {
                const auto& d = st.Disks[r.DiskIndex];
                freeGb = d.FreeGb;
                for (const auto& p : d.Partitions)
                {
                    if (!p.IsUnallocated && _wcsicmp(p.Type.c_str(), L"System") == 0) hasSys = true;
                }
            }
            bool uefi = IsUefiFirmware();
            double overheadGb = uefi ? (hasSys ? 0.72 : 1.0) : (hasSys ? 0.05 : 0.15);
            double usable = std::max(16.0, std::floor((freeGb - overheadGb) * 10.0) / 10.0);
            if (usable > freeGb) usable = std::floor(freeGb * 10.0) / 10.0;

            st.ShowConfirmBar = false;
            st.ShowNewPartBar = true;
            st.NewPartDiskNumber = r.DiskNumber;
            st.NewPartHasSysAlready = hasSys;
            st.NewPartMaxUsableGb = usable;
            st.NewPartDefaultGb = usable;
            st.NewPartSizeInput = FormatSizeInput(usable);
            st.StatusNotice.clear();
            st.StatusIsError = false;
        }

        void StartAsyncMediaRescan(AppState& st)
        {
            if (st.BusyWorking) return;
            auto self = st.SelfWeak.lock();
            if (!self) return;
            st.BusyWorking = true;
            st.StatusNotice = L"Rescanning drives for Windows installation media...";
            st.StatusIsError = false;
            InvalidateRect(st.Hwnd, nullptr, FALSE);

            bool preview = st.PreviewMode;
            std::thread([self, preview]()
            {
                std::wstring mRoot, imgPath, err, notice;
                std::vector<WimEdition> eds;
                int pref = 0;
                bool ok = false;

                if (preview)
                {
                    Sleep(220);
                    mRoot = L"D:\\";
                    imgPath = L"D:\\sources\\install.wim";
                    eds = BuildPreviewEditionsMulti();
                    pref = 6;
                    ok = true;
                    notice = L"Found 5 editions on D:\\ (Windows 11 Pro ready).";
                }
                else
                {
                    mRoot = FindInstallMediaRoot(imgPath);
                    if (!imgPath.empty())
                    {
                        eds = QueryWimEditions(imgPath, err);
                        ok = err.empty() && !eds.empty();
                        if (ok)
                        {
                            pref = FindPreferredEditionIndex(mRoot);
                            notice = L"Found " + std::to_wstring(eds.size()) + L" edition(s) on " + mRoot;
                        }
                        else
                        {
                            notice = err;
                        }
                    }
                    else
                    {
                        ok = false;
                        notice = L"No Windows installation media found on any drive.";
                    }
                }

                {
                    std::lock_guard<std::mutex> lk(self->AsyncMutex);
                    self->AsyncSuccess = ok;
                    self->AsyncReloadEditions = true;
                    self->AsyncReloadDisks = false;
                    self->AsyncMediaRoot = mRoot;
                    self->AsyncImagePath = imgPath;
                    self->AsyncEditions = std::move(eds);
                    self->AsyncPreferredIndex = pref;
                    self->AsyncNotice = notice;
                    self->AsyncSelectFirstPrimaryOnDisk = false;
                }
                PostToWindow(self, WM_APP + 11, 0, 0);
            }).detach();
        }

        void StartAsyncDiskWork(
            AppState& st,
            const std::wstring& busyText,
            bool selectFirstPrimaryAfter,
            int targetDisk,
            std::function<bool(std::wstring& outErr, std::wstring& outOkMsg)> workFn,
            const std::wstring& addDriverInfOnSuccess = L"")
        {
            if (st.BusyWorking) return;
            auto self = st.SelfWeak.lock();
            if (!self) return;
            st.BusyWorking = true;
            st.ShowConfirmBar = false;
            st.StatusNotice = busyText;
            st.StatusIsError = false;
            InvalidateRect(st.Hwnd, nullptr, FALSE);

            bool preview = st.PreviewMode;
            std::thread([self, preview, selectFirstPrimaryAfter, targetDisk, addDriverInfOnSuccess, workFn = std::move(workFn)]()
            {
                std::wstring err, okMsg, qErr;
                bool ok = workFn(err, okMsg);
                std::vector<DiskEntry> newDisks;
                if (preview)
                {
                    Sleep(200);
                    newDisks = BuildPreviewDisks();
                }
                else
                {
                    newDisks = QueryDisksAndPartitions(qErr);
                    if (!qErr.empty() && err.empty()) err = qErr;
                }

                {
                    std::lock_guard<std::mutex> lk(self->AsyncMutex);
                    bool clean = ok && qErr.empty();
                    self->AsyncSuccess = clean;
                    self->AsyncReloadEditions = false;
                    self->AsyncReloadDisks = true;
                    self->AsyncDisks = std::move(newDisks);
                    self->AsyncNotice = clean ? okMsg : err;
                    self->AsyncSelectFirstPrimaryOnDisk = ok && selectFirstPrimaryAfter;
                    self->AsyncTargetDisk = targetDisk;
                    self->AsyncAddedDriverInf = (ok && !addDriverInfOnSuccess.empty()) ? addDriverInfOnSuccess : L"";
                }
                PostToWindow(self, WM_APP + 11, 0, 0);
            }).detach();
        }

        void GoToStep(AppState& st, ScreenStep next)
        {
            if (st.Step == next) return;
            st.PrevStep = st.Step;
            st.StepDirection = static_cast<int>(next) >= static_cast<int>(st.Step) ? 1 : -1;
            st.Step = next;
            st.StepAnimT = 0.0;
            st.ShowConfirmBar = false;
            st.ShowNewPartBar = false;
            st.StatusNotice.clear();
            st.LastTick = GetTickCount();
            SetTimer(st.Hwnd, 1, 16, nullptr);
            InvalidateRect(st.Hwnd, nullptr, FALSE);
        }

        void StartRealOrPreviewInstall(AppState& st, const InstallTarget& target)
        {
            {
                std::lock_guard<std::mutex> lk(st.ProgressMutex);
                st.InstallRunning = true;
                st.InstallFinished = false;
                st.InstallFailed = false;
                st.TargetPct = 3;
                st.VisualPct = 3.0f;
                st.StageText = L"Preparing disk partitions...";
                st.InstallError.clear();
                st.InstallWarning.clear();
            }

            GoToStep(st, ScreenStep::Installing);
            SetTimer(st.Hwnd, 2, 16, nullptr);

            auto self = st.SelfWeak.lock();
            if (!self) return;

            int edIdx = (st.SelectedEditionIdx >= 0 && st.SelectedEditionIdx < static_cast<int>(st.Editions.size()))
                ? st.Editions[st.SelectedEditionIdx].Index : 1;
            std::wstring mediaRoot = st.MediaRoot;
            std::wstring imagePath = st.ImagePath;
            bool preview = st.PreviewMode;
            std::vector<std::wstring> extraDrivers = st.LoadedDriverInfs;

            std::thread([self, mediaRoot, imagePath, edIdx, target, preview, extraDrivers = std::move(extraDrivers)]()
            {
                std::wstring err, warning;
                bool ok = false;
                if (preview)
                {
                    const wchar_t* stages[] = {
                        L"Preparing disk partitions...",
                        L"Copying Windows files (24%)...",
                        L"Copying Windows files (68%)...",
                        L"Transferring Project Zero setup...",
                        L"Configuring boot loader..."
                    };
                    const int pcts[] = { 12, 34, 68, 88, 96 };
                    for (int i = 0; i < 5; ++i)
                    {
                        {
                            std::lock_guard<std::mutex> lk(self->ProgressMutex);
                            self->TargetPct = pcts[i];
                            self->StageText = stages[i];
                        }
                        Sleep(420);
                    }
                    ok = true;
                }
                else
                {
                    ok = ExecuteInstallation(mediaRoot, imagePath, edIdx, target, [&](int pct, const std::wstring& msg)
                    {
                        std::lock_guard<std::mutex> lk(self->ProgressMutex);
                        self->TargetPct = pct;
                        self->StageText = msg;
                    }, err, warning, extraDrivers);
                }

                {
                    std::lock_guard<std::mutex> lk(self->ProgressMutex);
                    self->InstallRunning = false;
                    self->InstallFinished = ok;
                    self->InstallFailed = !ok;
                    self->InstallWarning = warning;
                    if (ok) { self->TargetPct = 100; self->StageText = L"Installation complete."; }
                    else { self->InstallError = err; }
                }
                PostToWindow(self, WM_APP + 10, ok ? 1 : 0, 0);
            }).detach();
        }

        void EnsureStaticCache(AppState& st, int winW, int winH)
        {
            if (st.StaticBgCache && st.CachedBgW == winW && st.CachedBgH == winH) return;

            float s = st.DpiScale;
            st.CachedBgW = winW;
            st.CachedBgH = winH;
            st.StaticBgCache = std::make_unique<Gdiplus::Bitmap>(winW, winH, PixelFormat32bppPARGB);
            Gdiplus::Graphics g(st.StaticBgCache.get());
            g.SetSmoothingMode(Gdiplus::SmoothingModeHighQuality);
            g.SetTextRenderingHint(Gdiplus::TextRenderingHintAntiAliasGridFit);

            // Outer mist-lavender gradient
            {
                Gdiplus::LinearGradientBrush bgBrush(
                    Gdiplus::PointF(0, 0),
                    Gdiplus::PointF(static_cast<float>(winW), static_cast<float>(winH)),
                    Gdiplus::Color(255, 236, 232, 246),
                    Gdiplus::Color(255, 230, 224, 245));
                Gdiplus::Color colors[] = {
                    Gdiplus::Color(255, 236, 232, 246),
                    Gdiplus::Color(255, 245, 243, 251),
                    Gdiplus::Color(255, 230, 224, 245)
                };
                float pos[] = { 0.0f, 0.52f, 1.0f };
                bgBrush.SetInterpolationColors(colors, pos, 3);
                g.FillRectangle(&bgBrush, 0, 0, winW, winH);
            }

            float cardW = std::min(960.0f * s, winW - 36.0f * s);
            float cardH = std::min(620.0f * s, winH - 36.0f * s);
            float cardX = (winW - cardW) * 0.5f;
            float cardY = (winH - cardH) * 0.5f;
            float cardR = 16.0f * s;

            // Diffused plum shadow
            for (int layer = 4; layer >= 1; --layer)
            {
                float spread = layer * 5.0f * s;
                Gdiplus::GraphicsPath sp;
                AddRoundedRectPath(sp, cardX - spread * 0.35f, cardY + layer * 4.0f * s, cardW + spread * 0.7f, cardH + spread * 0.6f, cardR + spread * 0.25f);
                Gdiplus::SolidBrush sb(Gdiplus::Color(static_cast<BYTE>(6 * (5 - layer)), 36, 27, 75));
                g.FillPath(&sb, &sp);
            }

            // Ceramic White card
            Gdiplus::GraphicsPath cardPath;
            AddRoundedRectPath(cardPath, cardX, cardY, cardW, cardH, cardR);
            {
                Gdiplus::SolidBrush cb(Gdiplus::Color(255, 255, 255, 255));
                g.FillPath(&cb, &cardPath);
            }

            g.SetClip(&cardPath);
            float leftW = std::round(cardW * 0.42f);
            float rightX = cardX + leftW;
            float rightW = cardW - leftW;

            Gdiplus::Pen divPen(Gdiplus::Color(255, 239, 235, 247), 1.0f * s);
            g.DrawLine(&divPen, rightX, cardY, rightX, cardY + cardH);

            float navBarTop = cardY + cardH - 76.0f * s;
            g.DrawLine(&divPen, rightX, navBarTop, rightX + rightW, navBarTop);

            // Subtle Project Zero wordmark on top-left
            float bx = cardX + 34.0f * s;
            float by = cardY + 30.0f * s;
            Gdiplus::Pen ringPen(Gdiplus::Color(255, 23, 20, 34), 2.0f * s);
            g.DrawEllipse(&ringPen, bx, by + 2.0f * s, 14.0f * s, 14.0f * s);
            Gdiplus::Pen slashPen(Gdiplus::Color(255, 91, 70, 217), 2.0f * s);
            g.DrawLine(&slashPen, bx + 3.0f * s, by + 13.0f * s, bx + 11.0f * s, by + 5.0f * s);
            Gdiplus::SolidBrush brInk(Gdiplus::Color(255, 23, 20, 34));
            g.DrawString(L"Project Zero", -1, st.FontBrand.get(), Gdiplus::PointF(bx + 22.0f * s, by - 1.0f * s), &brInk);

            g.ResetClip();
            Gdiplus::Pen cardBorderPen(Gdiplus::Color(255, 223, 217, 238), 1.0f * s);
            g.DrawPath(&cardBorderPen, &cardPath);
        }

        void RenderFrame(AppState& st, HDC hdc, int winW, int winH)
        {
            st.HitControls.clear();
            float s = st.DpiScale;

            EnsureStaticCache(st, winW, winH);
            if (!st.BackBuffer || st.BackBufW != winW || st.BackBufH != winH)
            {
                st.BackBufW = winW;
                st.BackBufH = winH;
                st.BackBuffer = std::make_unique<Gdiplus::Bitmap>(winW, winH, PixelFormat32bppPARGB);
            }

            Gdiplus::Graphics g(st.BackBuffer.get());
            g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
            g.SetTextRenderingHint(Gdiplus::TextRenderingHintAntiAliasGridFit);

            // Instant blit of cached static backdrop + card
            g.DrawImage(st.StaticBgCache.get(), 0, 0);

            if (st.PreviewMode)
            {
                Gdiplus::RectF closeRect(winW - 44.0f * s, 14.0f * s, 30.0f * s, 30.0f * s);
                if (st.HoveredId == L"preview_close")
                {
                    Gdiplus::SolidBrush hb(Gdiplus::Color(35, 91, 70, 217));
                    g.FillEllipse(&hb, closeRect);
                }
                Gdiplus::Pen xp(Gdiplus::Color(200, 92, 86, 112), 1.6f * s);
                float cxp = closeRect.X + closeRect.Width / 2.0f;
                float cyp = closeRect.Y + closeRect.Height / 2.0f;
                float r = 5.0f * s;
                g.DrawLine(&xp, cxp - r, cyp - r, cxp + r, cyp + r);
                g.DrawLine(&xp, cxp + r, cyp - r, cxp - r, cyp + r);
                st.HitControls.push_back({ L"preview_close", closeRect, true });
            }

            float cardW = std::min(960.0f * s, winW - 36.0f * s);
            float cardH = std::min(620.0f * s, winH - 36.0f * s);
            float cardX = (winW - cardW) * 0.5f;
            float cardY = (winH - cardH) * 0.5f;
            float leftW = std::round(cardW * 0.42f);
            float rightX = cardX + leftW;
            float rightW = cardW - leftW;

            // Left column studio artwork (pre-scaled — zero CPU resampling lag!)
            {
                Gdiplus::Bitmap* art = nullptr;
                if (st.Step == ScreenStep::Edition) art = st.ArtGlobeScaled.get();
                else if (st.Step == ScreenStep::Drive || st.Step == ScreenStep::Installing) art = st.ArtDriveScaled.get();
                else art = st.ArtAccountScaled.get();

                if (art)
                {
                    float ax = cardX + (leftW - static_cast<float>(art->GetWidth())) * 0.5f;
                    float ay = cardY + (cardH - static_cast<float>(art->GetHeight())) * 0.5f + 8.0f * s;
                    g.DrawImage(art, ax, ay);
                }
            }

            Gdiplus::SolidBrush brInk(Gdiplus::Color(255, 23, 20, 34));
            Gdiplus::SolidBrush brSec(Gdiplus::Color(255, 92, 86, 112));
            Gdiplus::SolidBrush brMuted(Gdiplus::Color(255, 134, 127, 160));
            Gdiplus::SolidBrush brIris(Gdiplus::Color(255, 91, 70, 217));
            Gdiplus::SolidBrush brErrText(Gdiplus::Color(255, 164, 38, 59));

            double ease = EaseOutCubic(st.StepAnimT);
            float slideOffset = static_cast<float>((1.0 - ease) * 24.0 * s * st.StepDirection);
            float padX = 42.0f * s;
            float padY = 40.0f * s;
            float cx = rightX + padX + slideOffset;
            float cw = rightW - padX * 2.0f;
            float cy = cardY + padY;
            float navBarTop = cardY + cardH - 76.0f * s;

            Gdiplus::RectF rightClip(rightX + 2.0f, cardY + 2.0f, rightW - 4.0f, navBarTop - cardY - 3.0f);
            g.SetClip(rightClip);

            auto drawBtn = [&](const std::wstring& id, const std::wstring& text, float bx, float by, float bw, float bh, bool primary, bool enabled, bool danger = false)
            {
                bool hov = enabled && st.HoveredId == id;
                bool prs = enabled && st.PressedId == id;
                float sc = prs ? 0.97f : 1.0f;
                float dx = bw * (1.0f - sc) * 0.5f;
                float dy = bh * (1.0f - sc) * 0.5f;
                Gdiplus::RectF rc(bx + dx, by + dy, bw * sc, bh * sc);

                Gdiplus::GraphicsPath bp;
                AddRoundedRectPath(bp, rc.X, rc.Y, rc.Width, rc.Height, 8.0f * s);
                Gdiplus::Color fill;
                Gdiplus::Color border;
                Gdiplus::Color fg;
                float brdWidth = 1.0f * s;
                if (danger)
                {
                    fill = prs ? Gdiplus::Color(255, 162, 32, 52) : (hov ? Gdiplus::Color(255, 180, 38, 62) : Gdiplus::Color(255, 198, 54, 75));
                    border = fill;
                    fg = Gdiplus::Color(255, 255, 255, 255);
                }
                else if (primary)
                {
                    if (!enabled) fill = Gdiplus::Color(255, 210, 205, 228);
                    else if (prs) fill = Gdiplus::Color(255, 61, 41, 178);
                    else if (hov) fill = Gdiplus::Color(255, 74, 53, 198);
                    else fill = Gdiplus::Color(255, 91, 70, 217);
                    border = fill;
                    fg = Gdiplus::Color(255, 255, 255, 255);
                }
                else
                {
                    if (!enabled)
                    {
                        fill = Gdiplus::Color(255, 250, 249, 253);
                        border = Gdiplus::Color(255, 232, 228, 242);
                        fg = Gdiplus::Color(255, 174, 168, 192);
                    }
                    else if (prs)
                    {
                        fill = Gdiplus::Color(255, 228, 222, 247);
                        border = Gdiplus::Color(255, 91, 70, 217);
                        brdWidth = 1.3f * s;
                        fg = Gdiplus::Color(255, 23, 20, 34);
                    }
                    else if (hov)
                    {
                        fill = Gdiplus::Color(255, 242, 239, 251);
                        border = Gdiplus::Color(255, 142, 124, 230);
                        brdWidth = 1.2f * s;
                        fg = Gdiplus::Color(255, 23, 20, 34);
                    }
                    else
                    {
                        fill = Gdiplus::Color(255, 250, 249, 253);
                        border = Gdiplus::Color(255, 214, 206, 234);
                        fg = Gdiplus::Color(255, 23, 20, 34);
                    }
                }
                Gdiplus::SolidBrush fb(fill);
                g.FillPath(&fb, &bp);
                if (!primary && !danger)
                {
                    Gdiplus::Pen bpPen(border, brdWidth);
                    g.DrawPath(&bpPen, &bp);
                }
                Gdiplus::StringFormat sf;
                sf.SetAlignment(Gdiplus::StringAlignmentCenter);
                sf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                Gdiplus::SolidBrush fgb(fg);
                g.DrawString(text.c_str(), -1, (primary || danger) ? st.FontBtnPrimary.get() : st.FontBtnSecondary.get(), rc, &sf, &fgb);
                st.HitControls.push_back({ id, Gdiplus::RectF(bx, by, bw, bh), enabled });
            };

            if (st.Step == ScreenStep::Edition)
            {
                g.DrawString(L"Install Windows 11", -1, st.FontHeading.get(), Gdiplus::PointF(cx, cy), &brInk);
                g.DrawString(L"Select the edition to install from your boot media. Nothing on your drives is changed until the next step.",
                    -1, st.FontBody.get(), Gdiplus::RectF(cx, cy + 38.0f * s, cw, 44.0f * s), nullptr, &brSec);

                float ly = cy + 92.0f * s;
                g.DrawString(L"Edition", -1, st.FontLabel.get(), Gdiplus::PointF(cx, ly), &brInk);
                ly += 24.0f * s;

                float viewH = 266.0f * s;
                Gdiplus::RectF edView(cx, ly, cw, viewH);
                {
                    Gdiplus::GraphicsPath vp;
                    AddRoundedRectPath(vp, edView.X, edView.Y, edView.Width, edView.Height, 10.0f * s);
                    Gdiplus::SolidBrush vbg(Gdiplus::Color(255, 250, 249, 253));
                    g.FillPath(&vbg, &vp);
                    Gdiplus::Pen vbd(Gdiplus::Color(255, 231, 226, 243), 1.0f * s);
                    g.DrawPath(&vbd, &vp);
                }

                float rowH = 54.0f * s;
                float gap = 6.0f * s;
                float pad = 8.0f * s;
                float totalH = pad + st.Editions.size() * (rowH + gap);
                st.EditionMaxScrollY = std::max(0.0f, totalH - viewH + pad);
                st.EditionScrollY = std::clamp(st.EditionScrollY, 0.0f, st.EditionMaxScrollY);
                float trackReserve = st.EditionMaxScrollY > 1.0f ? 14.0f * s : 8.0f * s;

                g.SetClip(Gdiplus::RectF(edView.X + 2.0f, edView.Y + 2.0f, edView.Width - 4.0f, edView.Height - 4.0f));
                if (st.Editions.empty())
                {
                    Gdiplus::StringFormat ef;
                    ef.SetAlignment(Gdiplus::StringAlignmentCenter);
                    ef.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                    const wchar_t* emptyMsg = st.BusyWorking
                        ? L"Initializing hardware and scanning Windows editions..."
                        : L"No Windows editions loaded. Check installation media and click Rescan media.";
                    g.DrawString(emptyMsg, -1, st.FontBody.get(), edView, &ef, &brMuted);
                }
                float ry = edView.Y + pad - st.EditionScrollY;
                for (int i = 0; i < static_cast<int>(st.Editions.size()); ++i)
                {
                    const auto& ed = st.Editions[i];
                    Gdiplus::RectF rc(edView.X + 8.0f * s, ry, edView.Width - 8.0f * s - trackReserve, rowH);
                    if (rc.GetBottom() >= edView.Y && rc.Y <= edView.GetBottom())
                    {
                        bool sel = (i == st.SelectedEditionIdx);
                        std::wstring id = L"ed_" + std::to_wstring(i);
                        bool hov = st.HoveredId == id;
                        Gdiplus::GraphicsPath rp;
                        AddRoundedRectPath(rp, rc.X, rc.Y, rc.Width, rc.Height, 8.0f * s);

                        Gdiplus::Color fill = sel ? Gdiplus::Color(255, 242, 239, 251)
                            : (hov ? Gdiplus::Color(255, 245, 243, 250) : Gdiplus::Color(255, 255, 255, 255));
                        Gdiplus::Color brd = sel ? Gdiplus::Color(255, 91, 70, 217)
                            : (hov ? Gdiplus::Color(255, 190, 180, 224) : Gdiplus::Color(255, 232, 228, 242));
                        Gdiplus::SolidBrush rfb(fill);
                        g.FillPath(&rfb, &rp);
                        Gdiplus::Pen rbp(brd, sel ? 1.5f * s : 1.0f * s);
                        g.DrawPath(&rbp, &rp);

                        g.DrawString(ed.Name.c_str(), -1, sel ? st.FontRowTitle.get() : st.FontRowTitleIdle.get(),
                            Gdiplus::PointF(rc.X + 14.0f * s, rc.Y + 9.0f * s), &brInk);
                        std::wstring sub = ed.Description.empty() ? L"Windows 11 x64" : ed.Description;
                        g.DrawString(sub.c_str(), -1, st.FontRowSub.get(),
                            Gdiplus::PointF(rc.X + 14.0f * s, rc.Y + 29.0f * s), &brSec);

                        Gdiplus::StringFormat rf;
                        rf.SetAlignment(Gdiplus::StringAlignmentFar);
                        rf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                        g.DrawString(ed.SizeText.c_str(), -1, st.FontRowSub.get(),
                            Gdiplus::RectF(rc.X, rc.Y, rc.Width - 14.0f * s, rc.Height), &rf, &brSec);

                        Gdiplus::RectF hitRc = rc;
                        if (hitRc.Y < edView.Y) { hitRc.Height -= (edView.Y - hitRc.Y); hitRc.Y = edView.Y; }
                        if (hitRc.GetBottom() > edView.GetBottom()) { hitRc.Height = edView.GetBottom() - hitRc.Y; }
                        if (hitRc.Height > 4.0f) st.HitControls.push_back({ id, hitRc, !st.BusyWorking, i });
                    }
                    ry += rowH + gap;
                }

                // Minimalist rounded scrollbar thumb if list overflows
                if (st.EditionMaxScrollY > 1.0f)
                {
                    float trackH = edView.Height - 16.0f * s;
                    float thumbH = std::max(28.0f * s, trackH * (edView.Height / totalH));
                    float thumbY = edView.Y + 8.0f * s + (trackH - thumbH) * (st.EditionScrollY / st.EditionMaxScrollY);
                    Gdiplus::GraphicsPath tp;
                    AddRoundedRectPath(tp, edView.GetRight() - 9.0f * s, thumbY, 5.0f * s, thumbH, 2.5f * s);
                    Gdiplus::SolidBrush tbr(Gdiplus::Color(255, 208, 200, 228));
                    g.FillPath(&tbr, &tp);
                }

                g.SetClip(rightClip);
                float belowY = edView.GetBottom() + 14.0f * s;
                drawBtn(L"rescan_media", st.BusyWorking ? L"Scanning..." : L"Rescan media", cx, belowY, 118.0f * s, 32.0f * s, false, !st.BusyWorking);

                std::wstring infoTxt = !st.StatusNotice.empty()
                    ? st.StatusNotice
                    : (L"Media location: " + (st.MediaRoot.empty() ? L"Not found" : st.MediaRoot));
                g.DrawString(infoTxt.c_str(), -1, st.FontRowSub.get(),
                    Gdiplus::RectF(cx + 130.0f * s, belowY + 7.0f * s, cw - 130.0f * s, 34.0f * s),
                    nullptr, st.StatusIsError ? &brErrText : &brSec);
            }
            else if (st.Step == ScreenStep::Drive)
            {
                g.DrawString(L"Choose where to install", -1, st.FontHeading.get(), Gdiplus::PointF(cx, cy), &brInk);
                g.DrawString(L"Select a whole disk for a clean setup, or pick an existing partition.",
                    -1, st.FontBody.get(), Gdiplus::PointF(cx, cy + 36.0f * s), &brSec);

                float listY = cy + 68.0f * s;
                float listH = (st.ShowConfirmBar || st.ShowNewPartBar) ? 242.0f * s : 302.0f * s;
                Gdiplus::RectF viewRect(cx, listY, cw, listH);
                {
                    Gdiplus::GraphicsPath vp;
                    AddRoundedRectPath(vp, viewRect.X, viewRect.Y, viewRect.Width, viewRect.Height, 10.0f * s);
                    Gdiplus::SolidBrush vbg(Gdiplus::Color(255, 250, 249, 253));
                    g.FillPath(&vbg, &vp);
                    Gdiplus::Pen vbd(Gdiplus::Color(255, 231, 226, 243), 1.0f * s);
                    g.DrawPath(&vbd, &vp);
                }

                float innerPad = 8.0f * s;
                float totalContentH = innerPad;
                for (const auto& r : st.DriveRows)
                {
                    totalContentH += (r.IsDiskHeader ? 50.0f : 48.0f) * s + 5.0f * s;
                }
                st.DriveMaxScrollY = std::max(0.0f, totalContentH - listH + innerPad);
                st.DriveScrollY = std::clamp(st.DriveScrollY, 0.0f, st.DriveMaxScrollY);
                float trackReserve = st.DriveMaxScrollY > 1.0f ? 16.0f * s : 8.0f * s;

                g.SetClip(Gdiplus::RectF(viewRect.X + 2.0f, viewRect.Y + 2.0f, viewRect.Width - 4.0f, viewRect.Height - 4.0f));
                float ry = viewRect.Y + innerPad - st.DriveScrollY;
                for (int i = 0; i < static_cast<int>(st.DriveRows.size()); ++i)
                {
                    const auto& row = st.DriveRows[i];
                    float rh = (row.IsDiskHeader ? 50.0f : 48.0f) * s;
                    float indent = row.IsDiskHeader ? 8.0f * s : 24.0f * s;
                    Gdiplus::RectF rc(viewRect.X + indent, ry, viewRect.Width - indent - trackReserve, rh);
                    if (rc.GetBottom() >= viewRect.Y && rc.Y <= viewRect.GetBottom())
                    {
                        bool sel = (i == st.SelectedDriveRow);
                        std::wstring id = L"drv_" + std::to_wstring(i);
                        bool hov = st.HoveredId == id;
                        Gdiplus::GraphicsPath rp;
                        AddRoundedRectPath(rp, rc.X, rc.Y, rc.Width, rc.Height, 8.0f * s);

                        Gdiplus::Color fill = sel ? Gdiplus::Color(255, 242, 239, 251)
                            : (hov ? Gdiplus::Color(255, 245, 243, 250) : Gdiplus::Color(255, 255, 255, 255));
                        Gdiplus::Color brd = sel ? Gdiplus::Color(255, 91, 70, 217)
                            : (hov ? Gdiplus::Color(255, 190, 180, 224) : Gdiplus::Color(255, 232, 228, 242));
                        Gdiplus::SolidBrush rfb(fill);
                        g.FillPath(&rfb, &rp);
                        Gdiplus::Pen rbp(brd, sel ? 1.5f * s : 1.0f * s);
                        g.DrawPath(&rbp, &rp);

                        g.DrawString(row.Title.c_str(), -1, (sel || row.IsDiskHeader) ? st.FontRowTitle.get() : st.FontRowTitleIdle.get(),
                            Gdiplus::PointF(rc.X + 12.0f * s, rc.Y + 7.0f * s), &brInk);
                        g.DrawString(row.Subtitle.c_str(), -1, st.FontRowSub.get(),
                            Gdiplus::PointF(rc.X + 12.0f * s, rc.Y + 26.0f * s), &brSec);

                        Gdiplus::StringFormat rf;
                        rf.SetAlignment(Gdiplus::StringAlignmentFar);
                        rf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                        g.DrawString(row.RightMeta.c_str(), -1, st.FontRowSub.get(),
                            Gdiplus::RectF(rc.X, rc.Y, rc.Width - 12.0f * s, rc.Height), &rf, &brSec);

                        Gdiplus::RectF hitRc = rc;
                        if (hitRc.Y < viewRect.Y) { hitRc.Height -= (viewRect.Y - hitRc.Y); hitRc.Y = viewRect.Y; }
                        if (hitRc.GetBottom() > viewRect.GetBottom()) { hitRc.Height = viewRect.GetBottom() - hitRc.Y; }
                        if (hitRc.Height > 4.0f) st.HitControls.push_back({ id, hitRc, !st.BusyWorking, i });
                    }
                    ry += rh + 5.0f * s;
                }

                if (st.DriveMaxScrollY > 1.0f)
                {
                    float trackH = viewRect.Height - 16.0f * s;
                    float thumbH = std::max(28.0f * s, trackH * (viewRect.Height / totalContentH));
                    float thumbY = viewRect.Y + 8.0f * s + (trackH - thumbH) * (st.DriveScrollY / st.DriveMaxScrollY);
                    Gdiplus::GraphicsPath tp;
                    AddRoundedRectPath(tp, viewRect.GetRight() - 9.0f * s, thumbY, 5.0f * s, thumbH, 2.5f * s);
                    Gdiplus::SolidBrush tbr(Gdiplus::Color(255, 208, 200, 228));
                    g.FillPath(&tbr, &tp);
                }

                g.SetClip(rightClip);

                float toolY = listY + listH + 10.0f * s;
                bool hasRow = st.SelectedDriveRow >= 0 && st.SelectedDriveRow < static_cast<int>(st.DriveRows.size());
                const DriveRow* selRow = hasRow ? &st.DriveRows[st.SelectedDriveRow] : nullptr;
                bool isPart = selRow && !selRow->IsDiskHeader && !selRow->IsUnallocated && selRow->PartitionNumber > 0;
                bool canErase = isPart && !selRow->IsMediaDisk && !st.BusyWorking;
                bool diskHasFree = selRow && selRow->IsDiskHeader && selRow->DiskIndex >= 0
                    && selRow->DiskIndex < static_cast<int>(st.Disks.size()) && st.Disks[selRow->DiskIndex].FreeGb >= 1.0;
                bool canNew = (selRow && selRow->IsUnallocated) || diskHasFree;

                drawBtn(L"act_format", L"Format", cx, toolY, 74.0f * s, 32.0f * s, false, canErase);
                drawBtn(L"act_delete", L"Delete", cx + 80.0f * s, toolY, 74.0f * s, 32.0f * s, false, canErase);
                drawBtn(L"act_new", L"New", cx + 160.0f * s, toolY, 64.0f * s, 32.0f * s, false, canNew && !st.BusyWorking);
                drawBtn(L"act_driver", L"Load driver", cx + cw - 176.0f * s, toolY, 96.0f * s, 32.0f * s, false, !st.BusyWorking);
                drawBtn(L"act_refresh", L"Refresh", cx + cw - 74.0f * s, toolY, 74.0f * s, 32.0f * s, false, !st.BusyWorking);

                if (st.ShowNewPartBar)
                {
                    float nby = toolY + 40.0f * s;
                    Gdiplus::RectF nbr(cx, nby, cw, 68.0f * s);
                    Gdiplus::GraphicsPath nbp;
                    AddRoundedRectPath(nbp, nbr.X, nbr.Y, nbr.Width, nbr.Height, 8.0f * s);
                    Gdiplus::SolidBrush nbfb(Gdiplus::Color(255, 247, 245, 252));
                    g.FillPath(&nbfb, &nbp);
                    Gdiplus::Pen nbpen(Gdiplus::Color(255, 214, 206, 234), 1.0f * s);
                    g.DrawPath(&nbpen, &nbp);

                    g.DrawString(L"Size (GB)", -1, st.FontLabel.get(), Gdiplus::PointF(nbr.X + 12.0f * s, nbr.Y + 12.0f * s), &brInk);

                    // Numeric input field
                    Gdiplus::RectF inpRc(nbr.X + 78.0f * s, nbr.Y + 8.0f * s, 72.0f * s, 28.0f * s);
                    Gdiplus::GraphicsPath ip;
                    AddRoundedRectPath(ip, inpRc.X, inpRc.Y, inpRc.Width, inpRc.Height, 6.0f * s);
                    Gdiplus::SolidBrush ifb(Gdiplus::Color(255, 255, 255, 255));
                    g.FillPath(&ifb, &ip);
                    Gdiplus::Pen ipen(Gdiplus::Color(255, 91, 70, 217), 1.4f * s);
                    g.DrawPath(&ipen, &ip);
                    Gdiplus::StringFormat isf;
                    isf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                    g.DrawString((st.NewPartSizeInput + L"|").c_str(), -1, st.FontRowTitleIdle.get(),
                        Gdiplus::RectF(inpRc.X + 8.0f * s, inpRc.Y, inpRc.Width - 12.0f * s, inpRc.Height), &isf, &brInk);

                    drawBtn(L"new_minus", L"-5", nbr.X + 158.0f * s, nbr.Y + 8.0f * s, 38.0f * s, 28.0f * s, false, !st.BusyWorking);
                    drawBtn(L"new_plus", L"+5", nbr.X + 202.0f * s, nbr.Y + 8.0f * s, 38.0f * s, 28.0f * s, false, !st.BusyWorking);
                    drawBtn(L"new_max", L"Default", nbr.X + 246.0f * s, nbr.Y + 8.0f * s, 66.0f * s, 28.0f * s, false, !st.BusyWorking);

                    drawBtn(L"new_cancel", L"Cancel", nbr.GetRight() - 156.0f * s, nbr.Y + 8.0f * s, 70.0f * s, 28.0f * s, false, !st.BusyWorking);
                    drawBtn(L"new_create", L"Create", nbr.GetRight() - 80.0f * s, nbr.Y + 8.0f * s, 70.0f * s, 28.0f * s, true, !st.BusyWorking);

                    std::wstring helper = st.NewPartHasSysAlready
                        ? L"Creates an NTFS partition on this drive."
                        : (IsUefiFirmware()
                            ? L"Creates EFI System (260 MB) and Recovery (700 MB) partitions automatically."
                            : L"Creates active System (100 MB) and Windows partitions automatically.");
                    g.DrawString(helper.c_str(), -1, st.FontRowSub.get(), Gdiplus::PointF(nbr.X + 12.0f * s, nbr.Y + 44.0f * s), &brSec);
                }
                else if (st.ShowConfirmBar)
                {
                    float cby = toolY + 40.0f * s;
                    Gdiplus::RectF cbr(cx, cby, cw, 56.0f * s);
                    Gdiplus::GraphicsPath cbp;
                    AddRoundedRectPath(cbp, cbr.X, cbr.Y, cbr.Width, cbr.Height, 8.0f * s);
                    Gdiplus::SolidBrush cbfb(Gdiplus::Color(255, 253, 242, 244));
                    g.FillPath(&cbfb, &cbp);
                    Gdiplus::Pen cbpen(Gdiplus::Color(255, 245, 194, 202), 1.0f * s);
                    g.DrawPath(&cbpen, &cbp);

                    g.DrawString(st.ConfirmText.c_str(), -1, st.FontRowSub.get(),
                        Gdiplus::RectF(cbr.X + 12.0f * s, cbr.Y + 8.0f * s, cbr.Width - 180.0f * s, 40.0f * s), nullptr, &brErrText);
                    drawBtn(L"confirm_no", L"Cancel", cbr.GetRight() - 164.0f * s, cbr.Y + 12.0f * s, 74.0f * s, 32.0f * s, false, !st.BusyWorking);
                    drawBtn(L"confirm_yes", L"Confirm", cbr.GetRight() - 84.0f * s, cbr.Y + 12.0f * s, 74.0f * s, 32.0f * s, false, !st.BusyWorking, true);
                }
                else if (!st.StatusNotice.empty())
                {
                    g.DrawString(st.StatusNotice.c_str(), -1, st.FontRowSub.get(),
                        Gdiplus::RectF(cx, toolY + 42.0f * s, cw, 34.0f * s), nullptr, st.StatusIsError ? &brErrText : &brSec);
                }
            }
            else if (st.Step == ScreenStep::Installing)
            {
                std::wstring stage;
                bool failed = false;
                std::wstring err;
                float pct = 0.0f;
                {
                    std::lock_guard<std::mutex> lk(st.ProgressMutex);
                    stage = st.StageText;
                    failed = st.InstallFailed;
                    err = st.InstallError;
                    pct = st.VisualPct;
                }

                g.DrawString(failed ? L"Installation stopped" : L"Installing Windows 11", -1, st.FontHeading.get(), Gdiplus::PointF(cx, cy), &brInk);

                if (failed)
                {
                    Gdiplus::RectF er(cx, cy + 52.0f * s, cw, 110.0f * s);
                    Gdiplus::GraphicsPath ep;
                    AddRoundedRectPath(ep, er.X, er.Y, er.Width, er.Height, 10.0f * s);
                    Gdiplus::SolidBrush efb(Gdiplus::Color(255, 253, 242, 244));
                    g.FillPath(&efb, &ep);
                    Gdiplus::Pen ebp(Gdiplus::Color(255, 245, 194, 202), 1.0f * s);
                    g.DrawPath(&ebp, &ep);
                    g.DrawString(err.c_str(), -1, st.FontBody.get(),
                        Gdiplus::RectF(er.X + 16.0f * s, er.Y + 16.0f * s, er.Width - 32.0f * s, er.Height - 32.0f * s), nullptr, &brErrText);

                    drawBtn(L"err_back", L"Back to drives", cx, cy + 184.0f * s, 130.0f * s, 36.0f * s, false, true);
                    drawBtn(L"err_cmd", L"Command Prompt", cx + 140.0f * s, cy + 184.0f * s, 146.0f * s, 36.0f * s, false, true);
                }
                else
                {
                    g.DrawString(stage.c_str(), -1, st.FontBody.get(), Gdiplus::PointF(cx, cy + 44.0f * s), &brSec);

                    float barY = cy + 92.0f * s;
                    float barH = 8.0f * s;
                    Gdiplus::GraphicsPath trackP;
                    AddRoundedRectPath(trackP, cx, barY, cw, barH, 4.0f * s);
                    Gdiplus::SolidBrush tb(Gdiplus::Color(255, 236, 232, 246));
                    g.FillPath(&tb, &trackP);

                    float fillW = std::max(14.0f * s, cw * std::clamp(pct / 100.0f, 0.0f, 1.0f));
                    Gdiplus::GraphicsPath fillP;
                    AddRoundedRectPath(fillP, cx, barY, fillW, barH, 4.0f * s);
                    g.FillPath(&brIris, &fillP);

                    wchar_t pctTxt[32]{};
                    swprintf_s(pctTxt, L"%d%%", static_cast<int>(std::round(pct)));
                    g.DrawString(pctTxt, -1, st.FontLabel.get(), Gdiplus::PointF(cx, barY + 18.0f * s), &brIris);

                    g.DrawString(L"Keep your PC powered on. Once files are copied, your computer will restart into first-boot personalization.",
                        -1, st.FontBody.get(), Gdiplus::RectF(cx, barY + 56.0f * s, cw, 56.0f * s), nullptr, &brMuted);
                }
            }
            else if (st.Step == ScreenStep::Done)
            {
                g.DrawString(L"Windows installation complete", -1, st.FontHeading.get(), Gdiplus::PointF(cx, cy), &brInk);
                g.DrawString(L"Your boot files and Project Zero setup are ready. Remove any USB installation media before restarting if your firmware boots from USB automatically.",
                    -1, st.FontBody.get(), Gdiplus::RectF(cx, cy + 46.0f * s, cw, 72.0f * s), nullptr, &brSec);
                std::lock_guard<std::mutex> lk(st.ProgressMutex);
                g.DrawString(st.InstallWarning.c_str(), -1, st.FontBody.get(),
                    Gdiplus::RectF(cx, cy + 130.0f * s, cw, 72.0f * s), nullptr, &brErrText);
            }

            // Bottom footer (unclipped horizontal nav area inside card)
            g.ResetClip();
            float navCtrlY = navBarTop + 19.0f * s;
            float sx = rightX + 42.0f * s;
            for (int i = 0; i < 3; ++i)
            {
                bool active = (i == static_cast<int>(st.Step)) || (i == 2 && st.Step == ScreenStep::Done);
                float sw = active ? 18.0f * s : 6.0f * s;
                Gdiplus::GraphicsPath sp;
                AddRoundedRectPath(sp, sx, navCtrlY + 16.0f * s, sw, 6.0f * s, 3.0f * s);
                Gdiplus::SolidBrush sb(active ? Gdiplus::Color(255, 91, 70, 217) : Gdiplus::Color(255, 223, 217, 238));
                g.FillPath(&sb, &sp);
                sx += sw + 6.0f * s;
            }

            if (st.Step != ScreenStep::Installing && st.Step != ScreenStep::Done)
            {
                Gdiplus::RectF linkRc(rightX + 104.0f * s, navCtrlY + 4.0f * s, 118.0f * s, 30.0f * s);
                Gdiplus::StringFormat lf;
                lf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                bool hov = st.HoveredId == L"standard_setup";
                Gdiplus::SolidBrush lbr(hov ? Gdiplus::Color(255, 91, 70, 217) : Gdiplus::Color(255, 134, 127, 160));
                g.DrawString(L"Standard Setup", -1, st.FontSmallLink.get(), linkRc, &lf, &lbr);
                st.HitControls.push_back({ L"standard_setup", linkRc, !st.BusyWorking });
            }

            float btnRight = rightX + rightW - 42.0f * s;
            if (st.Step == ScreenStep::Edition)
            {
                bool canNext = !st.BusyWorking && !st.Editions.empty() && st.SelectedEditionIdx >= 0;
                drawBtn(L"nav_next", L"Next", btnRight - 104.0f * s, navCtrlY, 104.0f * s, 38.0f * s, true, canNext);
            }
            else if (st.Step == ScreenStep::Drive)
            {
                bool hasRow = st.SelectedDriveRow >= 0 && st.SelectedDriveRow < static_cast<int>(st.DriveRows.size());
                bool canInstall = !st.BusyWorking && hasRow && st.DriveRows[st.SelectedDriveRow].CanInstall;
                drawBtn(L"nav_back", L"Back", btnRight - 196.0f * s, navCtrlY, 84.0f * s, 38.0f * s, false, !st.BusyWorking);
                drawBtn(L"nav_install", L"Install", btnRight - 104.0f * s, navCtrlY, 104.0f * s, 38.0f * s, true, canInstall);
            }
            else if (st.Step == ScreenStep::Done)
            {
                if (st.RebootTriggered)
                {
                    drawBtn(L"nav_restart", L"Restarting...", btnRight - 156.0f * s, navCtrlY, 156.0f * s, 38.0f * s, true, false);
                }
                else
                {
                    wchar_t rbt[32]{};
                    swprintf_s(rbt, L"Restart now (%ds)", std::max(0, st.RebootCountdownSec));
                    drawBtn(L"nav_restart", rbt, btnRight - 156.0f * s, navCtrlY, 156.0f * s, 38.0f * s, true, true);
                }
            }

            // Blit cached backbuffer directly to screen DC
            HDC srcDc = CreateCompatibleDC(hdc);
            HBITMAP hBmp = nullptr;
            st.BackBuffer->GetHBITMAP(Gdiplus::Color(255, 255, 255, 255), &hBmp);
            if (hBmp)
            {
                HGDIOBJ old = SelectObject(srcDc, hBmp);
                BitBlt(hdc, 0, 0, winW, winH, srcDc, 0, 0, SRCCOPY);
                SelectObject(srcDc, old);
                DeleteObject(hBmp);
            }
            DeleteDC(srcDc);
        }

        void TriggerRebootNow(AppState& st)
        {
            if (st.RebootTriggered) return;
            st.RebootTriggered = true;
            st.RebootCountdownSec = 0;
            if (st.Hwnd)
            {
                KillTimer(st.Hwnd, 2);
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                UpdateWindow(st.Hwnd);
            }
            RebootNow();
        }

        void HandleClick(AppState& st, const HitControl& ctl)
        {
            if (ctl.Id == L"preview_close")
            {
                PostQuitMessage(0);
                return;
            }
            if (ctl.Id == L"nav_restart")
            {
                TriggerRebootNow(st);
                return;
            }
            if (ctl.Id == L"standard_setup")
            {
                if (st.PreviewMode)
                {
                    st.StatusNotice = L"In live USB boot, this launches X:\\sources\\setup.exe as fallback.";
                    st.StatusIsError = false;
                    InvalidateRect(st.Hwnd, nullptr, FALSE);
                }
                else if (LaunchStandardWindowsSetup())
                {
                    PostQuitMessage(0);
                }
                else
                {
                    st.StatusNotice = L"Standard Setup (X:\\sources\\setup.exe) was not found in this WinPE image.";
                    st.StatusIsError = true;
                    InvalidateRect(st.Hwnd, nullptr, FALSE);
                }
                return;
            }
            if (ctl.Id.rfind(L"ed_", 0) == 0)
            {
                st.SelectedEditionIdx = ctl.ListIndex;
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"rescan_media")
            {
                StartAsyncMediaRescan(st);
                return;
            }
            if (ctl.Id == L"nav_next")
            {
                GoToStep(st, ScreenStep::Drive);
                return;
            }
            if (ctl.Id == L"nav_back" || ctl.Id == L"err_back")
            {
                GoToStep(st, ctl.Id == L"err_back" ? ScreenStep::Drive : ScreenStep::Edition);
                return;
            }
            if (ctl.Id.rfind(L"drv_", 0) == 0)
            {
                st.SelectedDriveRow = ctl.ListIndex;
                st.ShowConfirmBar = false;
                st.ShowNewPartBar = false;
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"act_refresh")
            {
                StartAsyncDiskWork(st, L"Refreshing storage devices...", false, -1,
                    [](std::wstring&, std::wstring& okMsg)
                    {
                        okMsg = L"Storage devices refreshed.";
                        return true;
                    });
                return;
            }
            if (ctl.Id == L"act_driver")
            {
                wchar_t fileBuf[MAX_PATH]{};
                OPENFILENAMEW ofn{ sizeof(ofn) };
                ofn.hwndOwner = st.Hwnd;
                ofn.lpstrFilter = L"Driver INF (*.inf)\0*.inf\0All Files\0*.*\0";
                ofn.lpstrFile = fileBuf;
                ofn.nMaxFile = MAX_PATH;
                ofn.Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST;
                if (GetOpenFileNameW(&ofn))
                {
                    std::wstring inf(fileBuf);
                    if (st.PreviewMode)
                    {
                        st.StatusNotice = L"Preview: driver INF selected (" + inf + L").";
                        st.StatusIsError = false;
                        InvalidateRect(st.Hwnd, nullptr, FALSE);
                    }
                    else
                    {
                        StartAsyncDiskWork(st, L"Loading storage driver and rescanning disks...", false, -1,
                            [inf](std::wstring& outErr, std::wstring& okMsg)
                            {
                                std::wstring outLog;
                                if (!LoadDriverInf(inf, outLog))
                                {
                                    outErr = L"Driver could not be loaded cleanly.";
                                    return false;
                                }
                                okMsg = L"Driver loaded and storage devices refreshed.";
                                return true;
                            }, inf);
                    }
                }
                return;
            }
            if (ctl.Id == L"act_new" && st.SelectedDriveRow >= 0 && st.SelectedDriveRow < static_cast<int>(st.DriveRows.size()))
            {
                OpenNewPartitionBarForRow(st, st.DriveRows[st.SelectedDriveRow]);
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"new_minus" || ctl.Id == L"new_plus" || ctl.Id == L"new_max")
            {
                double cur = wcstod(st.NewPartSizeInput.c_str(), nullptr);
                if (ctl.Id == L"new_max") cur = st.NewPartDefaultGb;
                else if (ctl.Id == L"new_minus") cur = std::max(16.0, cur - 5.0);
                else if (ctl.Id == L"new_plus") cur = std::min(st.NewPartMaxUsableGb, cur + 5.0);
                st.NewPartSizeInput = FormatSizeInput(cur);
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"new_cancel")
            {
                st.ShowNewPartBar = false;
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"new_create")
            {
                double gb = wcstod(st.NewPartSizeInput.c_str(), nullptr);
                if (gb < 16.0 || gb > st.NewPartMaxUsableGb + 0.5)
                {
                    st.StatusNotice = L"Enter a partition size between 16.0 GB and " + FormatSizeInput(st.NewPartMaxUsableGb) + L" GB.";
                    st.StatusIsError = true;
                    st.ShowNewPartBar = false;
                    InvalidateRect(st.Hwnd, nullptr, FALSE);
                    return;
                }
                int diskNum = st.NewPartDiskNumber;
                bool useFullDisk = std::abs(gb - st.NewPartDefaultGb) < 0.08;
                unsigned long long sizeMb = useFullDisk ? 0ULL : static_cast<unsigned long long>(std::llround(gb * 1024.0));
                st.ShowNewPartBar = false;

                if (st.PreviewMode)
                {
                    st.StatusNotice = L"Preview: ready to create " + FormatSizeInput(gb) + L" GB Windows + EFI + Recovery partitions on live boot.";
                    st.StatusIsError = false;
                    InvalidateRect(st.Hwnd, nullptr, FALSE);
                    return;
                }

                StartAsyncDiskWork(st, L"Creating EFI, Windows, and Recovery partitions...", true, diskNum,
                    [diskNum, sizeMb](std::wstring& outErr, std::wstring& okMsg)
                    {
                        if (!CreateNewPartition(diskNum, sizeMb, outErr)) return false;
                        okMsg = L"Partitions created cleanly. Ready to install.";
                        return true;
                    });
                return;
            }
            if (ctl.Id == L"act_format" || ctl.Id == L"act_delete" || ctl.Id == L"nav_install")
            {
                if (st.SelectedDriveRow < 0 || st.SelectedDriveRow >= static_cast<int>(st.DriveRows.size())) return;
                const auto& r = st.DriveRows[st.SelectedDriveRow];
                st.ShowNewPartBar = false;
                if (ctl.Id == L"act_format")
                {
                    st.ConfirmAction = 2;
                    st.ConfirmText = L"Format Partition " + std::to_wstring(r.PartitionNumber) + L" on Disk " + std::to_wstring(r.DiskNumber) + L"? Data on this partition will be erased.";
                    st.ShowConfirmBar = true;
                }
                else if (ctl.Id == L"act_delete")
                {
                    st.ConfirmAction = 3;
                    st.ConfirmText = L"Delete Partition " + std::to_wstring(r.PartitionNumber) + L" on Disk " + std::to_wstring(r.DiskNumber) + L"? All data will be lost.";
                    st.ShowConfirmBar = true;
                }
                else
                {
                    if (r.IsDiskHeader || r.IsUnallocated)
                    {
                        st.ConfirmAction = 1;
                        st.ConfirmText = L"Clean install on Disk " + std::to_wstring(r.DiskNumber) + L" (" + r.RightMeta + L")? Existing partitions on this disk will be erased.";
                        st.ShowConfirmBar = true;
                    }
                    else
                    {
                        st.ConfirmAction = 4;
                        st.ConfirmText = L"Install onto Partition " + std::to_wstring(r.PartitionNumber) + L" on Disk " + std::to_wstring(r.DiskNumber) + L"? That partition will be formatted.";
                        st.ShowConfirmBar = true;
                    }
                }
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"confirm_no")
            {
                st.ShowConfirmBar = false;
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"confirm_yes" && st.SelectedDriveRow >= 0 && st.SelectedDriveRow < static_cast<int>(st.DriveRows.size()))
            {
                const auto r = st.DriveRows[st.SelectedDriveRow];
                int act = st.ConfirmAction;
                st.ShowConfirmBar = false;
                if (act == 2 || act == 3)
                {
                    if (st.PreviewMode)
                    {
                        st.StatusNotice = L"Preview: partition formatting and deletion run only inside WinPE.";
                        st.StatusIsError = false;
                        InvalidateRect(st.Hwnd, nullptr, FALSE);
                    }
                    else
                    {
                        StartAsyncDiskWork(st, act == 2 ? L"Formatting partition..." : L"Deleting partition...", false, r.DiskNumber,
                            [r, act, mediaRoot = st.MediaRoot](std::wstring& outErr, std::wstring& okMsg)
                            {
                                bool ok = (act == 2)
                                    ? FormatPartition(mediaRoot, r.DiskNumber, r.PartitionNumber, outErr)
                                    : DeletePartition(mediaRoot, r.DiskNumber, r.PartitionNumber, outErr);
                                if (ok) okMsg = (act == 2) ? L"Partition formatted." : L"Partition deleted.";
                                return ok;
                            });
                    }
                }
                else if (act == 1 || act == 4)
                {
                    InstallTarget t;
                    t.WholeDiskCleanInstall = (act == 1);
                    t.DiskNumber = r.DiskNumber;
                    t.PartitionNumber = r.PartitionNumber;
                    StartRealOrPreviewInstall(st, t);
                }
                return;
            }
            if (ctl.Id == L"err_cmd")
            {
                LaunchCommandPrompt();
            }
        }

        LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
        {
            auto* st = reinterpret_cast<AppState*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
            switch (msg)
            {
            case WM_CREATE:
            {
                auto* cs = reinterpret_cast<CREATESTRUCTW*>(lp);
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
                return 0;
            }
            case WM_DISPLAYCHANGE:
            {
                if (st) SyncFullscreenToDisplay(*st);
                return 0;
            }
            case WM_SIZE:
            {
                if (st)
                {
                    int nw = LOWORD(lp);
                    int nh = HIWORD(lp);
                    if (nw > 0 && nh > 0)
                    {
                        RebuildScaledResources(*st, ComputeAdaptiveScale(nw, nh, st->PreviewMode, st->OsDpiScale));
                        InvalidateRect(hwnd, nullptr, FALSE);
                    }
                }
                return 0;
            }
            case WM_ERASEBKGND:
                return 1;
            case WM_PAINT:
            {
                PAINTSTRUCT ps;
                HDC hdc = BeginPaint(hwnd, &ps);
                RECT rc{};
                GetClientRect(hwnd, &rc);
                if (st && rc.right > 0 && rc.bottom > 0)
                {
                    RenderFrame(*st, hdc, rc.right, rc.bottom);
                }
                EndPaint(hwnd, &ps);
                return 0;
            }
            case WM_MOUSEMOVE:
            {
                if (!st) break;
                float x = static_cast<float>(static_cast<short>(LOWORD(lp)));
                float y = static_cast<float>(static_cast<short>(HIWORD(lp)));
                std::wstring hit;
                for (auto it = st->HitControls.rbegin(); it != st->HitControls.rend(); ++it)
                {
                    if (it->Enabled && it->Bounds.Contains(x, y)) { hit = it->Id; break; }
                }
                if (hit != st->HoveredId)
                {
                    st->HoveredId = hit;
                    SetCursor(LoadCursorW(nullptr, hit.empty() ? IDC_ARROW : IDC_HAND));
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                TRACKMOUSEEVENT tme{ sizeof(tme), TME_LEAVE, hwnd, 0 };
                TrackMouseEvent(&tme);
                return 0;
            }
            case WM_MOUSELEAVE:
            {
                if (st && !st->HoveredId.empty())
                {
                    st->HoveredId.clear();
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                return 0;
            }
            case WM_LBUTTONDOWN:
            {
                if (!st) break;
                float x = static_cast<float>(static_cast<short>(LOWORD(lp)));
                float y = static_cast<float>(static_cast<short>(HIWORD(lp)));
                std::wstring hit;
                for (auto it = st->HitControls.rbegin(); it != st->HitControls.rend(); ++it)
                {
                    if (it->Enabled && it->Bounds.Contains(x, y)) { hit = it->Id; break; }
                }
                if (!hit.empty())
                {
                    st->PressedId = hit;
                    SetCapture(hwnd);
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                else if (st->PreviewMode)
                {
                    SendMessageW(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                }
                return 0;
            }
            case WM_LBUTTONUP:
            {
                if (!st) break;
                if (GetCapture() == hwnd) ReleaseCapture();
                float x = static_cast<float>(static_cast<short>(LOWORD(lp)));
                float y = static_cast<float>(static_cast<short>(HIWORD(lp)));
                std::wstring pressed = st->PressedId;
                st->PressedId.clear();
                InvalidateRect(hwnd, nullptr, FALSE);

                if (!pressed.empty())
                {
                    for (auto it = st->HitControls.rbegin(); it != st->HitControls.rend(); ++it)
                    {
                        if (it->Enabled && it->Id == pressed && it->Bounds.Contains(x, y))
                        {
                            HandleClick(*st, *it);
                            break;
                        }
                    }
                }
                return 0;
            }
            case WM_MOUSEWHEEL:
            {
                if (!st) break;
                short delta = GET_WHEEL_DELTA_WPARAM(wp);
                float stepPx = (delta / 120.0f) * 38.0f * st->DpiScale;
                if (st->Step == ScreenStep::Edition)
                {
                    st->EditionScrollY = std::clamp(st->EditionScrollY - stepPx, 0.0f, st->EditionMaxScrollY);
                    InvalidateRect(hwnd, nullptr, FALSE);
                    return 0;
                }
                if (st->Step == ScreenStep::Drive)
                {
                    st->DriveScrollY = std::clamp(st->DriveScrollY - stepPx, 0.0f, st->DriveMaxScrollY);
                    InvalidateRect(hwnd, nullptr, FALSE);
                    return 0;
                }
                break;
            }
            case WM_CHAR:
            {
                if (!st || !st->ShowNewPartBar || st->BusyWorking) break;
                wchar_t ch = static_cast<wchar_t>(wp);
                if (ch == L'\r')
                {
                    HitControl createCtl{ L"new_create" };
                    HandleClick(*st, createCtl);
                    return 0;
                }
                if (ch == L'\b')
                {
                    if (!st->NewPartSizeInput.empty()) st->NewPartSizeInput.pop_back();
                    InvalidateRect(hwnd, nullptr, FALSE);
                    return 0;
                }
                if ((ch >= L'0' && ch <= L'9') || ch == L'.')
                {
                    if (ch == L'.' && st->NewPartSizeInput.find(L'.') != std::wstring::npos) return 0;
                    if (st->NewPartSizeInput.size() < 7) st->NewPartSizeInput.push_back(ch);
                    InvalidateRect(hwnd, nullptr, FALSE);
                    return 0;
                }
                break;
            }
            case WM_KEYDOWN:
            {
                if (!st) break;
                if (wp == VK_F10 && (GetKeyState(VK_SHIFT) & 0x8000))
                {
                    LaunchCommandPrompt();
                    return 0;
                }
                if (wp == VK_ESCAPE && st->PreviewMode)
                {
                    PostQuitMessage(0);
                    return 0;
                }
                if (wp == VK_UP || wp == VK_DOWN)
                {
                    int delta = (wp == VK_DOWN) ? 1 : -1;
                    if (st->Step == ScreenStep::Edition && !st->Editions.empty())
                    {
                        st->SelectedEditionIdx = std::clamp(st->SelectedEditionIdx + delta, 0, static_cast<int>(st->Editions.size()) - 1);
                        float rowStride = 60.0f * st->DpiScale;
                        float viewH = 266.0f * st->DpiScale;
                        float top = st->SelectedEditionIdx * rowStride;
                        if (top < st->EditionScrollY) st->EditionScrollY = top;
                        else if (top + rowStride > st->EditionScrollY + viewH) st->EditionScrollY = top + rowStride - viewH;
                        InvalidateRect(hwnd, nullptr, FALSE);
                    }
                    else if (st->Step == ScreenStep::Drive && !st->DriveRows.empty())
                    {
                        st->SelectedDriveRow = std::clamp(st->SelectedDriveRow + delta, 0, static_cast<int>(st->DriveRows.size()) - 1);
                        float s = st->DpiScale;
                        float rowTop = 8.0f * s;
                        float rowH = 48.0f * s;
                        for (int i = 0; i < st->SelectedDriveRow; ++i)
                        {
                            rowTop += (st->DriveRows[i].IsDiskHeader ? 50.0f : 48.0f) * s + 5.0f * s;
                        }
                        rowH = (st->DriveRows[st->SelectedDriveRow].IsDiskHeader ? 50.0f : 48.0f) * s;
                        float viewH = (st->ShowConfirmBar || st->ShowNewPartBar) ? 242.0f * s : 302.0f * s;
                        if (rowTop < st->DriveScrollY) st->DriveScrollY = std::max(0.0f, rowTop - 8.0f * s);
                        else if (rowTop + rowH > st->DriveScrollY + viewH - 8.0f * s)
                        {
                            st->DriveScrollY = std::min(st->DriveMaxScrollY, rowTop + rowH - viewH + 8.0f * s);
                        }
                        st->ShowConfirmBar = false;
                        st->ShowNewPartBar = false;
                        InvalidateRect(hwnd, nullptr, FALSE);
                    }
                    return 0;
                }
                if (wp == VK_RETURN && !st->ShowNewPartBar)
                {
                    if (st->Step == ScreenStep::Edition && !st->Editions.empty() && !st->BusyWorking)
                    {
                        GoToStep(*st, ScreenStep::Drive);
                        return 0;
                    }
                    else if (st->Step == ScreenStep::Done && !st->PreviewMode)
                    {
                        TriggerRebootNow(*st);
                        return 0;
                    }
                }
                break;
            }
            case WM_TIMER:
            {
                if (!st) break;
                if (wp == 1)
                {
                    DWORD now = GetTickCount();
                    double dt = (now - st->LastTick) / 240.0;
                    st->LastTick = now;
                    st->StepAnimT = std::min(1.0, st->StepAnimT + std::max(0.02, dt));
                    if (st->StepAnimT >= 1.0) KillTimer(hwnd, 1);
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                else if (wp == 2)
                {
                    bool needRepaint = false;
                    {
                        std::lock_guard<std::mutex> lk(st->ProgressMutex);
                        if (st->VisualPct < static_cast<float>(st->TargetPct))
                        {
                            st->VisualPct = std::min(static_cast<float>(st->TargetPct),
                                st->VisualPct + std::max(0.35f, (st->TargetPct - st->VisualPct) * 0.14f));
                            needRepaint = true;
                        }
                    }
                    if (st->Step == ScreenStep::Done && !st->PreviewMode)
                    {
                        int elapsed = static_cast<int>((GetTickCount() - st->RebootTickStart) / 1000);
                        int rem = std::max(0, 8 - elapsed);
                        if (rem != st->RebootCountdownSec)
                        {
                            st->RebootCountdownSec = rem;
                            needRepaint = true;
                            if (rem == 0)
                            {
                                TriggerRebootNow(*st);
                                return 0;
                            }
                        }
                    }
                    if (needRepaint) InvalidateRect(hwnd, nullptr, FALSE);
                }
                return 0;
            }
            case WM_APP + 10:
            {
                if (!st) break;
                if (wp == 1)
                {
                    st->RebootCountdownSec = 8;
                    st->RebootTriggered = false;
                    st->RebootTickStart = GetTickCount();
                    GoToStep(*st, ScreenStep::Done);
                }
                else
                {
                    KillTimer(hwnd, 2);
                    InvalidateRect(hwnd, nullptr, FALSE);
                }
                return 0;
            }
            case WM_APP + 11:
            {
                if (!st) break;
                std::lock_guard<std::mutex> lk(st->AsyncMutex);
                st->BusyWorking = false;
                st->StatusNotice = st->AsyncNotice;
                st->StatusIsError = !st->AsyncSuccess;
                if (st->AsyncReloadEditions)
                {
                    st->MediaRoot = st->AsyncMediaRoot;
                    st->ImagePath = st->AsyncImagePath;
                    st->Editions = st->AsyncEditions;
                    SelectDefaultEditionAndScroll(*st, st->AsyncPreferredIndex);
                }
                if (!st->AsyncAddedDriverInf.empty())
                {
                    std::wstring infAdded = st->AsyncAddedDriverInf;
                    st->AsyncAddedDriverInf.clear();
                    if (std::find(st->LoadedDriverInfs.begin(), st->LoadedDriverInfs.end(), infAdded) == st->LoadedDriverInfs.end())
                    {
                        st->LoadedDriverInfs.push_back(infAdded);
                    }
                }
                if (st->AsyncReloadDisks)
                {
                    st->Disks = st->AsyncDisks;
                }
                // Also after a media rescan: the disk to exclude may have changed.
                RebuildDriveRows(*st, st->AsyncSelectFirstPrimaryOnDisk ? st->AsyncTargetDisk : -1);
                if (!st->PreviewMode)
                {
                    TrySwitchToBestDisplayMode();
                    SyncFullscreenToDisplay(*st);
                }
                InvalidateRect(hwnd, nullptr, FALSE);
                return 0;
            }
            case WM_CLOSE:
            {
                if (st && !st->PreviewMode)
                {
                    bool installing = false;
                    {
                        std::lock_guard<std::mutex> lk(st->ProgressMutex);
                        installing = st->InstallRunning;
                    }
                    if (installing || st->BusyWorking)
                    {
                        return 0;
                    }
                }
                DestroyWindow(hwnd);
                return 0;
            }
            case WM_DESTROY:
                if (st)
                {
                    std::lock_guard<std::mutex> lk(st->HwndMutex);
                    st->Hwnd = nullptr;
                }
                PostQuitMessage(0);
                return 0;
            }
            return DefWindowProcW(hwnd, msg, wp, lp);
        }
    }

    int RunWinPEInstaller(HINSTANCE hInstance, bool previewMode, int initialStep)
    {
        SetProcessDPIAware();
        CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);

        ULONG_PTR gdiplusToken = 0;
        Gdiplus::GdiplusStartupInput gsi;
        Gdiplus::GdiplusStartup(&gdiplusToken, &gsi, nullptr);

        auto statePtr = std::make_shared<AppState>();
        statePtr->SelfWeak = statePtr;
        AppState& state = *statePtr;
        state.Instance = hInstance;
        state.PreviewMode = previewMode || !IsRunningInWinPE();

        if (!state.PreviewMode)
        {
            TrySwitchToBestDisplayMode();
        }

        HDC screenDc = GetDC(nullptr);
        int dpi = GetDeviceCaps(screenDc, LOGPIXELSX);
        ReleaseDC(nullptr, screenDc);
        state.OsDpiScale = std::max(1.0f, dpi / 96.0f);

        int sw = GetSystemMetrics(SM_CXSCREEN);
        int sh = GetSystemMetrics(SM_CYSCREEN);
        int wx = 0, wy = 0, ww = sw, wh = sh;
        if (state.PreviewMode)
        {
            ww = std::min(sw - 60, static_cast<int>(1120 * state.OsDpiScale));
            wh = std::min(sh - 60, static_cast<int>(700 * state.OsDpiScale));
            wx = (sw - ww) / 2;
            wy = (sh - wh) / 2;
        }
        RebuildScaledResources(state, ComputeAdaptiveScale(ww, wh, state.PreviewMode, state.OsDpiScale));

        if (state.PreviewMode)
        {
            RefreshStorageAndMediaSync(state);
        }
        else
        {
            state.BusyWorking = true;
            state.StatusNotice = L"Initializing devices and scanning installation media...";
            state.StatusIsError = false;
        }

        if (initialStep == 11)
        {
            state.Step = ScreenStep::Drive;
            if (state.DriveRows.size() > 3)
            {
                state.SelectedDriveRow = 3;
                OpenNewPartitionBarForRow(state, state.DriveRows[3]);
            }
        }
        else if (initialStep >= 0 && initialStep <= 3)
        {
            state.Step = static_cast<ScreenStep>(initialStep);
            if (state.Step == ScreenStep::Installing)
            {
                state.TargetPct = 62;
                state.VisualPct = 62.0f;
                state.StageText = L"Copying Windows files (62%)...";
            }
        }

        WNDCLASSEXW wc{ sizeof(wc) };
        wc.style = CS_HREDRAW | CS_VREDRAW;
        wc.lpfnWndProc = WndProc;
        wc.hInstance = hInstance;
        wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        wc.lpszClassName = L"ProjectZeroWinPEInstaller";
        RegisterClassExW(&wc);

        HWND createdHwnd = CreateWindowExW(
            WS_EX_APPWINDOW,
            wc.lpszClassName,
            L"Project Zero Windows 11 Installer",
            WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN,
            wx, wy, ww, wh,
            nullptr, nullptr, hInstance, statePtr.get());

        {
            std::lock_guard<std::mutex> lk(state.HwndMutex);
            state.Hwnd = createdHwnd;
        }

        ShowWindow(createdHwnd, SW_SHOW);
        UpdateWindow(createdHwnd);

        if (!state.PreviewMode)
        {
            std::thread([statePtr]()
            {
                RunProcessCapture(L"wpeinit.exe");
                std::wstring mRoot, imgPath, edErr, dErr;
                mRoot = FindInstallMediaRoot(imgPath);
                std::vector<WimEdition> eds;
                if (!imgPath.empty()) eds = QueryWimEditions(imgPath, edErr);
                else edErr = L"Insert USB media containing Windows installation files, then click Rescan media.";

                int pref = FindPreferredEditionIndex(mRoot);
                auto disks = QueryDisksAndPartitions(dErr);

                std::wstring notice;
                bool ok = edErr.empty() && !eds.empty() && dErr.empty();
                if (!edErr.empty()) notice = edErr;
                else if (!dErr.empty()) notice = dErr;
                else notice = L"Media ready (" + mRoot + L")";

                {
                    std::lock_guard<std::mutex> lk(statePtr->AsyncMutex);
                    statePtr->AsyncSuccess = ok;
                    statePtr->AsyncReloadEditions = true;
                    statePtr->AsyncReloadDisks = true;
                    statePtr->AsyncMediaRoot = mRoot;
                    statePtr->AsyncImagePath = imgPath;
                    statePtr->AsyncEditions = std::move(eds);
                    statePtr->AsyncPreferredIndex = pref;
                    statePtr->AsyncDisks = std::move(disks);
                    statePtr->AsyncNotice = notice;
                    statePtr->AsyncSelectFirstPrimaryOnDisk = false;
                }
                PostToWindow(statePtr, WM_APP + 11, 0, 0);
            }).detach();
        }

        MSG msg;
        while (GetMessageW(&msg, nullptr, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        HWND hwndToDestroy = nullptr;
        {
            std::lock_guard<std::mutex> lk(state.HwndMutex);
            hwndToDestroy = state.Hwnd;
            state.Hwnd = nullptr;
        }
        if (hwndToDestroy && IsWindow(hwndToDestroy))
        {
            DestroyWindow(hwndToDestroy);
        }
        state.ReleaseGdiResources();
        Gdiplus::GdiplusShutdown(gdiplusToken);
        CoUninitialize();
        return 0;
    }
}
