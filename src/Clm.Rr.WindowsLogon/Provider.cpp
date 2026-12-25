#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <credentialprovider.h>
#include <ntsecapi.h>
#include <strsafe.h>
#include <new>

namespace {
const CLSID ProviderId = {
    0x7d59c953, 0x4023, 0x4fa9, {0x85, 0xb7, 0x63, 0x8e, 0xcc, 0x61, 0x08, 0x54}
};
volatile LONG objectCount = 0;
volatile LONG recoveryPaused = 0;
const DWORD FieldCount = 4;
const wchar_t* ResetMessage =
    L"Please wait while we reset this computer. Patron privacy and security is extremely important to us. "
    L"If this takes more than 45 seconds, please notify staff.";

struct LoginRequest {
    DWORD magic;
    DWORD status;
    DWORD substatus;
    wchar_t reserved[68];
};
struct LoginResponse {
    DWORD accepted;
    wchar_t password[128];
};
static_assert(sizeof(LoginRequest) == 148);
static_assert(sizeof(LoginResponse) == 260);

HRESULT CopyText(PCWSTR text, PWSTR* result)
{
    if (!result) return E_POINTER;
    *result = nullptr;
    size_t bytes = (wcslen(text) + 1) * sizeof(wchar_t);
    auto copy = static_cast<PWSTR>(CoTaskMemAlloc(bytes));
    if (!copy) return E_OUTOFMEMORY;
    memcpy(copy, text, bytes);
    *result = copy;
    return S_OK;
}

HRESULT LoadingImage(HBITMAP* result)
{
    if (!result) return E_POINTER;
    *result = nullptr;
    BITMAPINFO info = {};
    info.bmiHeader.biSize = sizeof(info.bmiHeader);
    info.bmiHeader.biWidth = 128;
    info.bmiHeader.biHeight = -128;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    void* bits = nullptr;
    HBITMAP image = CreateDIBSection(nullptr, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!image || !bits) {
        if (image) DeleteObject(image);
        return E_OUTOFMEMORY;
    }

    auto pixels = static_cast<DWORD*>(bits);
    for (int y = 0; y < 128; ++y) {
        for (int x = 0; x < 128; ++x) {
            DWORD color = 0xFF152C39;
            int dx = x - 64;
            int dy = y - 64;
            if (dx * dx + dy * dy <= 48 * 48) color = 0xFF087C75;
            if ((x >= 43 && x <= 51 && y >= 39 && y <= 82)
                || (x >= 43 && x <= 79 && y >= 74 && y <= 82)) {
                color = 0xFFFFFFFF;
            }
            if (y >= 91 && y <= 96
                && ((x >= 49 && x <= 54) || (x >= 61 && x <= 66) || (x >= 73 && x <= 78))) {
                color = 0xFFFFFFFF;
            }
            pixels[y * 128 + x] = color;
        }
    }
    *result = image;
    return S_OK;
}

bool TrustedServer(HANDLE pipe)
{
    ULONG pid = 0;
    if (!GetNamedPipeServerProcessId(pipe, &pid)) return false;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process) return false;
    HANDLE token = nullptr;
    bool trusted = false;
    if (OpenProcessToken(process, TOKEN_QUERY, &token)) {
        DWORD length = 0;
        GetTokenInformation(token, TokenUser, nullptr, 0, &length);
        auto user = static_cast<TOKEN_USER*>(LocalAlloc(LMEM_FIXED, length));
        if (user && GetTokenInformation(token, TokenUser, user, length, &length)) {
            BYTE sid[SECURITY_MAX_SID_SIZE];
            DWORD sidLength = sizeof(sid);
            if (CreateWellKnownSid(WinLocalSystemSid, nullptr, sid, &sidLength)) {
                trusted = EqualSid(user->User.Sid, sid) != FALSE;
            }
        }
        if (user) LocalFree(user);
        CloseHandle(token);
    }
    CloseHandle(process);
    return trusted;
}

