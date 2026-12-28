#include "WinPEBackend.h"
#include <algorithm>
#include <cstdio>
#include <cwctype>
#include <sstream>
#include <winioctl.h>

namespace pz::winpe
{
    namespace
    {
        std::wstring Trim(const std::wstring& s)
        {
            size_t a = 0;
            while (a < s.size() && iswspace(s[a])) ++a;
            size_t b = s.size();
            while (b > a && iswspace(s[b - 1])) --b;
            return s.substr(a, b - a);
        }

        std::wstring ToLower(std::wstring s)
        {
            for (auto& ch : s) ch = static_cast<wchar_t>(towlower(ch));
            return s;
        }

        bool IsMbrSystemPartitionCandidate(const PartitionEntry& p, int targetPartNum)
        {
            if (p.IsUnallocated || p.PartitionNumber <= 0 || p.PartitionNumber == targetPartNum) return false;
            if (ToLower(p.Type) != L"primary") return false;
            if (ToLower(p.Label).find(L"system") != std::wstring::npos) return true;
            return p.SizeGb > 0.03 && p.SizeGb <= 1.2;
        }

        std::wstring DecodeConsoleBytes(const std::string& raw)
        {
            if (raw.empty()) return {};
            UINT cp = GetOEMCP();
            int needed = MultiByteToWideChar(cp, 0, raw.data(), static_cast<int>(raw.size()), nullptr, 0);
            if (needed <= 0)
            {
                needed = MultiByteToWideChar(CP_ACP, 0, raw.data(), static_cast<int>(raw.size()), nullptr, 0);
                cp = CP_ACP;
            }
            if (needed <= 0) return {};
            std::wstring out(static_cast<size_t>(needed), L'\0');
            MultiByteToWideChar(cp, 0, raw.data(), static_cast<int>(raw.size()), out.data(), needed);
            return out;
        }

        void AppendLog(const std::wstring& msg)
        {
            const wchar_t* path = IsRunningInWinPE() ? L"X:\\ProjectZero-WinPE.log" : nullptr;
            if (!path) return;
            HANDLE h = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h == INVALID_HANDLE_VALUE) return;
            SYSTEMTIME st{};
            GetLocalTime(&st);
            wchar_t hdr[64]{};
            swprintf_s(hdr, L"[%02d:%02d:%02d] ", st.wHour, st.wMinute, st.wSecond);
            std::wstring line = std::wstring(hdr) + msg + L"\r\n";
            int utf8Len = WideCharToMultiByte(CP_UTF8, 0, line.data(), static_cast<int>(line.size()), nullptr, 0, nullptr, nullptr);
            if (utf8Len > 0)
            {
                std::string bytes(static_cast<size_t>(utf8Len), '\0');
                WideCharToMultiByte(CP_UTF8, 0, line.data(), static_cast<int>(line.size()), bytes.data(), utf8Len, nullptr, nullptr);
                DWORD written = 0;
                WriteFile(h, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr);
            }
            CloseHandle(h);
        }

        double ParseSizeToGb(const std::wstring& numStr, const std::wstring& unitStr)
        {
            double val = wcstod(numStr.c_str(), nullptr);
            std::wstring u = ToLower(unitStr);
            if (u == L"tb") return val * 1024.0;
            if (u == L"gb") return val;
            if (u == L"mb") return val / 1024.0;
            if (u == L"kb") return val / (1024.0 * 1024.0);
            if (u == L"b" || u == L"bytes") return val / (1024.0 * 1024.0 * 1024.0);
            return val;
        }

        std::wstring FormatGb(double gb)
        {
            wchar_t buf[64]{};
            if (gb >= 100.0) swprintf_s(buf, L"%.0f GB", gb);
            else if (gb >= 1.0) swprintf_s(buf, L"%.1f GB", gb);
            else swprintf_s(buf, L"%.0f MB", gb * 1024.0);
            return buf;
        }

        bool WriteTempScript(const std::wstring& content, std::wstring& outPath)
        {
            wchar_t tmpDir[MAX_PATH]{};
            GetTempPathW(MAX_PATH, tmpDir);
            wchar_t tmpFile[MAX_PATH]{};
            if (!GetTempFileNameW(tmpDir, L"pzd", 0, tmpFile)) return false;
            outPath = tmpFile;

            HANDLE h = CreateFileW(outPath.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h == INVALID_HANDLE_VALUE) return false;

            int len = WideCharToMultiByte(CP_OEMCP, 0, content.data(), static_cast<int>(content.size()), nullptr, 0, nullptr, nullptr);
            std::string ascii(static_cast<size_t>(std::max(1, len)), '\0');
            if (len > 0)
            {
                WideCharToMultiByte(CP_OEMCP, 0, content.data(), static_cast<int>(content.size()), ascii.data(), len, nullptr, nullptr);
            }
            DWORD written = 0;
            BOOL ok = WriteFile(h, ascii.data(), static_cast<DWORD>(len), &written, nullptr);
            CloseHandle(h);
            return ok != FALSE;
        }

        ProcessResult RunDiskpartScript(const std::wstring& script)
        {
            std::wstring path;
            if (!WriteTempScript(script, path))
            {
                return { 1, L"Failed to create temporary diskpart script." };
            }
            AppendLog(L"diskpart:\r\n" + script);
            auto res = RunProcessCapture(L"diskpart.exe /s \"" + path + L"\"");
            DeleteFileW(path.c_str());
            AppendLog(L"diskpart exit=" + std::to_wstring(res.ExitCode));
            return res;
        }

        wchar_t PickFreeDriveLetter(const wchar_t* preferred, wchar_t avoid = L'\0')
        {
            DWORD mask = GetLogicalDrives();
            for (const wchar_t* p = preferred; *p; ++p)
            {
                wchar_t c = static_cast<wchar_t>(towupper(*p));
                if (c == avoid) continue;
                int bit = c - L'A';
                if (bit >= 0 && bit < 26 && ((mask & (1u << bit)) == 0))
                {
                    return c;
                }
            }
            for (wchar_t c = L'Z'; c >= L'D'; --c)
            {
                if (c == avoid || c == L'X') continue;
                int bit = c - L'A';
                if ((mask & (1u << bit)) == 0) return c;
            }
            return L'W';
        }

        bool EnsureDirectoryTree(const std::wstring& dirPath)
        {
            if (dirPath.empty()) return false;
            DWORD attr = GetFileAttributesW(dirPath.c_str());
            if (attr != INVALID_FILE_ATTRIBUTES && (attr & FILE_ATTRIBUTE_DIRECTORY)) return true;

            size_t pos = dirPath.find_last_of(L"\\/");
            if (pos != std::wstring::npos && pos > 2)
            {
                EnsureDirectoryTree(dirPath.substr(0, pos));
            }
            return CreateDirectoryW(dirPath.c_str(), nullptr) != FALSE || GetLastError() == ERROR_ALREADY_EXISTS;
        }

