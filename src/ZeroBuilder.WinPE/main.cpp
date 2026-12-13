#include "WinPEUi.h"
#include <shellapi.h>

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE, PWSTR lpCmdLine, int)
{
    bool preview = false;
    int initialStep = 0;

    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (argv)
    {
        for (int i = 1; i < argc; ++i)
        {
            std::wstring arg = argv[i];
            if (arg == L"--preview" || arg == L"-preview") preview = true;
            else if (arg.rfind(L"--step=", 0) == 0) initialStep = _wtoi(arg.substr(7).c_str());
        }
        LocalFree(argv);
    }

    return pz::winpe::RunWinPEInstaller(hInstance, preview, initialStep);
}
