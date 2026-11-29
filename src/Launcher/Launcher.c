#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <wchar.h>

static int ShowLaunchError(const wchar_t *message)
{
    MessageBoxW(NULL, message, L"XXB", MB_OK | MB_ICONERROR);
    return 1;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR arguments, int show)
{
    (void)instance;
    (void)previous;
    (void)show;

    wchar_t directory[32768], executable[32768], commandLine[32768];
    DWORD length = GetModuleFileNameW(NULL, directory, _countof(directory));
    if (length == 0 || length >= _countof(directory))
        return ShowLaunchError(L"无法读取 XXB 的位置。");

    wchar_t *fileName = wcsrchr(directory, L'\\');
    if (fileName == NULL)
        return ShowLaunchError(L"无法读取 XXB 的目录。");

    ++fileName;
    size_t executableLength = (size_t)(fileName - directory) + wcslen(L"app\\XXB.exe");
    if (executableLength + wcslen(arguments) + 3 >= _countof(commandLine))
        return ShowLaunchError(L"XXB 的路径或启动参数太长。");

    wcscpy_s(fileName, _countof(directory) - (size_t)(fileName - directory), L"app");
    swprintf_s(executable, _countof(executable), L"%ls\\XXB.exe", directory);
    swprintf_s(commandLine, _countof(commandLine), L"\"%ls\" %ls", executable, arguments);

    STARTUPINFOW startup = {0};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process = {0};
    if (!CreateProcessW(executable, commandLine, NULL, NULL, FALSE, 0, NULL, directory, &startup, &process))
    {
        DWORD error = GetLastError();
        if (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND)
            return ShowLaunchError(L"找不到 app\\XXB.exe，请完整解压便携包后再试。");

        wchar_t message[128];
        swprintf_s(message, _countof(message), L"无法启动 XXB（Windows 错误 %lu）。", error);
        return ShowLaunchError(message);
    }

    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return 0;
}