        bool CopyTreeRecursive(const std::wstring& srcDir, const std::wstring& dstDir)
        {
            DWORD attr = GetFileAttributesW(srcDir.c_str());
            if (attr == INVALID_FILE_ATTRIBUTES || !(attr & FILE_ATTRIBUTE_DIRECTORY))
                return true; // optional folder not present

            if (!EnsureDirectoryTree(dstDir)) return false;

            WIN32_FIND_DATAW ffd{};
            HANDLE hFind = FindFirstFileW((srcDir + L"\\*").c_str(), &ffd);
            if (hFind == INVALID_HANDLE_VALUE) return true;

            bool ok = true;
            do
            {
                std::wstring name = ffd.cFileName;
                if (name == L"." || name == L"..") continue;
                std::wstring srcItem = srcDir + L"\\" + name;
                std::wstring dstItem = dstDir + L"\\" + name;

                if (ffd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
                {
                    if (!CopyTreeRecursive(srcItem, dstItem)) ok = false;
                }
                else
                {
                    SetFileAttributesW(dstItem.c_str(), FILE_ATTRIBUTE_NORMAL);
                    if (!CopyFileW(srcItem.c_str(), dstItem.c_str(), FALSE))
                    {
                        AppendLog(L"CopyFile failed: " + srcItem + L" -> " + dstItem + L" err=" + std::to_wstring(GetLastError()));
                        ok = false;
                    }
                }
            } while (FindNextFileW(hFind, &ffd));

            FindClose(hFind);
            return ok;
        }

        bool IsProtectedPackage(const std::wstring& pkgLower)
        {
            static const wchar_t* kProtected[] = {
                L"microsoft.windowsstore",
                L"microsoft.sechealthui",
                L"microsoft.storepurchaseapp",
                L"microsoft.desktopappinstaller",
                L"microsoft.vclibs",
                L"microsoft.ui.xaml",
                L"microsoft.net.native",
                L"microsoft.windowsterminal",
                L"microsoft.windowscalculator",
                L"microsoft.windowsnotepad",
                L"microsoft.paint",
                L"microsoft.screensketch",
                L"microsoft.gamingapp",
                L"microsoft.gamingservices",
                L"microsoft.xboxgamingoverlay",
                L"microsoft.xboxidentityprovider",
                L"microsoft.xbox.tcui"
            };
            for (const wchar_t* prefix : kProtected)
            {
                if (pkgLower.find(prefix) != std::wstring::npos) return true;
            }
            return false;
        }

        std::vector<std::wstring> ParseAppxPatternsFromJson(const std::wstring& jsonPath)
        {
            std::vector<std::wstring> patterns;
            HANDLE h = CreateFileW(jsonPath.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h == INVALID_HANDLE_VALUE) return patterns;
            DWORD sz = GetFileSize(h, nullptr);
            if (sz == INVALID_FILE_SIZE || sz == 0 || sz > 1048576) { CloseHandle(h); return patterns; }
            std::string raw(sz, '\0');
            DWORD rd = 0;
            ReadFile(h, raw.data(), sz, &rd, nullptr);
            CloseHandle(h);
            raw.resize(rd);

            size_t keyPos = raw.find("\"AppxPatterns\"");
            if (keyPos == std::string::npos) return patterns;
            size_t arrStart = raw.find('[', keyPos);
            size_t arrEnd = raw.find(']', arrStart);
            if (arrStart == std::string::npos || arrEnd == std::string::npos || arrEnd <= arrStart) return patterns;

            std::string body = raw.substr(arrStart + 1, arrEnd - arrStart - 1);
            size_t i = 0;
            while (i < body.size())
            {
                size_t q1 = body.find('"', i);
                if (q1 == std::string::npos) break;
                size_t q2 = body.find('"', q1 + 1);
                if (q2 == std::string::npos) break;
                std::string token = body.substr(q1 + 1, q2 - q1 - 1);
                i = q2 + 1;

                // Convert UTF-8 token and split on '|'
                int wlen = MultiByteToWideChar(CP_UTF8, 0, token.data(), static_cast<int>(token.size()), nullptr, 0);
                if (wlen <= 0) continue;
                std::wstring wtok(static_cast<size_t>(wlen), L'\0');
                MultiByteToWideChar(CP_UTF8, 0, token.data(), static_cast<int>(token.size()), wtok.data(), wlen);

                size_t start = 0;
                while (start <= wtok.size())
                {
                    size_t bar = wtok.find(L'|', start);
                    std::wstring part = Trim(bar == std::wstring::npos ? wtok.substr(start) : wtok.substr(start, bar - start));
                    if (!part.empty()) patterns.push_back(ToLower(part));
                    if (bar == std::wstring::npos) break;
                    start = bar + 1;
                }
            }
            return patterns;
        }

        bool MatchesPatternWildcard(const std::wstring& targetLower, const std::wstring& patLower)
        {
            if (patLower.empty()) return false;
            size_t ti = 0, pi = 0;
            size_t starIdx = std::wstring::npos, matchIdx = 0;
            while (ti < targetLower.size())
            {
                if (pi < patLower.size() && (patLower[pi] == L'?' || patLower[pi] == targetLower[ti]))
                {
                    ++ti;
                    ++pi;
                }
                else if (pi < patLower.size() && patLower[pi] == L'*')
                {
                    starIdx = pi++;
                    matchIdx = ti;
                }
                else if (starIdx != std::wstring::npos)
                {
                    pi = starIdx + 1;
                    ti = ++matchIdx;
                }
                else
                {
                    return false;
                }
            }
            while (pi < patLower.size() && patLower[pi] == L'*') ++pi;
            return pi == patLower.size();
        }

        void ReadInstallOptions(const std::wstring& mediaRoot, bool& useCompactOs, bool& disableReservedStorage)
        {
            useCompactOs = true;
            disableReservedStorage = true;
            std::wstring optsPath = mediaRoot + L"sources\\pz-install-opts.txt";
            HANDLE h = CreateFileW(optsPath.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h == INVALID_HANDLE_VALUE) return;
            DWORD sz = GetFileSize(h, nullptr);
            if (sz == INVALID_FILE_SIZE || sz == 0 || sz > 4096) { CloseHandle(h); return; }
            std::string raw(sz, '\0');
            DWORD rd = 0;
            ReadFile(h, raw.data(), sz, &rd, nullptr);
            CloseHandle(h);
            raw.resize(rd);
            if (raw.find("compact=0") != std::string::npos) useCompactOs = false;
            if (raw.find("reserved_off=0") != std::string::npos) disableReservedStorage = false;
        }

        void ApplyOfflineAppxCleanup(
            const std::wstring& mediaRoot,
            const std::wstring& winRoot,
            const std::function<void(int pct, const std::wstring& stage)>& onProgress)
        {
            std::wstring planPath = mediaRoot + L"sources\\$OEM$\\$$\\Setup\\ProjectZero\\setup-plan.json";
            auto patterns = ParseAppxPatternsFromJson(planPath);
            if (patterns.empty()) return;

            if (onProgress) onProgress(86, L"Checking optional preinstalled apps...");
            auto listRes = RunProcessCapture(L"dism.exe /English /Image:" + winRoot + L"\\ /Get-ProvisionedAppxPackages");
            if (listRes.ExitCode != 0)
            {
                AppendLog(L"Offline Get-ProvisionedAppxPackages skipped (exit " + std::to_wstring(listRes.ExitCode) + L").");
                return;
            }

            std::vector<std::wstring> toRemove;
            std::wstringstream ss(listRes.StdOut);
            std::wstring line;
            while (std::getline(ss, line))
            {
                std::wstring t = Trim(line);
                if (t.rfind(L"PackageName :", 0) != 0) continue;
                std::wstring pkg = Trim(t.substr(13));
                if (pkg.empty()) continue;
                std::wstring pkgLower = ToLower(pkg);
                if (IsProtectedPackage(pkgLower)) continue;

                for (const auto& pat : patterns)
                {
                    if (MatchesPatternWildcard(pkgLower, pat))
                    {
                        toRemove.push_back(pkg);
                        break;
                    }
                }
            }

            if (toRemove.empty()) return;
            AppendLog(L"Removing " + std::to_wstring(toRemove.size()) + L" provisioned AppX packages offline.");

            for (size_t i = 0; i < toRemove.size(); ++i)
            {
                int pct = 86 + static_cast<int>((5.0 * static_cast<double>(i + 1)) / static_cast<double>(toRemove.size()));
                if (onProgress) onProgress(pct, L"Removing optional preinstalled apps...");

                std::wstring cmd = L"dism.exe /English /Image:" + winRoot + L"\\ /Remove-ProvisionedAppxPackage /PackageName:" + toRemove[i];
                auto rmRes = RunProcessCapture(cmd);
                if (rmRes.ExitCode != 0)
                {
                    AppendLog(L"Remove-ProvisionedAppxPackage exit=" + std::to_wstring(rmRes.ExitCode) + L" pkg=" + toRemove[i]);
                }
            }
        }
    }

