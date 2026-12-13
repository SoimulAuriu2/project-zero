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
#include <algorithm>
#include <cmath>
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
            int SubAction = 0; // 1=whole disk, 2=partition/unallocated
        };

        struct DriveRow
        {
            bool IsDiskHeader = false;
            int DiskIndex = -1;
            int PartitionIndex = -1;
            bool IsUnallocated = false;
            bool CanInstall = false;
            int DiskNumber = 0;
            int PartitionNumber = 0;
            std::wstring Title;
            std::wstring Subtitle;
            std::wstring RightMeta;
        };

        struct AppState
        {
            HINSTANCE Instance = nullptr;
            HWND Hwnd = nullptr;
            bool PreviewMode = false;
            float DpiScale = 1.0f;

            ScreenStep Step = ScreenStep::Edition;
            ScreenStep PrevStep = ScreenStep::Edition;
            double StepAnimT = 1.0; // 0..1
            int StepDirection = 1;  // +1 forward, -1 back
            DWORD LastTick = 0;

            std::wstring MediaRoot;
            std::wstring ImagePath;
            std::vector<WimEdition> Editions;
            int SelectedEditionIdx = 0;

            std::vector<DiskEntry> Disks;
            std::vector<DriveRow> DriveRows;
            int SelectedDriveRow = 0;
            float DriveScrollY = 0.0f;
            float DriveMaxScrollY = 0.0f;

            bool ShowConfirmBar = false;
            int ConfirmAction = 0; // 1=clean wipe install, 2=format part, 3=delete part
            std::wstring ConfirmText;
            std::wstring StatusNotice;
            bool StatusIsError = false;

            // Install progress
            std::mutex ProgressMutex;
            bool InstallRunning = false;
            bool InstallFinished = false;
            bool InstallFailed = false;
            int TargetPct = 0;
            float VisualPct = 0.0f;
            std::wstring StageText = L"Preparing disk partitions...";
            std::wstring InstallError;
            int RebootCountdownSec = 8;
            DWORD RebootTickStart = 0;

            // Pointer feedback
            std::wstring HoveredId;
            std::wstring PressedId;
            std::vector<HitControl> HitControls;

            // Artwork
            std::unique_ptr<Gdiplus::Bitmap> ArtGlobe;
            std::unique_ptr<Gdiplus::Bitmap> ArtDrive;
            std::unique_ptr<Gdiplus::Bitmap> ArtAccount;
        };

        std::wstring GetExeDir()
        {
            wchar_t path[MAX_PATH]{};
            GetModuleFileNameW(nullptr, path, MAX_PATH);
            std::wstring s(path);
            size_t pos = s.find_last_of(L"\\/");
            return pos == std::wstring::npos ? L"." : s.substr(0, pos);
        }

        std::unique_ptr<Gdiplus::Bitmap> LoadArtBitmap(const std::wstring& filename)
        {
            std::wstring exeDir = GetExeDir();
            std::wstring candidates[] = {
                exeDir + L"\\" + filename,
                exeDir + L"\\..\\..\\..\\Assets\\Setup\\" + filename,
                L"D:\\Project Zero\\Assets\\Setup\\" + filename,
                L"X:\\Windows\\System32\\ProjectZero\\" + filename
            };
            for (const auto& p : candidates)
            {
                if (GetFileAttributesW(p.c_str()) != INVALID_FILE_ATTRIBUTES)
                {
                    auto bmp = std::make_unique<Gdiplus::Bitmap>(p.c_str());
                    if (bmp->GetLastStatus() == Gdiplus::Ok) return bmp;
                }
            }
            return nullptr;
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

        void RebuildDriveRows(AppState& st)
        {
            st.DriveRows.clear();
            for (size_t di = 0; di < st.Disks.size(); ++di)
            {
                const auto& d = st.Disks[di];
                DriveRow header;
                header.IsDiskHeader = true;
                header.DiskIndex = static_cast<int>(di);
                header.DiskNumber = d.DiskNumber;
                header.CanInstall = d.SizeGb >= 16.0;
                header.Title = L"Disk " + std::to_wstring(d.DiskNumber) + L"  " + d.FriendlyName;
                header.Subtitle = d.IsGpt ? L"Clean installation formats entire disk (UEFI GPT)" : L"Clean installation formats entire disk (BIOS MBR)";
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
                    pr.CanInstall = p.CanInstall;
                    if (p.IsUnallocated)
                    {
                        pr.Title = L"Unallocated space";
                        pr.Subtitle = p.CanInstall ? L"Ready for a new partition or clean install" : L"Too small for Windows installation";
                    }
                    else
                    {
                        pr.Title = L"Partition " + std::to_wstring(p.PartitionNumber) + (p.Label.empty() ? L"" : L"  " + p.Label);
                        pr.Subtitle = p.Type + (p.FileSystem.empty() ? L"" : L"  " + p.FileSystem);
                    }
                    pr.RightMeta = p.SizeText;
                    st.DriveRows.push_back(pr);
                }
            }
            if (st.DriveRows.empty()) st.SelectedDriveRow = -1;
            else if (st.SelectedDriveRow < 0 || st.SelectedDriveRow >= static_cast<int>(st.DriveRows.size()))
            {
                // Prefer selecting unallocated virtual disk or Disk 1 in preview / first viable target
                st.SelectedDriveRow = st.DriveRows.size() > 3 ? 3 : 0;
            }
        }

        void RefreshStorageAndMedia(AppState& st)
        {
            if (st.PreviewMode)
            {
                st.MediaRoot = L"D:\\";
                st.ImagePath = L"D:\\sources\\install.wim";
                st.Editions = BuildPreviewEditions();
                st.Disks = BuildPreviewDisks();
            }
            else
            {
                st.MediaRoot = FindInstallMediaRoot(st.ImagePath);
                std::wstring err;
                if (!st.ImagePath.empty())
                {
                    st.Editions = QueryWimEditions(st.ImagePath, err);
                }
                else
                {
                    err = L"Insert USB media containing Windows installation files, then select Rescan.";
                }
                if (!err.empty()) { st.StatusNotice = err; st.StatusIsError = true; }
                else { st.StatusNotice.clear(); st.StatusIsError = false; }

                st.Disks = QueryDisksAndPartitions(err);
                if (!err.empty()) { st.StatusNotice = err; st.StatusIsError = true; }
            }

            // Default select Windows 11 Pro when present
            st.SelectedEditionIdx = 0;
            for (size_t i = 0; i < st.Editions.size(); ++i)
            {
                if (st.Editions[i].Name.find(L"Pro") != std::wstring::npos &&
                    st.Editions[i].Name.find(L"N") == std::wstring::npos)
                {
                    st.SelectedEditionIdx = static_cast<int>(i);
                    break;
                }
            }
            RebuildDriveRows(st);
        }

        void GoToStep(AppState& st, ScreenStep next)
        {
            if (st.Step == next) return;
            st.PrevStep = st.Step;
            st.StepDirection = static_cast<int>(next) >= static_cast<int>(st.Step) ? 1 : -1;
            st.Step = next;
            st.StepAnimT = 0.0;
            st.ShowConfirmBar = false;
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
            }

            GoToStep(st, ScreenStep::Installing);
            SetTimer(st.Hwnd, 2, 16, nullptr);

            int edIdx = (st.SelectedEditionIdx >= 0 && st.SelectedEditionIdx < static_cast<int>(st.Editions.size()))
                ? st.Editions[st.SelectedEditionIdx].Index : 1;
            std::wstring mediaRoot = st.MediaRoot;
            std::wstring imagePath = st.ImagePath;
            bool preview = st.PreviewMode;
            HWND hwnd = st.Hwnd;

            std::thread([&st, mediaRoot, imagePath, edIdx, target, preview, hwnd]()
            {
                std::wstring err;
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
                            std::lock_guard<std::mutex> lk(st.ProgressMutex);
                            st.TargetPct = pcts[i];
                            st.StageText = stages[i];
                        }
                        Sleep(420);
                    }
                    ok = true;
                }
                else
                {
                    ok = ExecuteInstallation(mediaRoot, imagePath, edIdx, target, [&](int pct, const std::wstring& msg)
                    {
                        std::lock_guard<std::mutex> lk(st.ProgressMutex);
                        st.TargetPct = pct;
                        st.StageText = msg;
                    }, err);
                }

                {
                    std::lock_guard<std::mutex> lk(st.ProgressMutex);
                    st.InstallRunning = false;
                    st.InstallFinished = ok;
                    st.InstallFailed = !ok;
                    if (ok) { st.TargetPct = 100; st.StageText = L"Installation complete."; }
                    else { st.InstallError = err; }
                }
                PostMessageW(hwnd, WM_APP + 10, ok ? 1 : 0, 0);
            }).detach();
        }

        void RenderFrame(AppState& st, HDC hdc, int winW, int winH)
        {
            st.HitControls.clear();
            float s = st.DpiScale;

            Gdiplus::Bitmap backBuf(winW, winH, PixelFormat32bppPARGB);
            Gdiplus::Graphics g(&backBuf);
            g.SetSmoothingMode(Gdiplus::SmoothingModeHighQuality);
            g.SetTextRenderingHint(Gdiplus::TextRenderingHintAntiAliasGridFit);
            g.SetInterpolationMode(Gdiplus::InterpolationModeHighQualityBicubic);

            // Outer daylight mist-lavender backdrop (#ECE8F6 -> #F5F3FB -> #E6E0F5)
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

            // Quiet preview close button in outer top-right corner
            if (st.PreviewMode)
            {
                Gdiplus::RectF closeRect(winW - 44.0f * s, 14.0f * s, 30.0f * s, 30.0f * s);
                bool hov = st.HoveredId == L"preview_close";
                if (hov)
                {
                    Gdiplus::SolidBrush hb(Gdiplus::Color(35, 91, 70, 217));
                    g.FillEllipse(&hb, closeRect);
                }
                Gdiplus::Pen xp(Gdiplus::Color(200, 92, 86, 112), 1.6f * s);
                float cx = closeRect.X + closeRect.Width / 2.0f;
                float cy = closeRect.Y + closeRect.Height / 2.0f;
                float r = 5.0f * s;
                g.DrawLine(&xp, cx - r, cy - r, cx + r, cy + r);
                g.DrawLine(&xp, cx + r, cy - r, cx - r, cy + r);
                st.HitControls.push_back({ L"preview_close", closeRect, true });
            }

            float cardW = std::min(960.0f * s, winW - 48.0f * s);
            float cardH = std::min(620.0f * s, winH - 48.0f * s);
            float cardX = (winW - cardW) * 0.5f;
            float cardY = (winH - cardH) * 0.5f;
            float cardR = 16.0f * s;

            // Diffused plum-tinted shadow (#241B4B)
            for (int layer = 4; layer >= 1; --layer)
            {
                float spread = layer * 5.0f * s;
                Gdiplus::GraphicsPath sp;
                AddRoundedRectPath(sp, cardX - spread * 0.35f, cardY + layer * 4.0f * s, cardW + spread * 0.7f, cardH + spread * 0.6f, cardR + spread * 0.25f);
                Gdiplus::SolidBrush sb(Gdiplus::Color(static_cast<BYTE>(6 * (5 - layer)), 36, 27, 75));
                g.FillPath(&sb, &sp);
            }

            // Ceramic White Architectural Card (#FFFFFF)
            Gdiplus::GraphicsPath cardPath;
            AddRoundedRectPath(cardPath, cardX, cardY, cardW, cardH, cardR);
            {
                Gdiplus::SolidBrush cb(Gdiplus::Color(255, 255, 255, 255));
                g.FillPath(&cb, &cardPath);
            }
            g.SetClip(&cardPath);

            // Asymmetric 42% / 58% column split
            float leftW = std::round(cardW * 0.42f);
            float rightX = cardX + leftW;
            float rightW = cardW - leftW;

            // Vertical hairline divider (#EFEBF7)
            {
                Gdiplus::Pen divPen(Gdiplus::Color(255, 239, 235, 247), 1.0f * s);
                g.DrawLine(&divPen, rightX, cardY, rightX, cardY + cardH);
            }

            // Typography setup — optical weight hierarchy (Semibold headings/selected, Regular body/tools)
            Gdiplus::FontFamily uiSemi(L"Segoe UI Semibold");
            Gdiplus::FontFamily uiFamily(L"Segoe UI");
            const Gdiplus::FontFamily& semiFamily = uiSemi.IsAvailable() ? uiSemi : uiFamily;

            Gdiplus::Font fontBrand(&semiFamily, 13.0f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontHeading(&semiFamily, 25.0f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontBody(&uiFamily, 13.5f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontLabel(&semiFamily, 12.5f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontRowTitle(&semiFamily, 13.0f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontRowTitleIdle(&uiFamily, 13.0f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontRowSub(&uiFamily, 12.0f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontBtnPrimary(&semiFamily, 13.0f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontBtnSecondary(&uiFamily, 12.5f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);
            Gdiplus::Font fontSmallLink(&uiFamily, 12.5f * s, Gdiplus::FontStyleRegular, Gdiplus::UnitPixel);

            Gdiplus::SolidBrush brInk(Gdiplus::Color(255, 23, 20, 34));
            Gdiplus::SolidBrush brSec(Gdiplus::Color(255, 92, 86, 112));
            Gdiplus::SolidBrush brMuted(Gdiplus::Color(255, 134, 127, 160));
            Gdiplus::SolidBrush brIris(Gdiplus::Color(255, 91, 70, 217));
            Gdiplus::SolidBrush brWhite(Gdiplus::Color(255, 255, 255, 255));
            Gdiplus::SolidBrush brErrText(Gdiplus::Color(255, 164, 38, 59));

            // Left column: subtle brand mark + studio 3D artwork (never scaled from 0)
            {
                float bx = cardX + 34.0f * s;
                float by = cardY + 30.0f * s;
                Gdiplus::Pen ringPen(Gdiplus::Color(255, 23, 20, 34), 2.0f * s);
                g.DrawEllipse(&ringPen, bx, by + 2.0f * s, 14.0f * s, 14.0f * s);
                Gdiplus::Pen slashPen(Gdiplus::Color(255, 91, 70, 217), 2.0f * s);
                g.DrawLine(&slashPen, bx + 3.0f * s, by + 13.0f * s, bx + 11.0f * s, by + 5.0f * s);
                g.DrawString(L"Project Zero", -1, &fontBrand, Gdiplus::PointF(bx + 22.0f * s, by - 1.0f * s), &brInk);

                Gdiplus::Bitmap* art = nullptr;
                if (st.Step == ScreenStep::Edition) art = st.ArtGlobe.get();
                else if (st.Step == ScreenStep::Drive || st.Step == ScreenStep::Installing) art = st.ArtDrive.get();
                else art = st.ArtAccount.get();

                if (art)
                {
                    double ease = EaseOutCubic(st.StepAnimT);
                    float artScale = static_cast<float>(0.96 + 0.04 * ease);
                    float artSize = 276.0f * s * artScale;
                    float ax = cardX + (leftW - artSize) * 0.5f;
                    float ay = cardY + (cardH - artSize) * 0.5f + 8.0f * s;
                    Gdiplus::ImageAttributes ia;
                    float cmArr[5][5] = {
                        {1,0,0,0,0},
                        {0,1,0,0,0},
                        {0,0,1,0,0},
                        {0,0,0,static_cast<float>(std::clamp(ease, 0.25, 1.0)),0},
                        {0,0,0,0,1}
                    };
                    Gdiplus::ColorMatrix cm;
                    memcpy(cm.m, cmArr, sizeof(cmArr));
                    ia.SetColorMatrix(&cm);
                    g.DrawImage(art, Gdiplus::RectF(ax, ay, artSize, artSize),
                        0.0f, 0.0f, static_cast<float>(art->GetWidth()), static_cast<float>(art->GetHeight()),
                        Gdiplus::UnitPixel, &ia);
                }
            }

            // Right column content with symmetric directional transition
            double ease = EaseOutCubic(st.StepAnimT);
            float slideOffset = static_cast<float>((1.0 - ease) * 24.0 * s * st.StepDirection);
            float padX = 42.0f * s;
            float padY = 40.0f * s;
            float cx = rightX + padX + slideOffset;
            float cw = rightW - padX * 2.0f;
            float cy = cardY + padY;
            float footerY = cardY + cardH - 68.0f * s;

            Gdiplus::RectF rightClip(rightX + 2.0f, cardY, rightW - 2.0f, cardH);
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
                if (danger)
                {
                    fill = prs ? Gdiplus::Color(255, 166, 36, 56) : (hov ? Gdiplus::Color(255, 184, 42, 66) : Gdiplus::Color(255, 198, 54, 75));
                    border = fill;
                    fg = Gdiplus::Color(255, 255, 255, 255);
                }
                else if (primary)
                {
                    if (!enabled) fill = Gdiplus::Color(255, 210, 205, 228);
                    else if (prs) fill = Gdiplus::Color(255, 65, 45, 184);
                    else if (hov) fill = Gdiplus::Color(255, 77, 56, 201);
                    else fill = Gdiplus::Color(255, 91, 70, 217);
                    border = fill;
                    fg = Gdiplus::Color(255, 255, 255, 255);
                }
                else
                {
                    fill = prs ? Gdiplus::Color(255, 235, 231, 246) : (hov ? Gdiplus::Color(255, 244, 241, 250) : Gdiplus::Color(255, 249, 248, 252));
                    border = Gdiplus::Color(255, 223, 217, 238);
                    fg = enabled ? Gdiplus::Color(255, 23, 20, 34) : Gdiplus::Color(255, 165, 159, 185);
                }
                Gdiplus::SolidBrush fb(fill);
                g.FillPath(&fb, &bp);
                if (!primary && !danger)
                {
                    Gdiplus::Pen bpPen(border, 1.0f * s);
                    g.DrawPath(&bpPen, &bp);
                }
                Gdiplus::StringFormat sf;
                sf.SetAlignment(Gdiplus::StringAlignmentCenter);
                sf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                Gdiplus::SolidBrush fgb(fg);
                g.DrawString(text.c_str(), -1, (primary || danger) ? &fontBtnPrimary : &fontBtnSecondary, rc, &sf, &fgb);
                st.HitControls.push_back({ id, Gdiplus::RectF(bx, by, bw, bh), enabled });
            };

            if (st.Step == ScreenStep::Edition)
            {
                g.DrawString(L"Install Windows 11", -1, &fontHeading, Gdiplus::PointF(cx, cy), &brInk);
                Gdiplus::RectF subRect(cx, cy + 40.0f * s, cw, 44.0f * s);
                g.DrawString(L"Select the edition to install from your boot media. Nothing on your drives is changed until the next step.",
                    -1, &fontBody, subRect, nullptr, &brSec);

                float ly = cy + 96.0f * s;
                g.DrawString(L"Edition", -1, &fontLabel, Gdiplus::PointF(cx, ly), &brInk);
                ly += 24.0f * s;

                float rowH = 56.0f * s;
                float gap = 8.0f * s;
                int visibleCount = std::min(4, static_cast<int>(st.Editions.size()));
                for (int i = 0; i < visibleCount; ++i)
                {
                    const auto& ed = st.Editions[i];
                    bool sel = (i == st.SelectedEditionIdx);
                    std::wstring id = L"ed_" + std::to_wstring(i);
                    bool hov = st.HoveredId == id;
                    Gdiplus::RectF rc(cx, ly + i * (rowH + gap), cw, rowH);
                    Gdiplus::GraphicsPath rp;
                    AddRoundedRectPath(rp, rc.X, rc.Y, rc.Width, rc.Height, 8.0f * s);

                    Gdiplus::Color fill = sel ? Gdiplus::Color(255, 242, 239, 251)
                        : (hov ? Gdiplus::Color(255, 245, 243, 250) : Gdiplus::Color(255, 250, 249, 253));
                    Gdiplus::Color brd = sel ? Gdiplus::Color(255, 91, 70, 217) : Gdiplus::Color(255, 231, 226, 243);
                    Gdiplus::SolidBrush rfb(fill);
                    g.FillPath(&rfb, &rp);
                    Gdiplus::Pen rbp(brd, sel ? 1.5f * s : 1.0f * s);
                    g.DrawPath(&rbp, &rp);

                        g.DrawString(ed.Name.c_str(), -1, sel ? &fontRowTitle : &fontRowTitleIdle, Gdiplus::PointF(rc.X + 16.0f * s, rc.Y + 10.0f * s), &brInk);
                    std::wstring sub = ed.Description.empty() ? L"Windows 11 x64" : ed.Description;
                    g.DrawString(sub.c_str(), -1, &fontRowSub, Gdiplus::PointF(rc.X + 16.0f * s, rc.Y + 31.0f * s), &brSec);

                    Gdiplus::StringFormat rf;
                    rf.SetAlignment(Gdiplus::StringAlignmentFar);
                    rf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                    g.DrawString(ed.SizeText.c_str(), -1, &fontRowSub,
                        Gdiplus::RectF(rc.X, rc.Y, rc.Width - 16.0f * s, rc.Height), &rf, &brSec);

                    st.HitControls.push_back({ id, rc, true, i });
                }

                float infoY = ly + std::max(1, visibleCount) * (rowH + gap) + 10.0f * s;
                if (!st.StatusNotice.empty())
                {
                    g.DrawString(st.StatusNotice.c_str(), -1, &fontRowSub, Gdiplus::RectF(cx, infoY, cw, 36.0f * s), nullptr, &brErrText);
                }
                else
                {
                    std::wstring mediaTxt = L"Media location: " + (st.MediaRoot.empty() ? L"Not found" : st.MediaRoot);
                    g.DrawString(mediaTxt.c_str(), -1, &fontRowSub, Gdiplus::PointF(cx, infoY), &brMuted);
                }
                drawBtn(L"rescan_media", L"Rescan media", cx, footerY - 46.0f * s, 118.0f * s, 32.0f * s, false, true);
            }
            else if (st.Step == ScreenStep::Drive)
            {
                g.DrawString(L"Choose where to install", -1, &fontHeading, Gdiplus::PointF(cx, cy), &brInk);
                g.DrawString(L"Select a whole disk for a clean setup, or pick an existing partition.",
                    -1, &fontBody, Gdiplus::PointF(cx, cy + 38.0f * s), &brSec);

                float listY = cy + 70.0f * s;
                float listH = st.ShowConfirmBar ? 250.0f * s : 302.0f * s;
                float listW = cw;

                // Scrollable Drive/Partition viewport
                Gdiplus::RectF viewRect(cx, listY, listW, listH);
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

                g.SetClip(Gdiplus::RectF(viewRect.X + 2.0f, viewRect.Y + 2.0f, viewRect.Width - 4.0f, viewRect.Height - 4.0f));
                float ry = viewRect.Y + innerPad - st.DriveScrollY;
                for (int i = 0; i < static_cast<int>(st.DriveRows.size()); ++i)
                {
                    const auto& row = st.DriveRows[i];
                    float rh = (row.IsDiskHeader ? 50.0f : 48.0f) * s;
                    float indent = row.IsDiskHeader ? 8.0f * s : 24.0f * s;
                    Gdiplus::RectF rc(viewRect.X + indent, ry, viewRect.Width - indent - 12.0f * s, rh);
                    if (rc.GetBottom() >= viewRect.Y && rc.Y <= viewRect.GetBottom())
                    {
                        bool sel = (i == st.SelectedDriveRow);
                        std::wstring id = L"drv_" + std::to_wstring(i);
                        bool hov = st.HoveredId == id;
                        Gdiplus::GraphicsPath rp;
                        AddRoundedRectPath(rp, rc.X, rc.Y, rc.Width, rc.Height, 8.0f * s);

                        Gdiplus::Color fill = sel ? Gdiplus::Color(255, 242, 239, 251)
                            : (hov ? Gdiplus::Color(255, 244, 241, 250) : Gdiplus::Color(255, 255, 255, 255));
                        Gdiplus::Color brd = sel ? Gdiplus::Color(255, 91, 70, 217) : Gdiplus::Color(255, 236, 232, 245);
                        Gdiplus::SolidBrush rfb(fill);
                        g.FillPath(&rfb, &rp);
                        Gdiplus::Pen rbp(brd, sel ? 1.5f * s : 1.0f * s);
                        g.DrawPath(&rbp, &rp);

                        g.DrawString(row.Title.c_str(), -1, (sel || row.IsDiskHeader) ? &fontRowTitle : &fontRowTitleIdle, Gdiplus::PointF(rc.X + 12.0f * s, rc.Y + 7.0f * s), &brInk);
                        g.DrawString(row.Subtitle.c_str(), -1, &fontRowSub, Gdiplus::PointF(rc.X + 12.0f * s, rc.Y + 26.0f * s), &brSec);

                        Gdiplus::StringFormat rf;
                        rf.SetAlignment(Gdiplus::StringAlignmentFar);
                        rf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                        g.DrawString(row.RightMeta.c_str(), -1, &fontRowSub,
                            Gdiplus::RectF(rc.X, rc.Y, rc.Width - 12.0f * s, rc.Height), &rf, &brSec);

                        Gdiplus::RectF hitRc = rc;
                        if (hitRc.Y < viewRect.Y) { hitRc.Height -= (viewRect.Y - hitRc.Y); hitRc.Y = viewRect.Y; }
                        if (hitRc.GetBottom() > viewRect.GetBottom()) { hitRc.Height = viewRect.GetBottom() - hitRc.Y; }
                        if (hitRc.Height > 4.0f) st.HitControls.push_back({ id, hitRc, true, i });
                    }
                    ry += rh + 5.0f * s;
                }
                g.SetClip(rightClip);

                // Subtle inline action bar under disk list
                float toolY = listY + listH + 10.0f * s;
                bool hasRow = st.SelectedDriveRow >= 0 && st.SelectedDriveRow < static_cast<int>(st.DriveRows.size());
                const DriveRow* selRow = hasRow ? &st.DriveRows[st.SelectedDriveRow] : nullptr;
                bool isPart = selRow && !selRow->IsDiskHeader && !selRow->IsUnallocated && selRow->PartitionNumber > 0;
                bool diskHasFree = selRow && selRow->IsDiskHeader && selRow->DiskIndex >= 0
                    && selRow->DiskIndex < static_cast<int>(st.Disks.size()) && st.Disks[selRow->DiskIndex].FreeGb >= 1.0;
                bool canNew = (selRow && selRow->IsUnallocated) || diskHasFree;

                drawBtn(L"act_format", L"Format", cx, toolY, 76.0f * s, 32.0f * s, false, isPart);
                drawBtn(L"act_delete", L"Delete", cx + 82.0f * s, toolY, 76.0f * s, 32.0f * s, false, isPart);
                drawBtn(L"act_new", L"New", cx + 164.0f * s, toolY, 64.0f * s, 32.0f * s, false, canNew);
                drawBtn(L"act_driver", L"Load driver", cx + cw - 178.0f * s, toolY, 96.0f * s, 32.0f * s, false, true);
                drawBtn(L"act_refresh", L"Refresh", cx + cw - 76.0f * s, toolY, 76.0f * s, 32.0f * s, false, true);

                if (st.ShowConfirmBar)
                {
                    float cby = toolY + 42.0f * s;
                    Gdiplus::RectF cbr(cx, cby, cw, 54.0f * s);
                    Gdiplus::GraphicsPath cbp;
                    AddRoundedRectPath(cbp, cbr.X, cbr.Y, cbr.Width, cbr.Height, 8.0f * s);
                    Gdiplus::SolidBrush cbfb(Gdiplus::Color(255, 253, 242, 244));
                    g.FillPath(&cbfb, &cbp);
                    Gdiplus::Pen cbpen(Gdiplus::Color(255, 245, 194, 202), 1.0f * s);
                    g.DrawPath(&cbpen, &cbp);

                    g.DrawString(st.ConfirmText.c_str(), -1, &fontRowSub,
                        Gdiplus::RectF(cbr.X + 12.0f * s, cbr.Y + 8.0f * s, cbr.Width - 180.0f * s, 38.0f * s), nullptr, &brErrText);
                    drawBtn(L"confirm_no", L"Cancel", cbr.GetRight() - 164.0f * s, cbr.Y + 11.0f * s, 74.0f * s, 32.0f * s, false, true);
                    drawBtn(L"confirm_yes", L"Confirm", cbr.GetRight() - 84.0f * s, cbr.Y + 11.0f * s, 74.0f * s, 32.0f * s, false, true, true);
                }
                else if (!st.StatusNotice.empty())
                {
                    g.DrawString(st.StatusNotice.c_str(), -1, &fontRowSub,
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

                g.DrawString(failed ? L"Installation stopped" : L"Installing Windows 11", -1, &fontHeading, Gdiplus::PointF(cx, cy), &brInk);

                if (failed)
                {
                    Gdiplus::RectF er(cx, cy + 52.0f * s, cw, 110.0f * s);
                    Gdiplus::GraphicsPath ep;
                    AddRoundedRectPath(ep, er.X, er.Y, er.Width, er.Height, 10.0f * s);
                    Gdiplus::SolidBrush efb(Gdiplus::Color(255, 253, 242, 244));
                    g.FillPath(&efb, &ep);
                    Gdiplus::Pen ebp(Gdiplus::Color(255, 245, 194, 202), 1.0f * s);
                    g.DrawPath(&ebp, &ep);
                    g.DrawString(err.c_str(), -1, &fontBody,
                        Gdiplus::RectF(er.X + 16.0f * s, er.Y + 16.0f * s, er.Width - 32.0f * s, er.Height - 32.0f * s), nullptr, &brErrText);

                    drawBtn(L"err_back", L"Back to drives", cx, cy + 184.0f * s, 130.0f * s, 36.0f * s, false, true);
                    drawBtn(L"err_cmd", L"Command Prompt", cx + 140.0f * s, cy + 184.0f * s, 146.0f * s, 36.0f * s, false, true);
                }
                else
                {
                    g.DrawString(stage.c_str(), -1, &fontBody, Gdiplus::PointF(cx, cy + 44.0f * s), &brSec);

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
                    g.DrawString(pctTxt, -1, &fontLabel, Gdiplus::PointF(cx, barY + 18.0f * s), &brIris);

                    g.DrawString(L"Keep your PC powered on. Once files are copied, your computer will restart into first-boot personalization.",
                        -1, &fontBody, Gdiplus::RectF(cx, barY + 56.0f * s, cw, 56.0f * s), nullptr, &brMuted);
                }
            }
            else if (st.Step == ScreenStep::Done)
            {
                g.DrawString(L"Windows installation complete", -1, &fontHeading, Gdiplus::PointF(cx, cy), &brInk);
                g.DrawString(L"Your boot files and Project Zero setup are ready. Remove any USB installation media before restarting if your firmware boots from USB automatically.",
                    -1, &fontBody, Gdiplus::RectF(cx, cy + 46.0f * s, cw, 72.0f * s), nullptr, &brSec);
            }

            // Bottom architectural navigation bar
            g.SetClip(&cardPath);
            float navBarTop = cardY + cardH - 76.0f * s;
            {
                Gdiplus::Pen hp(Gdiplus::Color(255, 239, 235, 247), 1.0f * s);
                g.DrawLine(&hp, rightX, navBarTop, rightX + rightW, navBarTop);
            }

            float navCtrlY = navBarTop + 19.0f * s;
            // Subtle progress indicator segments on left side of footer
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

            // Quiet Standard Setup link (only when not actively copying files)
            if (st.Step != ScreenStep::Installing && st.Step != ScreenStep::Done)
            {
                Gdiplus::RectF linkRc(rightX + 104.0f * s, navCtrlY + 4.0f * s, 118.0f * s, 30.0f * s);
                Gdiplus::StringFormat lf;
                lf.SetLineAlignment(Gdiplus::StringAlignmentCenter);
                bool hov = st.HoveredId == L"standard_setup";
                Gdiplus::SolidBrush lbr(hov ? Gdiplus::Color(255, 91, 70, 217) : Gdiplus::Color(255, 134, 127, 160));
                g.DrawString(L"Standard Setup", -1, &fontSmallLink, linkRc, &lf, &lbr);
                st.HitControls.push_back({ L"standard_setup", linkRc, true });
            }

            float btnRight = rightX + rightW - 42.0f * s;
            if (st.Step == ScreenStep::Edition)
            {
                bool canNext = !st.Editions.empty() && st.SelectedEditionIdx >= 0;
                drawBtn(L"nav_next", L"Next", btnRight - 104.0f * s, navCtrlY, 104.0f * s, 38.0f * s, true, canNext);
            }
            else if (st.Step == ScreenStep::Drive)
            {
                bool hasRow = st.SelectedDriveRow >= 0 && st.SelectedDriveRow < static_cast<int>(st.DriveRows.size());
                bool canInstall = hasRow && st.DriveRows[st.SelectedDriveRow].CanInstall;
                drawBtn(L"nav_back", L"Back", btnRight - 196.0f * s, navCtrlY, 84.0f * s, 38.0f * s, false, true);
                drawBtn(L"nav_install", L"Install", btnRight - 104.0f * s, navCtrlY, 104.0f * s, 38.0f * s, true, canInstall);
            }
            else if (st.Step == ScreenStep::Done)
            {
                wchar_t rbt[32]{};
                swprintf_s(rbt, L"Restart now (%ds)", std::max(0, st.RebootCountdownSec));
                drawBtn(L"nav_restart", rbt, btnRight - 156.0f * s, navCtrlY, 156.0f * s, 38.0f * s, true, true);
            }

            // Outer 1px plum-tinted hairline border (#DFD9EE)
            g.ResetClip();
            {
                Gdiplus::Pen cardBorderPen(Gdiplus::Color(255, 223, 217, 238), 1.0f * s);
                g.DrawPath(&cardBorderPen, &cardPath);
            }

            Gdiplus::Graphics screenG(hdc);
            screenG.DrawImage(&backBuf, 0, 0);
        }

        void HandleClick(AppState& st, const HitControl& ctl)
        {
            if (ctl.Id == L"preview_close")
            {
                PostQuitMessage(0);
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
                RefreshStorageAndMedia(st);
                InvalidateRect(st.Hwnd, nullptr, FALSE);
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
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"act_refresh")
            {
                st.ShowConfirmBar = false;
                if (st.PreviewMode)
                {
                    st.Disks = BuildPreviewDisks();
                    RebuildDriveRows(st);
                    st.StatusNotice = L"Storage list refreshed.";
                    st.StatusIsError = false;
                }
                else
                {
                    std::wstring err;
                    st.Disks = QueryDisksAndPartitions(err);
                    st.StatusNotice = err.empty() ? L"Storage devices refreshed." : err;
                    st.StatusIsError = !err.empty();
                    RebuildDriveRows(st);
                }
                InvalidateRect(st.Hwnd, nullptr, FALSE);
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
                    if (st.PreviewMode)
                    {
                        st.StatusNotice = L"Preview: selected driver " + std::wstring(fileBuf);
                        st.StatusIsError = false;
                    }
                    else
                    {
                        std::wstring outLog, err;
                        bool loaded = LoadDriverInf(fileBuf, outLog);
                        st.StatusNotice = loaded ? L"Driver loaded. Storage devices refreshed." : L"Driver could not be loaded cleanly.";
                        st.StatusIsError = !loaded;
                        st.Disks = QueryDisksAndPartitions(err);
                        RebuildDriveRows(st);
                    }
                    InvalidateRect(st.Hwnd, nullptr, FALSE);
                }
                return;
            }
            if (ctl.Id == L"act_new" && st.SelectedDriveRow >= 0 && st.SelectedDriveRow < static_cast<int>(st.DriveRows.size()))
            {
                const auto& r = st.DriveRows[st.SelectedDriveRow];
                if (st.PreviewMode)
                {
                    st.StatusNotice = L"Preview: partition creation is simulated on live boot only.";
                    st.StatusIsError = false;
                }
                else
                {
                    std::wstring err;
                    if (CreateNewPartition(r.DiskNumber, 0, err))
                    {
                        st.Disks = QueryDisksAndPartitions(err);
                        RebuildDriveRows(st);
                        st.StatusNotice = L"Partition created.";
                        st.StatusIsError = false;
                    }
                    else
                    {
                        st.StatusNotice = err;
                        st.StatusIsError = true;
                    }
                }
                InvalidateRect(st.Hwnd, nullptr, FALSE);
                return;
            }
            if (ctl.Id == L"act_format" || ctl.Id == L"act_delete" || ctl.Id == L"nav_install")
            {
                if (st.SelectedDriveRow < 0 || st.SelectedDriveRow >= static_cast<int>(st.DriveRows.size())) return;
                const auto& r = st.DriveRows[st.SelectedDriveRow];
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
                st.ShowConfirmBar = false;
                if (st.ConfirmAction == 2 || st.ConfirmAction == 3)
                {
                    if (st.PreviewMode)
                    {
                        st.StatusNotice = L"Preview: disk changes are disabled outside WinPE.";
                        st.StatusIsError = false;
                    }
                    else
                    {
                        std::wstring err;
                        bool ok = (st.ConfirmAction == 2)
                            ? FormatPartition(r.DiskNumber, r.PartitionNumber, err)
                            : DeletePartition(r.DiskNumber, r.PartitionNumber, err);
                        if (ok)
                        {
                            st.Disks = QueryDisksAndPartitions(err);
                            RebuildDriveRows(st);
                            st.StatusNotice = (st.ConfirmAction == 2) ? L"Partition formatted." : L"Partition deleted.";
                            st.StatusIsError = false;
                        }
                        else
                        {
                            st.StatusNotice = err;
                            st.StatusIsError = true;
                        }
                    }
                    InvalidateRect(st.Hwnd, nullptr, FALSE);
                }
                else if (st.ConfirmAction == 1 || st.ConfirmAction == 4)
                {
                    InstallTarget t;
                    t.WholeDiskCleanInstall = (st.ConfirmAction == 1);
                    t.DiskNumber = r.DiskNumber;
                    t.PartitionNumber = r.PartitionNumber;
                    StartRealOrPreviewInstall(st, t);
                }
                return;
            }
            if (ctl.Id == L"err_cmd")
            {
                LaunchCommandPrompt();
                return;
            }
            if (ctl.Id == L"nav_restart")
            {
                RebootNow();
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
                if (!st || st->Step != ScreenStep::Drive) break;
                short delta = GET_WHEEL_DELTA_WPARAM(wp);
                st->DriveScrollY = std::clamp(st->DriveScrollY - (delta / 120.0f) * 38.0f * st->DpiScale, 0.0f, st->DriveMaxScrollY);
                InvalidateRect(hwnd, nullptr, FALSE);
                return 0;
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
                // Keyboard Up/Down list navigation — zero animation per design rules
                if (wp == VK_UP || wp == VK_DOWN)
                {
                    int delta = (wp == VK_DOWN) ? 1 : -1;
                    if (st->Step == ScreenStep::Edition && !st->Editions.empty())
                    {
                        st->SelectedEditionIdx = std::clamp(st->SelectedEditionIdx + delta, 0, static_cast<int>(st->Editions.size()) - 1);
                        InvalidateRect(hwnd, nullptr, FALSE);
                    }
                    else if (st->Step == ScreenStep::Drive && !st->DriveRows.empty())
                    {
                        st->SelectedDriveRow = std::clamp(st->SelectedDriveRow + delta, 0, static_cast<int>(st->DriveRows.size()) - 1);
                        st->ShowConfirmBar = false;
                        InvalidateRect(hwnd, nullptr, FALSE);
                    }
                    return 0;
                }
                if (wp == VK_RETURN)
                {
                    if (st->Step == ScreenStep::Edition && !st->Editions.empty())
                    {
                        GoToStep(*st, ScreenStep::Drive);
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
                            if (rem == 0) RebootNow();
                        }
                    }
                    if (needRepaint) InvalidateRect(hwnd, nullptr, FALSE);
                }
                return 0;
            }
            case WM_APP + 10:
            {
                if (!st) break;
                bool ok = (wp == 1);
                if (ok)
                {
                    st->RebootCountdownSec = 8;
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
            case WM_DESTROY:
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

        AppState state;
        state.Instance = hInstance;
        state.PreviewMode = previewMode || !IsRunningInWinPE();

        HDC screenDc = GetDC(nullptr);
        int dpi = GetDeviceCaps(screenDc, LOGPIXELSX);
        ReleaseDC(nullptr, screenDc);
        state.DpiScale = std::max(1.0f, dpi / 96.0f);

        state.ArtGlobe = LoadArtBitmap(L"art-globe.png");
        state.ArtDrive = LoadArtBitmap(L"art-drive.png");
        state.ArtAccount = LoadArtBitmap(L"art-account.png");
        RefreshStorageAndMedia(state);

        if (initialStep >= 0 && initialStep <= 3)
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

        int sw = GetSystemMetrics(SM_CXSCREEN);
        int sh = GetSystemMetrics(SM_CYSCREEN);
        int wx = 0, wy = 0, ww = sw, wh = sh;
        if (state.PreviewMode)
        {
            ww = std::min(sw - 60, static_cast<int>(1120 * state.DpiScale));
            wh = std::min(sh - 60, static_cast<int>(700 * state.DpiScale));
            wx = (sw - ww) / 2;
            wy = (sh - wh) / 2;
        }

        state.Hwnd = CreateWindowExW(
            WS_EX_APPWINDOW,
            wc.lpszClassName,
            L"Project Zero Windows 11 Installer",
            WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN,
            wx, wy, ww, wh,
            nullptr, nullptr, hInstance, &state);

        ShowWindow(state.Hwnd, SW_SHOW);
        UpdateWindow(state.Hwnd);

        MSG msg;
        while (GetMessageW(&msg, nullptr, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        Gdiplus::GdiplusShutdown(gdiplusToken);
        CoUninitialize();
        return 0;
    }
}
