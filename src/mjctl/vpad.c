#include "vpad.h"
#include <cfgmgr32.h>
#include <sddl.h>
#include <swdevice.h>
#include "../driver/feed.h"

/* The device is SWD\VID_0A7B&PID_D000&IG_00\Gamepad, and hidclass.sys names the
 * gamepad on it HID\VID_0A7B&PID_D000&IG_00\... after the middle part. That IG_
 * is what this is all about. The hardware ID only finds mjpad.inf. */
#define ENUMERATOR  L"VID_0A7B&PID_D000&IG_00"
#define HARDWARE_ID L"MegaJockey\\VID_0A7B&PID_D000&IG_00"

static HSWDEVICE g_device;
static FEED g_feed;

typedef struct { HANDLE done; HRESULT result; } CREATED;

static void WINAPI created(HSWDEVICE device, HRESULT result, void *context, PCWSTR id)
{
    CREATED *c = context;
    (void)device; (void)id;
    c->result = result;
    SetEvent(c->done);
}

static HRESULT feed_create(void)
{
    SECURITY_ATTRIBUTES sa = { sizeof(sa) };
    HRESULT hr = S_OK;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(FEED_ACCESS, SDDL_REVISION_1, &sa.lpSecurityDescriptor, NULL)) return HRESULT_FROM_WIN32(GetLastError());
    g_feed.section = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, sizeof(PAD_FEED), FEED_SECTION);
    if (g_feed.section) g_feed.event = CreateEventW(&sa, FALSE, FALSE, FEED_EVENT);
    if (g_feed.event) g_feed.data = MapViewOfFile(g_feed.section, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(PAD_FEED));
    if (!g_feed.data) { hr = HRESULT_FROM_WIN32(GetLastError()); feed_close(&g_feed); }
    LocalFree(sa.lpSecurityDescriptor);
    return hr;
}

HRESULT vpad_start(void)
{
    static const WCHAR ids[] = HARDWARE_ID L"\0"; /* a list, so two zeros at the end */
    SW_DEVICE_CREATE_INFO info = { sizeof(info) };
    CREATED c;
    HRESULT hr;
    if (g_device) return S_OK;
    hr = feed_create();
    if (FAILED(hr)) return hr;
    info.pszInstanceId = L"Gamepad";
    info.pszzHardwareIds = ids;
    info.pszDeviceDescription = L"Steel Battalion Controller (Xbox)";
    info.CapabilityFlags = SWDeviceCapabilitiesSilentInstall | SWDeviceCapabilitiesDriverRequired;
    c.result = E_PENDING;
    c.done = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!c.done) { feed_close(&g_feed); return E_OUTOFMEMORY; }
    hr = SwDeviceCreate(ENUMERATOR, L"HTREE\\ROOT\\0", &info, 0, NULL, created, &c, &g_device);
    if (SUCCEEDED(hr)) {
        /* Closing the device guarantees that the callback is not still to come. */
        hr = WaitForSingleObject(c.done, 15000) == WAIT_OBJECT_0 ? c.result : HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        if (FAILED(hr)) SwDeviceClose(g_device);
    }
    CloseHandle(c.done);
    if (FAILED(hr)) { g_device = NULL; feed_close(&g_feed); }
    return hr;
}

void vpad_stop(void)
{
    if (!g_device) return;
    SwDeviceClose(g_device);
    g_device = NULL;
    feed_close(&g_feed);
}

int vpad_running(void) { return g_device != NULL; }

int vpad_stale(void)
{
    DEVINST pad, gamepad;
    ULONG status, problem;
    return g_device && CM_Locate_DevNodeW(&pad, L"SWD\\" ENUMERATOR L"\\Gamepad", CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS &&
           CM_Get_Child(&gamepad, pad, 0) == CR_SUCCESS &&
           CM_Get_DevNode_Status(&status, &problem, gamepad, 0) == CR_SUCCESS && (status & DN_NEED_RESTART);
}
