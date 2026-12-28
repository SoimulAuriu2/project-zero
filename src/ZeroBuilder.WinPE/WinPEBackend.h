#pragma once
#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <algorithm>
#include <string>
#include <vector>
#include <functional>

namespace pz::winpe
{
    struct WimEdition
    {
        int Index = 0;
        std::wstring Name;
        std::wstring Description;
        std::wstring SizeText;
        double SizeGb = 0.0;
    };

    struct PartitionEntry
    {
        int DiskNumber = -1;
        int PartitionNumber = 0;
        std::wstring Type;
        std::wstring SizeText;
        double SizeGb = 0.0;
        std::wstring OffsetText;
        std::wstring DriveLetter;
        std::wstring FileSystem;
        std::wstring Label;
        bool IsUnallocated = false;
        bool CanInstall = false;
    };

    struct DiskEntry
    {
        int DiskNumber = 0;
        std::wstring FriendlyName;
        std::wstring BusType;
        std::wstring SizeText;
        double SizeGb = 0.0;
        std::wstring FreeText;
        double FreeGb = 0.0;
        bool IsGpt = true;
        bool IsOnline = true;
        std::vector<PartitionEntry> Partitions;
    };

    struct InstallTarget
    {
        bool WholeDiskCleanInstall = true;
        int DiskNumber = 0;
        int PartitionNumber = 0;
    };

    struct ProcessResult
    {
        DWORD ExitCode = 1;
        std::wstring StdOut;
    };

    bool IsRunningInWinPE();
    bool IsUefiFirmware();

    std::wstring FindInstallMediaRoot(std::wstring& outImagePath);
    // Physical disk number behind a path; -1 = none (optical, RAM or network drive), -2 = could not be determined.
    int FindPhysicalDiskForPath(const std::wstring& path);
    int FindPreferredEditionIndex(const std::wstring& mediaRoot);
    std::vector<WimEdition> QueryWimEditions(const std::wstring& imagePath, std::wstring& outError);
    std::vector<DiskEntry> QueryDisksAndPartitions(std::wstring& outError);

    ProcessResult RunProcessCapture(const std::wstring& cmdLine, const std::function<void(const std::wstring&)>& onLine = nullptr);

    bool LoadDriverInf(const std::wstring& infPath, std::wstring& outLog);
    bool FormatPartition(const std::wstring& mediaRoot, int diskNumber, int partNumber, std::wstring& outError);
    bool DeletePartition(const std::wstring& mediaRoot, int diskNumber, int partNumber, std::wstring& outError);
    bool CreateNewPartition(int diskNumber, unsigned long long sizeMb, std::wstring& outError);

    bool ExecuteInstallation(
        const std::wstring& mediaRoot,
        const std::wstring& imagePath,
        int editionIndex,
        const InstallTarget& target,
        const std::function<void(int pct, const std::wstring& stage)>& onProgress,
        std::wstring& outError,
        std::wstring& outWarning,
        const std::vector<std::wstring>& extraDriverInfs = {});

    void LaunchCommandPrompt();
    bool LaunchStandardWindowsSetup();
    void RebootNow();

    std::vector<WimEdition> BuildPreviewEditions();
    std::vector<DiskEntry> BuildPreviewDisks();
}
