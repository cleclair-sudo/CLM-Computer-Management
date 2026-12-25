#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <winspool.h>
#include <winsplp.h>
#include <shlobj.h>
#include <bcrypt.h>
#include <string>
#include <vector>
#include <new>

static const wchar_t* PortName = L"CLMRR_CAPTURE:";
static const wchar_t* MonitorName = L"CLM Print Capture";
static constexpr ULONGLONG MaxBytes = 128ULL * 1024 * 1024;

#pragma pack(push, 1)
struct Header {
    DWORD magic;
    GUID id;
    FILETIME submitted;
    wchar_t user[256];
    wchar_t title[256];
};
#pragma pack(pop)

struct Port {
    HANDLE file = INVALID_HANDLE_VALUE;
    std::wstring temporary;
    std::wstring complete;
    ULONGLONG bytes = 0;
    bool failed = false;
};

static BOOL Fail(DWORD error) {
    SetLastError(error);
    return FALSE;
}

static void Reset(Port* port) {
    if (port->file != INVALID_HANDLE_VALUE) CloseHandle(port->file);
    port->file = INVALID_HANDLE_VALUE;
    if (!port->temporary.empty()) DeleteFileW(port->temporary.c_str());
    port->temporary.clear();
    port->complete.clear();
    port->bytes = 0;
    port->failed = false;
}

static BOOL WINAPI Enumerate(HANDLE, LPWSTR, DWORD level, LPBYTE buffer,
    DWORD size, LPDWORD needed, LPDWORD returned) {
    *returned = 0;
    if (level != 1 && level != 2) return Fail(ERROR_INVALID_LEVEL);
    const DWORD base = level == 1 ? sizeof(PORT_INFO_1W) : sizeof(PORT_INFO_2W);
    const DWORD nameBytes = static_cast<DWORD>((wcslen(PortName) + 1) * sizeof(wchar_t));
    const DWORD monitorBytes = static_cast<DWORD>((wcslen(MonitorName) + 1) * sizeof(wchar_t));
    *needed = base + nameBytes + (level == 2 ? monitorBytes * 2 : 0);
    if (!buffer || size < *needed) return Fail(ERROR_INSUFFICIENT_BUFFER);
    ZeroMemory(buffer, *needed);
    auto name = reinterpret_cast<LPWSTR>(buffer + base);
    memcpy(name, PortName, nameBytes);
    if (level == 1) {
        reinterpret_cast<PORT_INFO_1W*>(buffer)->pName = name;
    } else {
        auto info = reinterpret_cast<PORT_INFO_2W*>(buffer);
        info->pPortName = name;
        info->pMonitorName = reinterpret_cast<LPWSTR>(buffer + base + nameBytes);
        memcpy(info->pMonitorName, MonitorName, monitorBytes);
        info->pDescription = reinterpret_cast<LPWSTR>(buffer + base + nameBytes + monitorBytes);
        memcpy(info->pDescription, MonitorName, monitorBytes);
        info->fPortType = PORT_TYPE_WRITE;
    }
    *returned = 1;
    return TRUE;
}

static BOOL WINAPI Open(HANDLE, LPWSTR name, PHANDLE result) {
    if (!name || wcscmp(name, PortName)) return Fail(ERROR_UNKNOWN_PORT);
    auto port = new (std::nothrow) Port();
    if (!port) return Fail(ERROR_NOT_ENOUGH_MEMORY);
    *result = port;
    return TRUE;
}

