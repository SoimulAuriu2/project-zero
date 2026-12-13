#pragma once
#include "WinPEBackend.h"
#include <string>

namespace pz::winpe
{
    int RunWinPEInstaller(HINSTANCE hInstance, bool previewMode, int initialStep);
}
