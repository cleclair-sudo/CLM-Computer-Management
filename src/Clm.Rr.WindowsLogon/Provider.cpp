#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <credentialprovider.h>
#include <ntsecapi.h>
#include <wincred.h>
#include <strsafe.h>
#include <new>

namespace {

const CLSID ProviderId = {
    0x7d59c953, 0x4023, 0x4fa9, {0x85, 0xb7, 0x63, 0x8e, 0xcc, 0x61, 0x08, 0x54}
};

volatile LONG objectCount = 0;
const DWORD FieldCount = 4;

struct LoginRequest {
    DWORD magic;
    wchar_t username[65];
    wchar_t passcode[7];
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
            BYTE systemSid[SECURITY_MAX_SID_SIZE];
            DWORD sidLength = sizeof(systemSid);
            if (CreateWellKnownSid(WinLocalSystemSid, nullptr, systemSid, &sidLength)) {
                trusted = EqualSid(user->User.Sid, systemSid) != FALSE;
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
        DWORD count = 0;
        BOOL success = write
            ? WriteFile(pipe, bytes + total, length - total, &count, nullptr)
            : ReadFile(pipe, bytes + total, length - total, &count, nullptr);
        if (!success || count == 0) return false;
        total += count;
    }
    return true;
}

bool Exchange(LoginRequest& request, LoginResponse& response)
{
    const wchar_t* name = LR"(\\.\pipe\CLMRR.WindowsLogon.v1)";
    if (!WaitNamedPipeW(name, 10000)) return false;
    HANDLE pipe = CreateFileW(name, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
        SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) return false;
    bool ok = false;
    if (TrustedServer(pipe)) {
        ok = Transfer(pipe, &request, sizeof(request), true)
            && Transfer(pipe, &response, sizeof(response), false);
    }
    CloseHandle(pipe);
    return ok;
}

void AbortLogon()
{
    LoginRequest request = {};
    request.magic = 0x324D4C43;
    LoginResponse response = {};
    Exchange(request, response);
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

HRESULT PackGuest(wchar_t* password, CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* serialization)
{
    wchar_t machine[MAX_COMPUTERNAME_LENGTH + 1] = {};
    DWORD machineLength = ARRAYSIZE(machine);
    if (!GetComputerNameW(machine, &machineLength)) return HRESULT_FROM_WIN32(GetLastError());
    wchar_t user[MAX_COMPUTERNAME_LENGTH + 32] = {};
    HRESULT hr = StringCchPrintfW(user, ARRAYSIZE(user), L"%s\\LIBRARY GUEST", machine);
    if (FAILED(hr)) return hr;

    DWORD bytes = 0;
    BOOL packed = CredPackAuthenticationBufferW(0, user, password, nullptr, &bytes);
    DWORD error = GetLastError();
    if (packed || error != ERROR_INSUFFICIENT_BUFFER || bytes == 0) {
        return error == ERROR_SUCCESS ? E_FAIL : HRESULT_FROM_WIN32(error);
    }
    const DWORD allocated = bytes;
    auto buffer = static_cast<BYTE*>(CoTaskMemAlloc(allocated));
    if (!buffer) return E_OUTOFMEMORY;
    if (!CredPackAuthenticationBufferW(0, user, password, buffer, &bytes)) {
        hr = HRESULT_FROM_WIN32(GetLastError());
        SecureZeroMemory(buffer, allocated);
        CoTaskMemFree(buffer);
        return hr;
    }
    ULONG package = 0;
    hr = AuthenticationPackage(&package);
    if (FAILED(hr)) {
        SecureZeroMemory(buffer, allocated);
        CoTaskMemFree(buffer);
        return hr;
    }
    serialization->ulAuthenticationPackage = package;
    serialization->clsidCredentialProvider = ProviderId;
    serialization->cbSerialization = bytes;
    serialization->rgbSerialization = buffer;
    return S_OK;
}

class Credential final : public ICredentialProviderCredential {
    LONG references = 1;
    wchar_t username[65] = {};
    wchar_t passcode[7] = {};
    bool pending = false;

public:
    Credential() { InterlockedIncrement(&objectCount); }
    ~Credential()
    {
        SecureZeroMemory(username, sizeof(username));
        SecureZeroMemory(passcode, sizeof(passcode));
        InterlockedDecrement(&objectCount);
    }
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
        *automatic = FALSE;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetDeselected() override
    {
        SecureZeroMemory(passcode, sizeof(passcode));
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetFieldState(DWORD field, CREDENTIAL_PROVIDER_FIELD_STATE* state,
        CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* interaction) override
    {
        if (!state || !interaction) return E_POINTER;
        if (field >= FieldCount) return E_INVALIDARG;
        *state = CPFS_DISPLAY_IN_SELECTED_TILE;
        *interaction = field == 1 ? CPFIS_FOCUSED : CPFIS_NONE;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetStringValue(DWORD field, PWSTR* text) override
    {
        switch (field) {
        case 0: return CopyText(L"Library computer sign in", text);
        case 1: return CopyText(username, text);
        case 2: return CopyText(passcode, text);
        default: return E_INVALIDARG;
        }
    }
    HRESULT STDMETHODCALLTYPE GetBitmapValue(DWORD, HBITMAP*) override { return E_NOTIMPL; }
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
    HRESULT STDMETHODCALLTYPE SetStringValue(DWORD field, PCWSTR value) override
    {
        if (!value) return E_POINTER;
        if (field == 1) return StringCchCopyW(username, ARRAYSIZE(username), value);
        if (field == 2) {
            SecureZeroMemory(passcode, sizeof(passcode));
            return StringCchCopyW(passcode, ARRAYSIZE(passcode), value);
        }
        return E_INVALIDARG;
    }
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
        *icon = CPSI_ERROR;
        ZeroMemory(serialization, sizeof(*serialization));

        LoginRequest request = {};
        request.magic = 0x314D4C43;
        StringCchCopyW(request.username, ARRAYSIZE(request.username), username);
        StringCchCopyW(request.passcode, ARRAYSIZE(request.passcode), passcode);
        SecureZeroMemory(passcode, sizeof(passcode));
        LoginResponse response = {};
        bool accepted = Exchange(request, response) && response.accepted == 1
            && response.password[0] != L'\0' && response.password[127] == L'\0';
        SecureZeroMemory(&request, sizeof(request));
        HRESULT hr = accepted ? PackGuest(response.password, serialization) : E_FAIL;
        SecureZeroMemory(&response, sizeof(response));
        if (FAILED(hr)) {
            if (accepted) AbortLogon();
            return CopyText(L"Sign in is unavailable. Check your details or ask staff for help.", message);
        }
        pending = true;
        *icon = CPSI_NONE;
        *result = CPGSR_RETURN_CREDENTIAL_FINISHED;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ReportResult(NTSTATUS status, NTSTATUS, PWSTR* message,
        CREDENTIAL_PROVIDER_STATUS_ICON* icon) override
    {
        if (!message || !icon) return E_POINTER;
        if (pending && status != 0) AbortLogon();
        pending = false;
        *message = nullptr;
        *icon = CPSI_NONE;
        return S_OK;
    }
};

class Provider final : public ICredentialProvider {
    LONG references = 1;
    Credential* credential = nullptr;

public:
    Provider() { InterlockedIncrement(&objectCount); }
    ~Provider()
    {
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
    HRESULT STDMETHODCALLTYPE SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION*) override
    {
        return E_NOTIMPL;
    }
    HRESULT STDMETHODCALLTYPE Advise(ICredentialProviderEvents*, UINT_PTR) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE UnAdvise() override { return S_OK; }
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
            CPFT_LARGE_TEXT, CPFT_EDIT_TEXT, CPFT_PASSWORD_TEXT, CPFT_SUBMIT_BUTTON
        };
        const wchar_t* names[] = {L"Library sign in", L"Username", L"Passcode", L"Sign in"};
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
        *count = 1;
        *selected = CREDENTIAL_PROVIDER_NO_DEFAULT;
        *automatic = FALSE;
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