static BOOL StartDocument(HANDLE handle, LPWSTR printer, DWORD jobId) {
    auto port = static_cast<Port*>(handle);
    Reset(port);
    HANDLE queue = nullptr;
    if (!OpenPrinterW(printer, &queue, nullptr)) return FALSE;
    DWORD needed = 0;
    GetJobW(queue, jobId, 2, nullptr, 0, &needed);
    if (!needed || needed > 1024 * 1024) {
        ClosePrinter(queue);
        return Fail(ERROR_INVALID_DATA);
    }
    std::vector<BYTE> buffer(needed);
    if (!GetJobW(queue, jobId, 2, buffer.data(), needed, &needed)) {
        DWORD error = GetLastError();
        ClosePrinter(queue);
        return Fail(error);
    }
    ClosePrinter(queue);
    auto job = reinterpret_cast<JOB_INFO_2W*>(buffer.data());
    Header header{};
    header.magic = 0x314D4C43;
    if (!job->pUserName || wcslen(job->pUserName) >= 256 ||
        !SystemTimeToFileTime(&job->Submitted, &header.submitted)) return Fail(ERROR_INVALID_DATA);
    wcscpy_s(header.user, job->pUserName);
    if (job->pDocument) wcsncpy_s(header.title, job->pDocument, _TRUNCATE);
    wchar_t computer[256]{};
    DWORD computerSize = 256;
    if (!GetComputerNameW(computer, &computerSize)) return FALSE;
    std::wstring identity = std::wstring(computer) + L"|" + std::to_wstring(jobId) + L"|"
        + std::to_wstring(header.submitted.dwHighDateTime) + L"|"
        + std::to_wstring(header.submitted.dwLowDateTime);
    BCRYPT_ALG_HANDLE algorithm = nullptr;
    BYTE digest[32]{};
    NTSTATUS status = BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0);
    if (status >= 0) {
        status = BCryptHash(algorithm, nullptr, 0, reinterpret_cast<PUCHAR>(identity.data()),
            static_cast<ULONG>(identity.size() * sizeof(wchar_t)), digest, sizeof(digest));
        BCryptCloseAlgorithmProvider(algorithm, 0);
    }
    if (status < 0) return Fail(ERROR_INVALID_DATA);
    memcpy(&header.id, digest, sizeof(header.id));
    PWSTR common = nullptr;
    HRESULT hr = SHGetKnownFolderPath(FOLDERID_ProgramData, 0, nullptr, &common);
    if (FAILED(hr)) return Fail(ERROR_PATH_NOT_FOUND);
    std::wstring folder = std::wstring(common) + L"\\CLM-RR-Agent\\print\\incoming";
    CoTaskMemFree(common);
    const DWORD attributes = GetFileAttributesW(folder.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES || attributes & FILE_ATTRIBUTE_REPARSE_POINT)
        return Fail(ERROR_ACCESS_DENIED);
    WIN32_FIND_DATAW found{};
    HANDLE search = FindFirstFileW((folder + L"\\*.job").c_str(), &found);
    unsigned count = 0;
    if (search != INVALID_HANDLE_VALUE) {
        do { ++count; } while (FindNextFileW(search, &found));
        FindClose(search);
    }
    if (count >= 32) return Fail(ERROR_NOT_ENOUGH_QUOTA);
    wchar_t id[40]{};
    StringFromGUID2(header.id, id, 40);
    port->temporary = folder + L"\\" + id + L".tmp";
    port->complete = folder + L"\\" + id + L".job";
    port->file = CreateFileW(port->temporary.c_str(), GENERIC_WRITE, 0, nullptr,
        CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (port->file == INVALID_HANDLE_VALUE) return FALSE;
    DWORD written = 0;
    if (!WriteFile(port->file, &header, sizeof(header), &written, nullptr) || written != sizeof(header)) {
        const DWORD error = GetLastError();
        Reset(port);
        return Fail(error ? error : ERROR_WRITE_FAULT);
    }
    return TRUE;
}

static BOOL WINAPI Start(HANDLE handle, LPWSTR printer, DWORD jobId, DWORD, LPBYTE) {
    try {
        return StartDocument(handle, printer, jobId);
    } catch (const std::bad_alloc&) {
        Reset(static_cast<Port*>(handle));
        return Fail(ERROR_NOT_ENOUGH_MEMORY);
    }
}

static BOOL WINAPI Write(HANDLE handle, LPBYTE buffer, DWORD size, LPDWORD written) {
    auto port = static_cast<Port*>(handle);
    *written = 0;
    if (port->file == INVALID_HANDLE_VALUE || port->failed) return Fail(ERROR_INVALID_HANDLE);
    if (size > MaxBytes - port->bytes) {
        port->failed = true;
        return Fail(ERROR_FILE_TOO_LARGE);
    }
    if (!WriteFile(port->file, buffer, size, written, nullptr) || *written != size) {
        port->failed = true;
        return Fail(ERROR_WRITE_FAULT);
    }
    port->bytes += *written;
    return TRUE;
}

static BOOL WINAPI Read(HANDLE, LPBYTE, DWORD, LPDWORD read) {
    *read = 0;
    return Fail(ERROR_NOT_SUPPORTED);
}

static BOOL WINAPI End(HANDLE handle) {
    auto port = static_cast<Port*>(handle);
    if (port->file == INVALID_HANDLE_VALUE || port->failed || !port->bytes) {
        Reset(port);
        return Fail(ERROR_WRITE_FAULT);
    }
    if (!FlushFileBuffers(port->file)) {
        const DWORD error = GetLastError();
        Reset(port);
        return Fail(error);
    }
    CloseHandle(port->file);
    port->file = INVALID_HANDLE_VALUE;
    if (!MoveFileExW(port->temporary.c_str(), port->complete.c_str(), MOVEFILE_WRITE_THROUGH)) {
        const DWORD error = GetLastError();
        Reset(port);
        // A spooler retry must not create a second billable job.
        return error == ERROR_ALREADY_EXISTS || error == ERROR_FILE_EXISTS ? TRUE : Fail(error);
    }
    port->temporary.clear();
    Reset(port);
    return TRUE;
}

static BOOL WINAPI Close(HANDLE handle) {
    auto port = static_cast<Port*>(handle);
    Reset(port);
    delete port;
    return TRUE;
}

static void WINAPI Shutdown(HANDLE) {}

extern "C" LPMONITOR2 WINAPI ClmInitializeMonitor2(
    PMONITORINIT, PHANDLE monitorHandle) {
    static MONITOR2 monitor = [] {
        MONITOR2 value{};
        value.cbSize = sizeof(value);
        value.pfnEnumPorts = Enumerate;
        value.pfnOpenPort = Open;
        value.pfnStartDocPort = Start;
        value.pfnWritePort = Write;
        value.pfnReadPort = Read;
        value.pfnEndDocPort = End;
        value.pfnClosePort = Close;
        value.pfnShutdown = Shutdown;
        return value;
    }();
    *monitorHandle = reinterpret_cast<HANDLE>(1);
    return &monitor;
}