bool Transfer(HANDLE pipe, void* buffer, DWORD length, bool write)
{
    auto bytes = static_cast<BYTE*>(buffer);
    DWORD total = 0;
    while (total < length) {
        OVERLAPPED operation = {};
        operation.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!operation.hEvent) return false;
        DWORD count = 0;
        BOOL ok = write
            ? WriteFile(pipe, bytes + total, length - total, &count, &operation)
            : ReadFile(pipe, bytes + total, length - total, &count, &operation);
        if (!ok && GetLastError() == ERROR_IO_PENDING) {
            if (WaitForSingleObject(operation.hEvent, 2000) != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &operation);
                GetOverlappedResult(pipe, &operation, &count, TRUE);
                CloseHandle(operation.hEvent);
                return false;
            }
            ok = GetOverlappedResult(pipe, &operation, &count, FALSE);
        }
        CloseHandle(operation.hEvent);
        if (!ok || count == 0) return false;
        total += count;
    }
    return true;
}

bool Exchange(DWORD action, LoginResponse& response, DWORD status = 0, DWORD substatus = 0)
{
    const wchar_t* name = LR"(\\.\pipe\CLMRR.WindowsLogon.v1)";
    if (!WaitNamedPipeW(name, 100)) return false;
    HANDLE pipe = CreateFileW(name, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
        FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) return false;
    LoginRequest request = {};
    request.magic = action;
    request.status = status;
    request.substatus = substatus;
    bool ok = TrustedServer(pipe)
        && Transfer(pipe, &request, sizeof(request), true)
        && Transfer(pipe, &response, sizeof(response), false);
    CloseHandle(pipe);
    return ok;
}

bool Ready()
{
    LoginResponse response = {};
    bool ready = Exchange(0x334D4C43, response) && response.accepted == 1;
    SecureZeroMemory(&response, sizeof(response));
    return ready;
}

bool RecoveryPaused()
{
    if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) {
        InterlockedExchange(&recoveryPaused, 1);
    }
    return InterlockedCompareExchange(&recoveryPaused, 0, 0) != 0;
}

void AbortLogon(DWORD status = 0, DWORD substatus = 0)
{
    LoginResponse response = {};
    Exchange(0x324D4C43, response, status, substatus);
    SecureZeroMemory(&response, sizeof(response));
}

HRESULT AuthenticationPackage(ULONG* package)
{
    HANDLE lsa = nullptr;
    NTSTATUS status = LsaConnectUntrusted(&lsa);
    if (status != 0) return HRESULT_FROM_WIN32(LsaNtStatusToWinError(status));
    char name[] = "Negotiate";
    LSA_STRING text = {};
    text.Buffer = name;
    text.Length = static_cast<USHORT>(strlen(name));
    text.MaximumLength = text.Length + 1;
    status = LsaLookupAuthenticationPackage(lsa, &text, package);
    LsaDeregisterLogonProcess(lsa);
    return status == 0 ? S_OK : HRESULT_FROM_WIN32(LsaNtStatusToWinError(status));
}

struct InteractiveLogon {
    KERB_INTERACTIVE_LOGON logon;
    LUID logonId;
};

void PackString(PCWSTR text, UNICODE_STRING& target, BYTE* buffer, size_t& offset)
{
    target.Length = static_cast<USHORT>(wcslen(text) * sizeof(wchar_t));
    target.MaximumLength = target.Length + sizeof(wchar_t);
    memcpy(buffer + offset, text, target.MaximumLength);
    target.Buffer = reinterpret_cast<PWSTR>(offset);
    offset += target.MaximumLength;
}

