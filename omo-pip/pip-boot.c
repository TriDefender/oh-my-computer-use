#include <windows.h>

static DWORD WINAPI StartHelper(LPVOID module)
{
    wchar_t path[MAX_PATH];
    wchar_t cmd[MAX_PATH + 32];
    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    if (GetModuleFileNameW((HMODULE)module, path, MAX_PATH) == 0)
    {
        return 1;
    }
    wchar_t *slash = wcsrchr(path, L'\\');
    if (slash == NULL)
    {
        return 1;
    }
    *(slash + 1) = 0;
    lstrcatW(path, L"omo-pip-uia.exe");
    ZeroMemory(&si, sizeof(si));
    si.cb = sizeof(si);
    si.lpDesktop = L"winsta0\\default";
    ZeroMemory(&pi, sizeof(pi));
    lstrcpyW(cmd, L"\"");
    lstrcatW(cmd, path);
    lstrcatW(cmd, L"\"");
    if (CreateProcessW(NULL, cmd, NULL, NULL, FALSE, CREATE_NO_WINDOW, NULL, NULL, &si, &pi))
    {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID reserved)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        CreateThread(NULL, 0, StartHelper, module, 0, NULL);
    }
    return TRUE;
}