    bool IsRunningInWinPE()
    {
        return GetFileAttributesW(L"X:\\Windows\\System32\\wpeutil.exe") != INVALID_FILE_ATTRIBUTES;
    }

    bool IsUefiFirmware()
    {
        FIRMWARE_TYPE ft = FirmwareTypeUnknown;
        if (GetFirmwareType(&ft))
        {
            return ft == FirmwareTypeUefi;
        }
        return true;
    }

    ProcessResult RunProcessCapture(const std::wstring& cmdLine, const std::function<void(const std::wstring&)>& onLine)
    {
        SECURITY_ATTRIBUTES sa{ sizeof(SECURITY_ATTRIBUTES), nullptr, TRUE };
        HANDLE hRead = nullptr, hWrite = nullptr;
        if (!CreatePipe(&hRead, &hWrite, &sa, 0))
        {
            return { 1, L"CreatePipe failed." };
        }
        SetHandleInformation(hRead, HANDLE_FLAG_INHERIT, 0);

        STARTUPINFOW si{};
        si.cb = sizeof(si);
        si.dwFlags = STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW;
        si.wShowWindow = SW_HIDE;
        si.hStdOutput = hWrite;
        si.hStdError = hWrite;
        si.hStdInput = nullptr;

        PROCESS_INFORMATION pi{};
        std::wstring mutableCmd = cmdLine;
        BOOL started = CreateProcessW(
            nullptr,
            mutableCmd.data(),
            nullptr, nullptr, TRUE,
            CREATE_NO_WINDOW,
            nullptr, nullptr,
            &si, &pi);

        CloseHandle(hWrite);
        if (!started)
        {
            DWORD err = GetLastError();
            CloseHandle(hRead);
            return { err == 0 ? 1 : err, L"CreateProcessW failed for: " + cmdLine };
        }

        std::string allBytes;
        std::string lineAccum;
        char buf[1024];
        DWORD bytesRead = 0;
        while (ReadFile(hRead, buf, sizeof(buf), &bytesRead, nullptr) && bytesRead > 0)
        {
            allBytes.append(buf, bytesRead);
            if (onLine)
            {
                for (DWORD i = 0; i < bytesRead; ++i)
                {
                    char c = buf[i];
                    if (c == '\r' || c == '\n')
                    {
                        if (!lineAccum.empty())
                        {
                            onLine(DecodeConsoleBytes(lineAccum));
                            lineAccum.clear();
                        }
                    }
                    else
                    {
                        lineAccum.push_back(c);
                    }
                }
            }
        }
        if (onLine && !lineAccum.empty())
        {
            onLine(DecodeConsoleBytes(lineAccum));
        }

        WaitForSingleObject(pi.hProcess, INFINITE);
        DWORD exitCode = 1;
        GetExitCodeProcess(pi.hProcess, &exitCode);

        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        CloseHandle(hRead);

        return { exitCode, DecodeConsoleBytes(allBytes) };
    }

    std::wstring FindInstallMediaRoot(std::wstring& outImagePath)
    {
        outImagePath.clear();
        DWORD drives = GetLogicalDrives();
        auto checkDrive = [&](wchar_t letter) -> std::wstring
        {
            std::wstring root = std::wstring(1, letter) + L":\\";
            std::wstring wim = root + L"sources\\install.wim";
            if (GetFileAttributesW(wim.c_str()) != INVALID_FILE_ATTRIBUTES)
            {
                outImagePath = wim;
                return root;
            }
            std::wstring esd = root + L"sources\\install.esd";
            if (GetFileAttributesW(esd.c_str()) != INVALID_FILE_ATTRIBUTES)
            {
                outImagePath = esd;
                return root;
            }
            std::wstring swm = root + L"sources\\install.swm";
            if (GetFileAttributesW(swm.c_str()) != INVALID_FILE_ATTRIBUTES)
            {
                outImagePath = swm;
                return root;
            }
            return {};
        };

        // Check non-X drives first (USB, DVD, HDD media)
        for (int i = 2; i < 26; ++i)
        {
            if ((drives & (1u << i)) == 0) continue;
            wchar_t letter = static_cast<wchar_t>(L'A' + i);
            if (letter == L'X') continue;
            std::wstring root = checkDrive(letter);
            if (!root.empty()) return root;
        }
        return checkDrive(L'X');
    }