HRESULT PackGuest(PCWSTR password, CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization)
{
    wchar_t machine[MAX_COMPUTERNAME_LENGTH + 1] = {};
    DWORD length = ARRAYSIZE(machine);
    if (!GetComputerNameW(machine, &length)) return HRESULT_FROM_WIN32(GetLastError());
    const wchar_t* user = L"LIBRARY GUEST";
    size_t bytes = sizeof(InteractiveLogon)
        + (wcslen(machine) + wcslen(user) + wcslen(password) + 3) * sizeof(wchar_t);
    auto buffer = static_cast<BYTE*>(CoTaskMemAlloc(bytes));
    if (!buffer) return E_OUTOFMEMORY;
    ZeroMemory(buffer, bytes);
    auto packed = reinterpret_cast<InteractiveLogon*>(buffer);
    packed->logon.MessageType = KerbInteractiveLogon;
    size_t offset = sizeof(InteractiveLogon);
    PackString(machine, packed->logon.LogonDomainName, buffer, offset);
    PackString(user, packed->logon.UserName, buffer, offset);
    PackString(password, packed->logon.Password, buffer, offset);
    ULONG package = 0;
    HRESULT hr = AuthenticationPackage(&package);
    if (FAILED(hr)) {
        SecureZeroMemory(buffer, bytes);
        CoTaskMemFree(buffer);
        return hr;
    }
    serialization->ulAuthenticationPackage = package;
    serialization->clsidCredentialProvider = ProviderId;
    serialization->cbSerialization = static_cast<ULONG>(bytes);
    serialization->rgbSerialization = buffer;
    return S_OK;
}