    int FindPhysicalDiskForPath(const std::wstring& path)
    {
        if (path.size() < 2 || path[1] != L':') return -2;
        std::wstring drive = path.substr(0, 2);
        UINT type = GetDriveTypeW((drive + L"\\").c_str());
        if (type == DRIVE_CDROM || type == DRIVE_RAMDISK || type == DRIVE_REMOTE) return -1;

        HANDLE h = CreateFileW((L"\\\\.\\" + drive).c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE)
        {
            STORAGE_DEVICE_NUMBER sdn{};
            DWORD bytes = 0;
            BOOL ok = DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, nullptr, 0, &sdn, sizeof(sdn), &bytes, nullptr);
            CloseHandle(h);
            if (ok && sdn.DeviceType == FILE_DEVICE_DISK && sdn.DeviceNumber != MAXDWORD) return static_cast<int>(sdn.DeviceNumber);
        }
        // X: is the WinPE RAM disk, which has no physical disk behind it.
        return towupper(path[0]) == L'X' ? -1 : -2;
    }

    static bool RefuseIfMediaDisk(const std::wstring& mediaPath, int diskNumber, std::wstring& outError)
    {
        int mediaDisk = FindPhysicalDiskForPath(mediaPath);
        if (mediaDisk == -2)
        {
            outError = L"Could not identify the disk that holds the installation media. Reconnect it, click Rescan media, and try again.";
            return true;
        }
        if (mediaDisk == diskNumber)
        {
            outError = L"Disk " + std::to_wstring(diskNumber) + L" holds the Windows installation media and cannot be erased. Choose another disk.";
            return true;
        }
        return false;
    }

    int FindPreferredEditionIndex(const std::wstring& mediaRoot)
    {
        if (mediaRoot.empty()) return 0;

        auto readFileAscii = [](const std::wstring& path) -> std::string
        {
            HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h == INVALID_HANDLE_VALUE) return {};
            DWORD sz = GetFileSize(h, nullptr);
            if (sz == INVALID_FILE_SIZE || sz > 262144) { CloseHandle(h); return {}; }
            std::string buf(sz, '\0');
            DWORD rd = 0;
            ReadFile(h, buf.data(), sz, &rd, nullptr);
            CloseHandle(h);
            buf.resize(rd);
            return buf;
        };

        std::string txt = readFileAscii(mediaRoot + L"sources\\pz-edition.txt");
        if (!txt.empty())
        {
            int idx = atoi(txt.c_str());
            if (idx > 0) return idx;
        }

        std::string json = readFileAscii(mediaRoot + L"sources\\$OEM$\\$$\\Setup\\ProjectZero\\setup-plan.json");
        if (!json.empty())
        {
            size_t pos = json.find("\"PreferredEditionIndex\"");
            if (pos != std::string::npos)
            {
                pos = json.find(':', pos);
                if (pos != std::string::npos)
                {
                    ++pos;
                    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t')) ++pos;
                    int idx = atoi(json.c_str() + pos);
                    if (idx > 0) return idx;
                }
            }
        }
        return 0;
    }

    std::vector<WimEdition> QueryWimEditions(const std::wstring& imagePath, std::wstring& outError)
    {
        outError.clear();
        std::vector<WimEdition> list;
        if (imagePath.empty())
        {
            outError = L"No Windows installation image (install.wim or install.esd) was found.";
            return list;
        }

        auto res = RunProcessCapture(L"dism.exe /English /Get-WimInfo /WimFile:\"" + imagePath + L"\"");
        if (res.ExitCode != 0)
        {
            outError = L"DISM could not inspect the installation image (exit " + std::to_wstring(res.ExitCode) + L").";
            return list;
        }

        WimEdition cur{};
        std::wstringstream ss(res.StdOut);
        std::wstring line;
        while (std::getline(ss, line))
        {
            line = Trim(line);
            if (line.rfind(L"Index :", 0) == 0)
            {
                if (cur.Index > 0 && !cur.Name.empty()) list.push_back(cur);
                cur = WimEdition{};
                cur.Index = _wtoi(Trim(line.substr(7)).c_str());
            }
            else if (line.rfind(L"Name :", 0) == 0)
            {
                cur.Name = Trim(line.substr(6));
            }
            else if (line.rfind(L"Description :", 0) == 0)
            {
                cur.Description = Trim(line.substr(13));
            }
            else if (line.rfind(L"Size :", 0) == 0)
            {
                std::wstring val = Trim(line.substr(6));
                std::wstring digits;
                for (wchar_t ch : val)
                {
                    if (iswdigit(ch)) digits.push_back(ch);
                }
                if (!digits.empty())
                {
                    unsigned long long bytes = _wcstoui64(digits.c_str(), nullptr, 10);
                    cur.SizeGb = static_cast<double>(bytes) / (1024.0 * 1024.0 * 1024.0);
                    cur.SizeText = FormatGb(cur.SizeGb);
                }
            }
        }
        if (cur.Index > 0 && !cur.Name.empty()) list.push_back(cur);

        if (list.empty())
        {
            outError = L"No editions were reported in the Windows image.";
        }
        return list;
    }

    std::vector<DiskEntry> QueryDisksAndPartitions(std::wstring& outError)
    {
        outError.clear();
        std::vector<DiskEntry> disks;

        auto listRes = RunDiskpartScript(L"rescan\r\nlist disk\r\n");
        if (listRes.ExitCode != 0)
        {
            outError = L"Failed to query storage devices via diskpart.";
            return disks;
        }

        std::vector<int> diskNums;
        size_t gptColPos = std::wstring::npos;
        std::wstringstream ss(listRes.StdOut);
        std::wstring line;
        while (std::getline(ss, line))
        {
            if (line.find(L"Disk ###") != std::wstring::npos && line.find(L"Gpt") != std::wstring::npos)
            {
                gptColPos = line.find(L"Gpt");
                continue;
            }
            std::wstring t = Trim(line);
            if (t.rfind(L"Disk ", 0) == 0 && t.size() > 5 && iswdigit(t[5]))
            {
                // Format: Disk 0    Online          238 GB      0 B        *
                // Or:     Disk 1    No Media          0 B       0 B
                std::wstringstream ls(t);
                std::wstring wordDisk, numStr, status, szNum, szUnit, frNum, frUnit;
                ls >> wordDisk >> numStr >> status;
                if (ToLower(status) == L"no")
                {
                    std::wstring mediaWord;
                    ls >> mediaWord;
                    status += L" " + mediaWord;
                }
                ls >> szNum >> szUnit >> frNum >> frUnit;
                int num = _wtoi(numStr.c_str());
                DiskEntry d;
                d.DiskNumber = num;
                d.IsOnline = ToLower(status).find(L"online") != std::wstring::npos;
                d.SizeGb = ParseSizeToGb(szNum, szUnit);
                d.FreeGb = ParseSizeToGb(frNum, frUnit);
                d.SizeText = FormatGb(d.SizeGb);
                d.FreeText = FormatGb(d.FreeGb);
                if (gptColPos != std::wstring::npos && line.size() > gptColPos)
                {
                    size_t colStart = gptColPos > 1 ? gptColPos - 1 : 0;
                    size_t colEnd = std::min(line.size(), gptColPos + 4);
                    d.IsGpt = line.substr(colStart, colEnd - colStart).find(L'*') != std::wstring::npos;
                }
                else
                {
                    std::wstring rest;
                    std::getline(ls, rest);
                    // Only count '*' if there is no trailing non-space text before Dyn column.
                    // Without a header offset, check whether line ends with '*' and isn't a sole Dyn '*' (rare).
                    d.IsGpt = (!rest.empty() && Trim(rest).find(L'*') != std::wstring::npos);
                }
                d.FriendlyName = L"Disk " + std::to_wstring(num);
                disks.push_back(d);
                // Empty card readers have no partitions to query and must not fail the shared detail script.
                if (ToLower(status) != L"no media") diskNums.push_back(num);
            }
        }

        if (diskNums.empty()) return disks;

        std::wstringstream batch;
        for (int n : diskNums)
        {
            batch << L"select disk " << n << L"\r\n";
            batch << L"detail disk\r\n";
            batch << L"list partition\r\n";
        }
        auto detRes = RunDiskpartScript(batch.str());
        size_t disksSeen = 0;
        if (detRes.ExitCode == 0)
        {
            std::wstringstream ds(detRes.StdOut);
            int activeDiskIdx = -1;
            bool nextNonEmptyIsFriendlyName = false;
            bool inPartitions = false;

            while (std::getline(ds, line))
            {
                std::wstring t = Trim(line);
                if (t.rfind(L"Disk ", 0) == 0 && t.find(L"is now the selected disk") != std::wstring::npos)
                {
                    int n = _wtoi(t.substr(5).c_str());
                    activeDiskIdx = -1;
                    for (size_t i = 0; i < disks.size(); ++i)
                    {
                        if (disks[i].DiskNumber == n) { activeDiskIdx = static_cast<int>(i); ++disksSeen; break; }
                    }
                    nextNonEmptyIsFriendlyName = true;
                    inPartitions = false;
                    continue;
                }
                if (activeDiskIdx < 0) continue;

                if (nextNonEmptyIsFriendlyName && !t.empty())
                {
                    if (t.find(L"DISKPART>") == std::wstring::npos && t.find(L"Disk ID:") == std::wstring::npos)
                    {
                        disks[activeDiskIdx].FriendlyName = t;
                        nextNonEmptyIsFriendlyName = false;
                    }
                    continue;
                }

                if (t.rfind(L"Type", 0) == 0 && t.find(L':') != std::wstring::npos)
                {
                    disks[activeDiskIdx].BusType = Trim(t.substr(t.find(L':') + 1));
                }

                if (t.rfind(L"Partition ", 0) == 0 && t.find(L"###") != std::wstring::npos)
                {
                    inPartitions = true;
                    continue;
                }

                if (inPartitions && t.rfind(L"Partition ", 0) == 0 && t.size() > 10 && iswdigit(t[10]))
                {
                    std::vector<std::wstring> toks;
                    std::wstringstream ps(t);
                    std::wstring tok;
                    while (ps >> tok) toks.push_back(tok);
                    if (toks.size() >= 7)
                    {
                        std::wstring numStr = toks[1];
                        std::wstring offUnit = toks[toks.size() - 1];
                        std::wstring offNum = toks[toks.size() - 2];
                        std::wstring szUnit = toks[toks.size() - 3];
                        std::wstring szNum = toks[toks.size() - 4];
                        std::wstring type;
                        for (size_t ti = 2; ti + 4 < toks.size(); ++ti)
                        {
                            if (!type.empty()) type += L" ";
                            type += toks[ti];
                        }
                        PartitionEntry pe;
                        pe.DiskNumber = disks[activeDiskIdx].DiskNumber;
                        pe.PartitionNumber = _wtoi(numStr.c_str());
                        pe.Type = type;
                        pe.SizeGb = ParseSizeToGb(szNum, szUnit);
                        pe.SizeText = FormatGb(pe.SizeGb);
                        pe.OffsetText = offNum + L" " + offUnit;
                        pe.CanInstall = (ToLower(type) == L"primary" && pe.SizeGb >= 16.0);
                        disks[activeDiskIdx].Partitions.push_back(pe);
                    }
                }
            }
        }
        if (detRes.ExitCode != 0 || disksSeen != diskNums.size())
        {
            // Unknown partitions must never look like an empty disk.
            outError = L"Could not read partition details for every disk. Click Refresh and try again.";
            return disks;
        }

        for (auto& d : disks)
        {
            if (d.FreeGb >= 0.5)
            {
                PartitionEntry freeSpace;
                freeSpace.DiskNumber = d.DiskNumber;
                freeSpace.PartitionNumber = 0;
                freeSpace.IsUnallocated = true;
                freeSpace.Type = L"Unallocated space";
                freeSpace.SizeGb = d.FreeGb;
                freeSpace.SizeText = FormatGb(d.FreeGb);
                freeSpace.CanInstall = (d.FreeGb >= 16.0);
                d.Partitions.push_back(freeSpace);
            }
        }

        return disks;
    }

    bool LoadDriverInf(const std::wstring& infPath, std::wstring& outLog)
    {
        auto res = RunProcessCapture(L"drvload.exe \"" + infPath + L"\"");
        outLog = res.StdOut;
        return res.ExitCode == 0;
    }

    bool FormatPartition(const std::wstring& mediaRoot, int diskNumber, int partNumber, std::wstring& outError)
    {
        if (!mediaRoot.empty() && RefuseIfMediaDisk(mediaRoot, diskNumber, outError)) return false;
        std::wstringstream ss;
        ss << L"select disk " << diskNumber << L"\r\n"
           << L"select partition " << partNumber << L"\r\n"
           << L"format quick fs=ntfs label=\"Windows\"\r\n";
        auto res = RunDiskpartScript(ss.str());
        if (res.ExitCode != 0)
        {
            outError = L"Could not format Partition " + std::to_wstring(partNumber) + L".";
            return false;
        }
        return true;
    }

    bool DeletePartition(const std::wstring& mediaRoot, int diskNumber, int partNumber, std::wstring& outError)
    {
        if (!mediaRoot.empty() && RefuseIfMediaDisk(mediaRoot, diskNumber, outError)) return false;
        std::wstringstream ss;
        ss << L"select disk " << diskNumber << L"\r\n"
           << L"select partition " << partNumber << L"\r\n"
           << L"delete partition override\r\n";
        auto res = RunDiskpartScript(ss.str());
        if (res.ExitCode != 0)
        {
            outError = L"Could not delete Partition " + std::to_wstring(partNumber) + L".";
            return false;
        }
        return true;
    }

    bool CreateNewPartition(int diskNumber, unsigned long long sizeMb, std::wstring& outError)
    {
        outError.clear();
        std::wstring qErr;
        auto disks = QueryDisksAndPartitions(qErr);
        if (!qErr.empty())
        {
            outError = qErr;
            return false;
        }
        bool uefi = IsUefiFirmware();
        bool diskFound = false;
        bool hasAnyPart = false;
        bool hasSysPart = false;
        bool targetIsGpt = true;
        double freeGb = 0.0;

        for (const auto& d : disks)
        {
            if (d.DiskNumber == diskNumber)
            {
                diskFound = true;
                freeGb = d.FreeGb;
                targetIsGpt = d.IsGpt;
                for (const auto& p : d.Partitions)
                {
                    if (!p.IsUnallocated)
                    {
                        hasAnyPart = true;
                        std::wstring tl = ToLower(p.Type);
                        if (tl == L"system" || (!uefi && IsMbrSystemPartitionCandidate(p, -1))) hasSysPart = true;
                    }
                }
                break;
            }
        }

        if (!diskFound)
        {
            outError = L"Disk " + std::to_wstring(diskNumber) + L" was not found. Click Refresh and try again.";
            return false;
        }

        if (uefi && hasAnyPart && !hasSysPart && !targetIsGpt)
        {
            outError = L"Disk " + std::to_wstring(diskNumber) + L" uses MBR partitioning, which cannot hold a UEFI EFI System partition. Select the whole disk for a clean GPT install or delete existing partitions first.";
            return false;
        }

        unsigned long long freeMb = static_cast<unsigned long long>(std::max(0.0, freeGb * 1024.0));
        unsigned long long overheadMb = uefi ? (hasSysPart ? 740ULL : 1024ULL) : (hasSysPart ? 64ULL : 150ULL);
        unsigned long long targetWinMb = sizeMb;
        if (targetWinMb > 0 && freeMb > overheadMb + 4096ULL && targetWinMb > freeMb - overheadMb)
        {
            targetWinMb = freeMb - overheadMb;
        }

        std::wstringstream ss;
        ss << L"select disk " << diskNumber << L"\r\n";

        if (uefi)
        {
            if (!hasAnyPart)
            {
                ss << L"clean\r\n"
                   << L"convert gpt\r\n"
                   << L"create partition efi size=260\r\n"
                   << L"format quick fs=fat32 label=\"System\"\r\n"
                   << L"create partition msr size=16\r\n";
            }
            else if (!hasSysPart)
            {
                ss << L"create partition efi size=260\r\n"
                   << L"format quick fs=fat32 label=\"System\"\r\n"
                   << L"create partition msr size=16\r\n";
            }

            bool willCreateRecovery = false;
            if (targetWinMb > 0)
            {
                ss << L"create partition primary size=" << targetWinMb << L"\r\n";
                unsigned long long usedMb = (hasSysPart ? 0ULL : 276ULL) + targetWinMb;
                willCreateRecovery = !hasSysPart && freeMb >= usedMb + 700ULL;
            }
            else
            {
                ss << L"create partition primary\r\n";
                if (!hasSysPart && freeMb > 20000ULL)
                {
                    ss << L"shrink minimum=700\r\n";
                    willCreateRecovery = true;
                }
            }
            ss << L"format quick fs=ntfs label=\"Windows\"\r\n";

            if (willCreateRecovery)
            {
                // Leave room or use up to 700 MB for Windows Recovery partition
                ss << L"create partition primary" << (targetWinMb > 0 ? L" size=700\r\n" : L"\r\n")
                   << L"format quick fs=ntfs label=\"Recovery\"\r\n"
                   << L"set id=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"\r\n"
                   << L"gpt attributes=0x8000000000000001\r\n";
            }
        }
        else
        {
            if (!hasAnyPart)
            {
                ss << L"clean\r\n"
                   << L"convert mbr\r\n";
            }
            if (!hasSysPart)
            {
                ss << L"create partition primary size=100\r\n"
                   << L"format quick fs=ntfs label=\"System\"\r\n"
                   << L"active\r\n";
            }
            if (targetWinMb > 0) ss << L"create partition primary size=" << targetWinMb << L"\r\n";
            else ss << L"create partition primary\r\n";
            ss << L"format quick fs=ntfs label=\"Windows\"\r\n";
        }

        auto res = RunDiskpartScript(ss.str());
        if (res.ExitCode != 0)
        {
            outError = L"Could not create partitions on Disk " + std::to_wstring(diskNumber) + L". Try a slightly smaller size or clean install on the disk.";
            return false;
        }
        return true;
    }

    bool ExecuteInstallation(
        const std::wstring& mediaRoot,
        const std::wstring& imagePath,
        int editionIndex,
        const InstallTarget& target,
        const std::function<void(int pct, const std::wstring& stage)>& onProgress,
        std::wstring& outError,
        std::wstring& outWarning,
        const std::vector<std::wstring>& extraDriverInfs)
    {
        outError.clear();
        outWarning.clear();
        if (RefuseIfMediaDisk(mediaRoot, target.DiskNumber, outError) || RefuseIfMediaDisk(imagePath, target.DiskNumber, outError)) return false;
        bool uefi = IsUefiFirmware();
        wchar_t winLetter = PickFreeDriveLetter(L"WTRQPN");
        wchar_t sysLetter = PickFreeDriveLetter(L"SYZVU", winLetter);
        std::wstring winRoot = std::wstring(1, winLetter) + L":";
        std::wstring sysRoot = std::wstring(1, sysLetter) + L":";

        if (onProgress) onProgress(4, L"Preparing disk partitions...");

        bool useWholeDiskClean = target.WholeDiskCleanInstall;
        int sysDiskNum = target.DiskNumber;
        int sysPartNum = 0;

        if (!useWholeDiskClean)
        {
            std::wstring qErr;
            auto currentDisks = QueryDisksAndPartitions(qErr);
            if (!qErr.empty())
            {
                outError = qErr;
                return false;
            }
            bool targetIsGpt = false;
            for (const auto& d : currentDisks)
            {
                if (d.DiskNumber == target.DiskNumber)
                {
                    targetIsGpt = d.IsGpt;
                    for (const auto& p : d.Partitions)
                    {
                        if (!p.IsUnallocated)
                        {
                            if (ToLower(p.Type) == L"system") { sysDiskNum = d.DiskNumber; sysPartNum = p.PartitionNumber; }
                            else if (!uefi && sysPartNum == 0 && IsMbrSystemPartitionCandidate(p, target.PartitionNumber))
                            {
                                sysDiskNum = d.DiskNumber;
                                sysPartNum = p.PartitionNumber;
                            }
                        }
                    }
                    break;
                }
            }
            // Cross-disk UEFI dual-boot support: reuse an existing EFI System partition on another GPT disk (when target disk is GPT)
            if (uefi && sysPartNum == 0 && targetIsGpt)
            {
                int mediaDisk = FindPhysicalDiskForPath(mediaRoot);
                for (const auto& d : currentDisks)
                {
                    if (d.DiskNumber == target.DiskNumber || d.DiskNumber == mediaDisk || !d.IsGpt) continue;
                    for (const auto& p : d.Partitions)
                    {
                        if (!p.IsUnallocated && ToLower(p.Type) == L"system")
                        {
                            sysDiskNum = d.DiskNumber;
                            sysPartNum = p.PartitionNumber;
                            AppendLog(L"Dual-boot: reusing EFI System partition on Disk " + std::to_wstring(sysDiskNum) + L" Part " + std::to_wstring(sysPartNum));
                            break;
                        }
                    }
                    if (sysPartNum > 0) break;
                }
            }
            if (uefi && sysPartNum == 0)
            {
                outError = !targetIsGpt
                    ? L"Disk " + std::to_wstring(target.DiskNumber) + L" uses MBR partitioning and cannot boot in UEFI mode. Select the whole disk for a clean GPT installation."
                    : L"No EFI System partition was found on Disk " + std::to_wstring(target.DiskNumber) + L". Select the whole disk for a clean installation.";
                return false;
            }
        }

        if (useWholeDiskClean)
        {
            std::wstringstream dp;
            dp << L"select disk " << target.DiskNumber << L"\r\n"
               << L"clean\r\n";
            if (uefi)
            {
                dp << L"convert gpt\r\n"
                   << L"create partition efi size=260\r\n"
                   << L"format quick fs=fat32 label=\"System\"\r\n"
                   << L"assign letter=" << sysLetter << L"\r\n"
                   << L"create partition msr size=16\r\n"
                   << L"create partition primary\r\n"
                   << L"shrink minimum=700\r\n"
                   << L"format quick fs=ntfs label=\"Windows\"\r\n"
                   << L"assign letter=" << winLetter << L"\r\n"
                   << L"create partition primary\r\n"
                   << L"format quick fs=ntfs label=\"Recovery\"\r\n"
                   << L"set id=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"\r\n"
                   << L"gpt attributes=0x8000000000000001\r\n";
            }
            else
            {
                dp << L"convert mbr\r\n"
                   << L"create partition primary size=100\r\n"
                   << L"format quick fs=ntfs label=\"System\"\r\n"
                   << L"active\r\n"
                   << L"assign letter=" << sysLetter << L"\r\n"
                   << L"create partition primary\r\n"
                   << L"format quick fs=ntfs label=\"Windows\"\r\n"
                   << L"assign letter=" << winLetter << L"\r\n";
            }

            auto dpRes = RunDiskpartScript(dp.str());
            if (dpRes.ExitCode != 0)
            {
                outError = L"Disk partitioning failed on Disk " + std::to_wstring(target.DiskNumber) + L". Check that the drive is online and not write-protected.";
                return false;
            }
        }
        else
        {
            std::wstringstream dp;
            if (sysPartNum > 0)
            {
                dp << L"select disk " << sysDiskNum << L"\r\n"
                   << L"select partition " << sysPartNum << L"\r\n";
                if (!uefi) dp << L"active\r\n";
                dp << L"assign letter=" << sysLetter << L"\r\n";
            }
            dp << L"select disk " << target.DiskNumber << L"\r\n"
               << L"select partition " << target.PartitionNumber << L"\r\n"
               << L"format quick fs=ntfs label=\"Windows\"\r\n";
            if (!uefi && sysPartNum == 0)
            {
                dp << L"active\r\n";
                sysRoot = winRoot;
            }
            dp << L"assign letter=" << winLetter << L"\r\n";

            auto dpRes = RunDiskpartScript(dp.str());
            if (dpRes.ExitCode != 0)
            {
                outError = L"Could not prepare Partition " + std::to_wstring(target.PartitionNumber) + L" on Disk " + std::to_wstring(target.DiskNumber) + L".";
                return false;
            }
        }

        if (onProgress) onProgress(10, L"Installing Windows files...");

        bool useCompactOs = true;
        bool disableReservedStorage = true;
        ReadInstallOptions(mediaRoot, useCompactOs, disableReservedStorage);
        AppendLog(std::wstring(L"Install options: compact=") + (useCompactOs ? L"1" : L"0") + L" reserved_off=" + (disableReservedStorage ? L"1" : L"0"));

        std::wstring imgLower = ToLower(imagePath);
        std::wstring swmArg;
        if (imgLower.size() >= 4 && imgLower.substr(imgLower.size() - 4) == L".swm")
        {
            swmArg = L" /SWMFile:\"" + mediaRoot + L"sources\\install*.swm\"";
        }
        std::wstring dismCmd = L"dism.exe /English /Apply-Image /ImageFile:\"" + imagePath +
            L"\"" + swmArg + L" /Index:" + std::to_wstring(editionIndex) + L" /ApplyDir:" + winRoot + L"\\" +
            (useCompactOs ? L" /Compact" : L"");
        AppendLog(L"Running: " + dismCmd);

        int lastDismPct = 0;
        auto dismRes = RunProcessCapture(dismCmd, [&](const std::wstring& line)
        {
            size_t pctPos = line.find(L'%');
            if (pctPos != std::wstring::npos && pctPos > 0)
            {
                size_t start = pctPos;
                while (start > 0 && (iswdigit(line[start - 1]) || line[start - 1] == L'.')) --start;
                if (start < pctPos)
                {
                    double val = wcstod(line.substr(start, pctPos - start).c_str(), nullptr);
                    int p = static_cast<int>(10.0 + (val * 0.76));
                    if (p > lastDismPct && p <= 86)
                    {
                        lastDismPct = p;
                        wchar_t msg[128]{};
                        swprintf_s(msg, L"Copying Windows files (%d%%)...", static_cast<int>(val));
                        if (onProgress) onProgress(p, msg);
                    }
                }
            }
        });

        if (dismRes.ExitCode != 0)
        {
            AppendLog(L"DISM Apply-Image failed: " + dismRes.StdOut);
            outError = L"Applying Windows image failed (DISM exit " + std::to_wstring(dismRes.ExitCode) + L"). Verify installation media integrity.";
            return false;
        }

        ApplyOfflineAppxCleanup(mediaRoot, winRoot, onProgress);

        if (disableReservedStorage)
        {
            AppendLog(L"Reserved Storage disable queued for Windows specialize & online DISM (/Online /Set-ReservedStorageState /State:Disabled).");
        }
        else
        {
            AppendLog(L"Reserved Storage disable skipped by user configuration.");
        }

        if (onProgress) onProgress(92, L"Transferring Project Zero setup and drivers...");
        if (!CopyTreeRecursive(mediaRoot + L"sources\\$OEM$\\$$", winRoot + L"\\Windows") ||
            !CopyTreeRecursive(mediaRoot + L"sources\\$OEM$\\$1", winRoot))
        {
            outError = L"Failed to copy Project Zero setup files to the target Windows volume. Check X:\\ProjectZero-WinPE.log for details.";
            return false;
        }

        std::wstring stagedDriversDir = winRoot + L"\\Windows\\Setup\\ProjectZero\\Drivers";
        DWORD drvAttrs = GetFileAttributesW(stagedDriversDir.c_str());
        if (drvAttrs != INVALID_FILE_ATTRIBUTES && (drvAttrs & FILE_ATTRIBUTE_DIRECTORY) != 0)
        {
            if (onProgress) onProgress(93, L"Injecting hardware drivers...");
            std::wstring addDrvCmd = L"dism.exe /English /Image:" + winRoot + L"\\ /Add-Driver /Driver:\"" + stagedDriversDir + L"\" /Recurse";
            AppendLog(L"Running: " + addDrvCmd);
            auto drvRes = RunProcessCapture(addDrvCmd);
            AppendLog(L"DISM /Add-Driver exit=" + std::to_wstring(drvRes.ExitCode));
            if (drvRes.ExitCode != 0 && drvRes.ExitCode != ERROR_SUCCESS_REBOOT_REQUIRED)
            {
                outWarning = L"Some hardware drivers could not be added (DISM exit " + std::to_wstring(drvRes.ExitCode) + L"). You may need to install them after signing in.";
            }
        }

        if (!extraDriverInfs.empty())
        {
            if (onProgress) onProgress(93, L"Injecting loaded storage drivers...");
            for (const auto& inf : extraDriverInfs)
            {
                if (inf.empty()) continue;
                if (GetFileAttributesW(inf.c_str()) == INVALID_FILE_ATTRIBUTES)
                {
                    AppendLog(L"Loaded driver INF is missing: " + inf);
                    outError = L"The storage driver you loaded is no longer available: " + inf + L". Windows may not start without it.";
                    return false;
                }
                std::wstring addExtraCmd = L"dism.exe /English /Image:" + winRoot + L"\\ /Add-Driver /Driver:\"" + inf + L"\"";
                AppendLog(L"Running: " + addExtraCmd);
                auto exRes = RunProcessCapture(addExtraCmd);
                AppendLog(L"DISM /Add-Driver (extra) exit=" + std::to_wstring(exRes.ExitCode) + L" inf=" + inf);
                if (exRes.ExitCode != 0 && exRes.ExitCode != ERROR_SUCCESS_REBOOT_REQUIRED)
                {
                    outError = L"The storage driver you loaded could not be added to Windows (DISM exit " + std::to_wstring(exRes.ExitCode) + L"): " + inf + L". Windows may not start without it.";
                    return false;
                }
            }
        }

        std::wstring unattendSrc = mediaRoot + L"autounattend.xml";
        if (GetFileAttributesW(unattendSrc.c_str()) != INVALID_FILE_ATTRIBUTES)
        {
            EnsureDirectoryTree(winRoot + L"\\Windows\\Panther");
            std::wstring unattendDst = winRoot + L"\\Windows\\Panther\\Unattend.xml";
            SetFileAttributesW(unattendDst.c_str(), FILE_ATTRIBUTE_NORMAL);
            if (!CopyFileW(unattendSrc.c_str(), unattendDst.c_str(), FALSE))
            {
                AppendLog(L"CopyFile Unattend.xml failed err=" + std::to_wstring(GetLastError()));
                outError = L"Failed to copy Unattend.xml to the target Windows volume.";
                return false;
            }
        }

        if (onProgress) onProgress(94, L"Configuring boot loader...");
        if (!uefi && GetFileAttributesW((sysRoot + L"\\").c_str()) == INVALID_FILE_ATTRIBUTES)
        {
            sysRoot = winRoot;
        }
        std::wstring bcdArgs = winRoot + L"\\Windows /s " + sysRoot + (uefi ? L" /f UEFI" : L" /f BIOS");
        std::wstring bcdCmd = winRoot + L"\\Windows\\System32\\bcdboot.exe " + bcdArgs;
        AppendLog(L"Running: " + bcdCmd);
        auto bcdRes = RunProcessCapture(bcdCmd);
        if (bcdRes.ExitCode != 0 && GetFileAttributesW(L"X:\\Windows\\System32\\bcdboot.exe") != INVALID_FILE_ATTRIBUTES)
        {
            AppendLog(L"Target bcdboot failed (exit " + std::to_wstring(bcdRes.ExitCode) + L"): " + bcdRes.StdOut);
            std::wstring fallbackCmd = L"X:\\Windows\\System32\\bcdboot.exe " + bcdArgs;
            AppendLog(L"Retrying with WinPE bcdboot: " + fallbackCmd);
            bcdRes = RunProcessCapture(fallbackCmd);
        }
        if (bcdRes.ExitCode != 0)
        {
            AppendLog(L"bcdboot failed: " + bcdRes.StdOut);
            std::wstring detail = Trim(bcdRes.StdOut);
            size_t nl = detail.find_first_of(L"\r\n");
            if (nl != std::wstring::npos) detail = detail.substr(0, nl);
            if (detail.size() > 96) detail = detail.substr(0, 96) + L"...";
            outError = L"Boot configuration failed (bcdboot exit " + std::to_wstring(bcdRes.ExitCode) + L")" +
                (detail.empty() ? L"." : (L": " + detail));
            return false;
        }

        // Persist installer log onto the installed Windows volume
        if (GetFileAttributesW(L"X:\\ProjectZero-WinPE.log") != INVALID_FILE_ATTRIBUTES)
        {
            EnsureDirectoryTree(winRoot + L"\\Windows\\Panther");
            CopyFileW(L"X:\\ProjectZero-WinPE.log", (winRoot + L"\\Windows\\Panther\\ProjectZero-WinPE.log").c_str(), FALSE);
        }

        if (onProgress) onProgress(100, L"Installation complete.");
        return true;
    }

    void LaunchCommandPrompt()
    {
        STARTUPINFOW si{ sizeof(si) };
        PROCESS_INFORMATION pi{};
        std::wstring cmd = L"cmd.exe";
        if (CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi))
        {
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
    }

    bool LaunchStandardWindowsSetup()
    {
        if (GetFileAttributesW(L"X:\\sources\\setup.exe") == INVALID_FILE_ATTRIBUTES)
            return false;
        STARTUPINFOW si{ sizeof(si) };
        PROCESS_INFORMATION pi{};
        std::wstring cmd = L"X:\\sources\\setup.exe";
        if (CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi))
        {
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return true;
        }
        return false;
    }

    void RebootNow()
    {
        if (IsRunningInWinPE())
        {
            STARTUPINFOW si{ sizeof(si) };
            si.dwFlags = STARTF_USESHOWWINDOW;
            si.wShowWindow = SW_HIDE;
            PROCESS_INFORMATION pi{};
            std::wstring cmd = L"wpeutil.exe reboot";
            if (CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi))
            {
                CloseHandle(pi.hThread);
                WaitForSingleObject(pi.hProcess, 8000);
                CloseHandle(pi.hProcess);
            }

            HANDLE hToken = nullptr;
            if (OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &hToken))
            {
                TOKEN_PRIVILEGES tp{};
                tp.PrivilegeCount = 1;
                if (LookupPrivilegeValueW(nullptr, SE_SHUTDOWN_NAME, &tp.Privileges[0].Luid))
                {
                    tp.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
                    AdjustTokenPrivileges(hToken, FALSE, &tp, 0, nullptr, nullptr);
                }
                CloseHandle(hToken);
            }
            ExitWindowsEx(EWX_REBOOT | EWX_FORCE, SHTDN_REASON_MAJOR_OPERATINGSYSTEM | SHTDN_REASON_MINOR_INSTALLATION);
            Sleep(1500);
        }
        PostQuitMessage(0);
    }

    std::vector<WimEdition> BuildPreviewEditions()
    {
        return {
            { 6, L"Windows 11 Pro", L"Project Zero target edition", L"24.9 GB", 24.9 },
            { 1, L"Windows 11 Home", L"Standard consumer edition", L"24.5 GB", 24.5 },
            { 4, L"Windows 11 Education", L"Academic edition", L"24.9 GB", 24.9 }
        };
    }

    std::vector<DiskEntry> BuildPreviewDisks()
    {
        DiskEntry d0;
        d0.DiskNumber = 0;
        d0.FriendlyName = L"NVMe Samsung 990 PRO 1TB";
        d0.BusType = L"NVMe";
        d0.SizeGb = 931.5;
        d0.FreeGb = 0.0;
        d0.SizeText = L"932 GB";
        d0.FreeText = L"0 MB";
        d0.IsGpt = true;
        d0.Partitions = {
            { 0, 1, L"System", L"260 MB", 0.25, L"1024 KB", L"S:", L"FAT32", L"EFI System", false, false },
            { 0, 2, L"Primary", L"931 GB", 931.2, L"277 MB", L"C:", L"NTFS", L"Host Windows", false, true }
        };

        DiskEntry d1;
        d1.DiskNumber = 1;
        d1.FriendlyName = L"VirtualBox Fixed VDI";
        d1.BusType = L"SATA";
        d1.SizeGb = 30.0;
        d1.FreeGb = 30.0;
        d1.SizeText = L"30.0 GB";
        d1.FreeText = L"30.0 GB";
        d1.IsGpt = true;
        d1.Partitions = {
            { 1, 0, L"Unallocated space", L"30.0 GB", 30.0, L"0 KB", L"", L"", L"", true, true }
        };

        return { d0, d1 };
    }
}