class Credential final : public ICredentialProviderCredential {
    LONG references = 1;
    bool pending = false;
public:
    Credential() { InterlockedIncrement(&objectCount); }
    ~Credential() { InterlockedDecrement(&objectCount); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id == __uuidof(IUnknown) || id == __uuidof(ICredentialProviderCredential)) {
            *out = static_cast<ICredentialProviderCredential*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&references); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG left = InterlockedDecrement(&references);
        if (!left) delete this;
        return left;
    }
    HRESULT STDMETHODCALLTYPE Advise(ICredentialProviderCredentialEvents*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE UnAdvise() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE SetSelected(BOOL* automatic) override
    {
        if (!automatic) return E_POINTER;
        *automatic = !RecoveryPaused() && Ready();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetDeselected() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE GetFieldState(DWORD field, CREDENTIAL_PROVIDER_FIELD_STATE* state,
        CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* interaction) override
    {
        if (!state || !interaction) return E_POINTER;
        if (field >= FieldCount) return E_INVALIDARG;
        *state = field == 0 ? CPFS_DISPLAY_IN_BOTH : CPFS_DISPLAY_IN_SELECTED_TILE;
        *interaction = CPFIS_NONE;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetStringValue(DWORD field, PWSTR* text) override
    {
        if (field == 1) return CopyText(L"Getting things ready", text);
        if (field == 2) return CopyText(ResetMessage, text);
        return E_INVALIDARG;
    }
    HRESULT STDMETHODCALLTYPE GetBitmapValue(DWORD field, HBITMAP* image) override
    {
        if (field != 0) return E_INVALIDARG;
        return LoadingImage(image);
    }
    HRESULT STDMETHODCALLTYPE GetCheckboxValue(DWORD, BOOL*, PWSTR*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetSubmitButtonValue(DWORD field, DWORD* adjacent) override
    {
        if (!adjacent) return E_POINTER;
        if (field != 3) return E_INVALIDARG;
        *adjacent = 2;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetComboBoxValueCount(DWORD, DWORD*, DWORD*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetComboBoxValueAt(DWORD, DWORD, PWSTR*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetStringValue(DWORD, PCWSTR) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetCheckboxValue(DWORD, BOOL) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetComboBoxSelectedValue(DWORD, DWORD) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE CommandLinkClicked(DWORD) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* result,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization, PWSTR* message,
        CREDENTIAL_PROVIDER_STATUS_ICON* icon) override
    {
        if (!result || !serialization || !message || !icon) return E_POINTER;
        *result = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
        *message = nullptr;
        *icon = CPSI_NONE;
        ZeroMemory(serialization, sizeof(*serialization));
        if (RecoveryPaused()) {
            return CopyText(L"Automatic guest sign-in is paused. Select administrator sign-in.", message);
        }
        LoginResponse response = {};
        bool accepted = Exchange(0x314D4C43, response) && response.accepted == 1
            && response.password[0] != L'\0' && response.password[127] == L'\0';
        HRESULT hr = accepted ? PackGuest(response.password, serialization) : E_FAIL;
        SecureZeroMemory(&response, sizeof(response));
        if (FAILED(hr)) {
            if (accepted) {
                AbortLogon(static_cast<DWORD>(hr));
                return CopyText(L"Windows guest sign-in failed. Please notify staff.", message);
            }
            return CopyText(ResetMessage, message);
        }
        pending = true;
        *result = CPGSR_RETURN_CREDENTIAL_FINISHED;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ReportResult(NTSTATUS status, NTSTATUS substatus, PWSTR* message,
        CREDENTIAL_PROVIDER_STATUS_ICON* icon) override
    {
        if (!message || !icon) return E_POINTER;
        *message = nullptr;
        *icon = CPSI_NONE;
        if (pending && status != 0) {
            AbortLogon(static_cast<DWORD>(status), static_cast<DWORD>(substatus));
            *icon = CPSI_ERROR;
            pending = false;
            return CopyText(L"Windows guest sign-in failed. Use administrator sign-in and check the agent log.", message);
        }
        pending = false;
        return S_OK;
    }
};

class Provider final : public ICredentialProvider {
    LONG references = 1;
    Credential* credential = nullptr;
    HANDLE stop = nullptr;
    struct MonitorContext {
        Provider* owner;
        IStream* stream;
        UINT_PTR context;
        HANDLE stop;
    };
    static DWORD WINAPI Monitor(void* data)
    {
        auto state = static_cast<MonitorContext*>(data);
        HRESULT initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        ICredentialProviderEvents* events = nullptr;
        if (SUCCEEDED(initialized)) {
            HRESULT hr = CoGetInterfaceAndReleaseStream(state->stream,
                __uuidof(ICredentialProviderEvents), reinterpret_cast<void**>(&events));
            if (SUCCEEDED(hr)) {
                bool previous = false;
                while (WaitForSingleObject(state->stop, 1000) == WAIT_TIMEOUT) {
                    bool ready = !RecoveryPaused() && Ready();
                    if (ready != previous) {
                        if (WaitForSingleObject(state->stop, 0) != WAIT_TIMEOUT) break;
                        if (SUCCEEDED(events->CredentialsChanged(state->context))) {
                            previous = ready;
                        }
                    }
                }
                events->Release();
            }
            CoUninitialize();
        } else {
            state->stream->Release();
        }
        CloseHandle(state->stop);
        state->owner->Release();
        delete state;
        return 0;
    }
public:
    Provider() { InterlockedIncrement(&objectCount); }
    ~Provider()
    {
        UnAdvise();
        if (credential) credential->Release();
        InterlockedDecrement(&objectCount);
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id == __uuidof(IUnknown) || id == __uuidof(ICredentialProvider)) {
            *out = static_cast<ICredentialProvider*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&references); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG left = InterlockedDecrement(&references);
        if (!left) delete this;
        return left;
    }
    HRESULT STDMETHODCALLTYPE SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO scenario, DWORD) override
    {
        return scenario == CPUS_LOGON ? S_OK : E_NOTIMPL;
    }
    HRESULT STDMETHODCALLTYPE SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE Advise(ICredentialProviderEvents* events, UINT_PTR context) override
    {
        if (!events) return E_POINTER;
        UnAdvise();
        IStream* stream = nullptr;
        HRESULT hr = CoMarshalInterThreadInterfaceInStream(__uuidof(ICredentialProviderEvents), events, &stream);
        if (FAILED(hr)) return hr;
        HANDLE event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!event || !DuplicateHandle(GetCurrentProcess(), event, GetCurrentProcess(), &stop,
            0, FALSE, DUPLICATE_SAME_ACCESS)) {
            hr = HRESULT_FROM_WIN32(GetLastError());
            if (event) CloseHandle(event);
            stream->Release();
            return hr;
        }
        auto state = new (std::nothrow) MonitorContext{ this, stream, context, event };
        if (!state) {
            CloseHandle(event);
            stream->Release();
            UnAdvise();
            return E_OUTOFMEMORY;
        }
        AddRef();
        HANDLE thread = CreateThread(nullptr, 0, Monitor, state, 0, nullptr);
        if (!thread) {
            hr = HRESULT_FROM_WIN32(GetLastError());
            Release();
            CloseHandle(event);
            stream->Release();
            delete state;
            UnAdvise();
            return hr;
        }
        CloseHandle(thread);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE UnAdvise() override
    {
        if (stop) {
            SetEvent(stop);
            CloseHandle(stop);
            stop = nullptr;
        }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetFieldDescriptorCount(DWORD* count) override
    {
        if (!count) return E_POINTER;
        *count = FieldCount;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetFieldDescriptorAt(DWORD index, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** out) override
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (index >= FieldCount) return E_INVALIDARG;
        const CREDENTIAL_PROVIDER_FIELD_TYPE types[] = {
            CPFT_TILE_IMAGE, CPFT_LARGE_TEXT, CPFT_SMALL_TEXT, CPFT_SUBMIT_BUTTON
        };
        const wchar_t* names[] = { L"Library", L"Loading", L"Status", L"Retry sign-in" };
        auto descriptor = static_cast<CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*>(
            CoTaskMemAlloc(sizeof(CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR)));
        if (!descriptor) return E_OUTOFMEMORY;
        ZeroMemory(descriptor, sizeof(*descriptor));
        descriptor->dwFieldID = index;
        descriptor->cpft = types[index];
        HRESULT hr = CopyText(names[index], &descriptor->pszLabel);
        if (FAILED(hr)) {
            CoTaskMemFree(descriptor);
            return hr;
        }
        *out = descriptor;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetCredentialCount(DWORD* count, DWORD* selected, BOOL* automatic) override
    {
        if (!count || !selected || !automatic) return E_POINTER;
        bool recovery = RecoveryPaused();
        *count = 1;
        *selected = recovery ? CREDENTIAL_PROVIDER_NO_DEFAULT : 0;
        *automatic = !recovery && Ready();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetCredentialAt(DWORD index, ICredentialProviderCredential** out) override
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (index != 0) return E_INVALIDARG;
        if (!credential) credential = new (std::nothrow) Credential();
        if (!credential) return E_OUTOFMEMORY;
        credential->AddRef();
        *out = credential;
        return S_OK;
    }
};

class Factory final : public IClassFactory {
    LONG references = 1;
public:
    Factory() { InterlockedIncrement(&objectCount); }
    ~Factory() { InterlockedDecrement(&objectCount); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id == __uuidof(IUnknown) || id == __uuidof(IClassFactory)) {
            *out = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&references); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG left = InterlockedDecrement(&references);
        if (!left) delete this;
        return left;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID id, void** out) override
    {
        if (outer) return CLASS_E_NOAGGREGATION;
        auto provider = new (std::nothrow) Provider();
        if (!provider) return E_OUTOFMEMORY;
        HRESULT hr = provider->QueryInterface(id, out);
        provider->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override
    {
        if (lock) InterlockedIncrement(&objectCount);
        else InterlockedDecrement(&objectCount);
        return S_OK;
    }
};
}

STDAPI DllGetClassObject(REFCLSID id, REFIID iid, void** out)
{
    if (id != ProviderId) return CLASS_E_CLASSNOTAVAILABLE;
    auto factory = new (std::nothrow) Factory();
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(iid, out);
    factory->Release();
    return hr;
}

STDAPI DllCanUnloadNow()
{
    return objectCount == 0 ? S_OK : S_FALSE;
}
