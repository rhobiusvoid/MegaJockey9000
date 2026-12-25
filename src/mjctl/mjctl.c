/*
 * mjctl: status, driver switching, lights and calibration for the
 * Mega Jockey 9000 driver. Talks to the driver through the vendor-defined HID
 * collection documented in docs/HID.md, so it doubles as sample code.
 */
#include <windows.h>
#include <initguid.h>
#include <devpkey.h>
#include <setupapi.h>
#include <cfgmgr32.h>
#include <newdev.h>
#include <hidsdi.h>
#include <winioctl.h>
#include <usbiodef.h>
#include <usbioctl.h>
#include <winusb.h>
#include <tlhelp32.h>
#include <conio.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <wchar.h>
#include "../core/sbc.h"
#include "vpad.h"

#define HWID L"USB\\VID_0A7B&PID_D000"
#define HWID_PAD L"HID\\VID_0A7B&UP:0001_U:0005"
#define PROVIDER L"Mega Jockey 9000 Project"
#define SERVICE L"MegaJockeySwitch"
/* Service control codes. Windows lets any signed-in user send these. */
#define CONTROL_RAW    128
#define CONTROL_NATIVE 129

/* The interface of mj9000raw.inf, and of SBC v3.1's Zadig setup before it. */
DEFINE_GUID(GUID_MJ_RAW, 0x5C2B3F1A, 0xE9B8, 0x4BD6, 0x9D, 0x19, 0x8A, 0x28, 0x3B, 0x85, 0x72, 0x6E);

static int fail(const char *what)
{
    fprintf(stderr, "%s (error %lu)\n", what, GetLastError());
    return 1;
}

/* ---- Finding things ---------------------------------------------------- */

typedef struct {
    WCHAR service[64], inf[64], provider[128];
    DEVINST inst;
    DWORD port;
    ULONG problem;
} USB_INFO;

static int find_usb(USB_INFO *u)
{
    HDEVINFO set = SetupDiGetClassDevsW(NULL, L"USB", NULL, DIGCF_PRESENT | DIGCF_ALLCLASSES);
    SP_DEVINFO_DATA dev = { sizeof(dev) };
    DWORD i;
    int found = 0;
    if (set == INVALID_HANDLE_VALUE) return 0;
    for (i = 0; !found && SetupDiEnumDeviceInfo(set, i, &dev); i++) {
        WCHAR id[MAX_DEVICE_ID_LEN];
        DEVPROPTYPE type;
        if (!SetupDiGetDeviceInstanceIdW(set, &dev, id, ARRAYSIZE(id), NULL)) continue;
        if (_wcsnicmp(id, HWID, wcslen(HWID)) != 0) continue;
        found = 1;
        ZeroMemory(u, sizeof(*u));
        u->inst = dev.DevInst;
        SetupDiGetDevicePropertyW(set, &dev, &DEVPKEY_Device_Address, &type, (PBYTE)&u->port, sizeof(u->port), NULL, 0);
        SetupDiGetDevicePropertyW(set, &dev, &DEVPKEY_Device_Service, &type, (PBYTE)u->service, sizeof(u->service) - 2, NULL, 0);
        SetupDiGetDevicePropertyW(set, &dev, &DEVPKEY_Device_DriverInfPath, &type, (PBYTE)u->inf, sizeof(u->inf) - 2, NULL, 0);
        SetupDiGetDevicePropertyW(set, &dev, &DEVPKEY_Device_DriverProvider, &type, (PBYTE)u->provider, sizeof(u->provider) - 2, NULL, 0);
        SetupDiGetDevicePropertyW(set, &dev, &DEVPKEY_Device_ProblemCode, &type, (PBYTE)&u->problem, sizeof(u->problem), NULL, 0);
    }
    SetupDiDestroyDeviceInfoList(set);
    return found;
}

/* Opens the driver's control collection, or returns INVALID_HANDLE_VALUE. */
static HANDLE open_control(void)
{
    GUID guid;
    HDEVINFO set;
    SP_DEVICE_INTERFACE_DATA itf = { sizeof(itf) };
    DWORD i;
    HANDLE h = INVALID_HANDLE_VALUE;

    HidD_GetHidGuid(&guid);
    set = SetupDiGetClassDevsW(&guid, NULL, NULL, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (set == INVALID_HANDLE_VALUE) return h;
    for (i = 0; SetupDiEnumDeviceInterfaces(set, NULL, &guid, i, &itf); i++) {
        union { SP_DEVICE_INTERFACE_DETAIL_DATA_W d; BYTE raw[1024]; } u;
        HIDD_ATTRIBUTES attr = { sizeof(attr) };
        PHIDP_PREPARSED_DATA pre;
        HIDP_CAPS caps = {0};
        u.d.cbSize = sizeof(u.d);
        if (!SetupDiGetDeviceInterfaceDetailW(set, &itf, &u.d, sizeof(u), NULL, NULL)) continue;
        /* Ask for no access first: that never disturbs other HID devices. */
        h = CreateFileW(u.d.DevicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
        if (h == INVALID_HANDLE_VALUE) continue;
        if (HidD_GetAttributes(h, &attr) && attr.VendorID == SBC_VID && attr.ProductID == SBC_PID &&
            HidD_GetPreparsedData(h, &pre)) {
            HidP_GetCaps(pre, &caps);
            HidD_FreePreparsedData(pre);
        }
        CloseHandle(h);
        h = INVALID_HANDLE_VALUE;
        if (caps.UsagePage != 0xFF00) continue;
        h = CreateFileW(u.d.DevicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
        if (h != INVALID_HANDLE_VALUE) break;
    }
    SetupDiDestroyDeviceInfoList(set);
    return h;
}

static HANDLE need_control(void)
{
    HANDLE h = open_control();
    if (h == INVALID_HANDLE_VALUE)
        fprintf(stderr, "The controller is not running on the native driver. Check: mjctl status\n");
    return h;
}

/* Feature transfers always use a buffer of the longest feature report. */
static int feature_get(HANDLE h, UINT8 id, UINT8 *buf)
{
    ZeroMemory(buf, SBC_HID_FEATURE_MAX);
    buf[0] = id;
    return HidD_GetFeature(h, buf, SBC_HID_FEATURE_MAX);
}

static int feature_set(HANDLE h, const UINT8 *report, size_t len)
{
    UINT8 buf[SBC_HID_FEATURE_MAX] = {0};
    memcpy(buf, report, len);
    return HidD_SetFeature(h, buf, sizeof(buf));
}

static int read_state(HANDLE h, SBC_STATE *s, UINT32 *counter)
{
    UINT8 b[SBC_HID_FEATURE_MAX];
    if (!feature_get(h, SBC_HID_ID_STATUS, b)) return 0;
    if (counter) memcpy(counter, b + 5, 4);
    return sbc_parse(b + 9, SBC_USB_IN_LEN, s);
}

/* ---- Commands ---------------------------------------------------------- */

static int cmd_status(void)
{
    USB_INFO u;
    UINT8 b[SBC_HID_FEATURE_MAX];
    UINT32 c0, c1;
    SBC_STATE s;
    HANDLE h;

    if (!find_usb(&u)) { printf("Controller: not connected\n"); return 1; }
    printf("Controller: connected\n");
    printf("Driver:     %ls (%ls, service %ls)\n", u.provider, u.inf, u.service);
    if (u.problem) { printf("Problem:    Windows reports code %lu\n", u.problem); return 1; }

    if (_wcsicmp(u.service, L"WinUSB") == 0) {
        printf("Mode:       raw USB, for Steelbound, xemu passthrough and SBC v3.1\n");
        return 0;
    }
    h = open_control();
    if (h == INVALID_HANDLE_VALUE) { printf("Mode:       a different driver is in charge\n"); return 1; }
    if (!feature_get(h, SBC_HID_ID_STATUS, b)) { CloseHandle(h); return fail("Cannot read driver status"); }
    printf("Mode:       native game controller, driver %u.%u\n", b[1], b[2]);
    if (b[58] & SBC_STATUS_WANTS_PAD || b[56] & SBC_HAS_PAD)
        printf("Xbox pad:   %s\n", b[58] & SBC_STATUS_SEPARATE ? "a device of its own" : "part of the controller's driver");
    printf("Lights:     run by %s\n", b[3] ? "an application" : "the driver");
    if (read_state(h, &s, &c0)) {
        Sleep(1000);
        read_state(h, &s, &c1);
        printf("Input:      %lu reports per second\n", (unsigned long)(c1 - c0));
    } else printf("Input:      nothing received yet\n");
    CloseHandle(h);
    return 0;
}

/* Unplugs and replugs the controller, electrically. Unlike a restart through
 * Windows no program can refuse this by keeping the device open, and the XInput
 * filter does not survive being asked and refused. */
static int usb_cycle(void)
{
    GUID guid = GUID_DEVINTERFACE_USB_HUB;
    WCHAR id[MAX_DEVICE_ID_LEN], path[1024];
    USB_CYCLE_PORT_PARAMS p = {0};
    USB_INFO u;
    DEVINST hub;
    DWORD n;
    HANDLE h;
    BOOL ok;
    if (!find_usb(&u) || CM_Get_Parent(&hub, u.inst, 0) != CR_SUCCESS ||
        CM_Get_Device_IDW(hub, id, ARRAYSIZE(id), 0) != CR_SUCCESS ||
        CM_Get_Device_Interface_ListW(&guid, id, path, ARRAYSIZE(path), CM_GET_DEVICE_INTERFACE_LIST_PRESENT) != CR_SUCCESS || !*path) return 0;
    h = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
    if (h == INVALID_HANDLE_VALUE) return 0;
    p.ConnectionIndex = u.port;
    ok = DeviceIoControl(h, IOCTL_USB_HUB_CYCLE_PORT, &p, sizeof(p), &p, sizeof(p), &n, NULL);
    CloseHandle(h);
    return ok;
}

/* Without administrator rights, has the service do it. */
static int ask_service(int native)
{
    SC_HANDLE m = OpenSCManagerW(NULL, NULL, SC_MANAGER_CONNECT), s;
    SERVICE_STATUS st;
    int ok = 0;
    if (!m) return 0;
    s = OpenServiceW(m, SERVICE, SERVICE_USER_DEFINED_CONTROL);
    if (s) { ok = ControlService(s, native ? CONTROL_NATIVE : CONTROL_RAW, &st); CloseServiceHandle(s); }
    CloseServiceHandle(m);
    return ok;
}

/* A file next to this program. */
static void beside(WCHAR path[MAX_PATH], const WCHAR *file)
{
    WCHAR *slash;
    GetModuleFileNameW(NULL, path, MAX_PATH);
    slash = wcsrchr(path, L'\\');
    if (slash) wcscpy_s(slash + 1, MAX_PATH - (slash + 1 - path), file);
}

/* Windows keeps a driver it once chose for a device. If the gamepad appeared at
 * a time when ours was not there, that is the plain one, which XInput does not
 * know. Returns 1 if that had to be put right. */
static int pad_driver(void)
{
    HDEVINFO set = SetupDiGetClassDevsW(NULL, L"HID", NULL, DIGCF_PRESENT | DIGCF_ALLCLASSES);
    SP_DEVINFO_DATA dev = { sizeof(dev) };
    WCHAR inf[MAX_PATH];
    BOOL reboot, wrong = FALSE;
    DWORD i;
    if (set == INVALID_HANDLE_VALUE) return 0;
    for (i = 0; SetupDiEnumDeviceInfo(set, i, &dev); i++) {
        WCHAR ids[1024] = L"", provider[128] = L"", *id;
        DEVPROPTYPE type;
        SetupDiGetDevicePropertyW(set, &dev, &DEVPKEY_Device_HardwareIds, &type, (PBYTE)ids, sizeof(ids) - 4, NULL, 0);
        for (id = ids; *id && _wcsicmp(id, HWID_PAD); id += wcslen(id) + 1) ;
        if (!*id) continue;
        /* None yet means Windows is still busy with it, and it will get ours. */
        if (SetupDiGetDevicePropertyW(set, &dev, &DEVPKEY_Device_DriverProvider, &type, (PBYTE)provider, sizeof(provider) - 2, NULL, 0))
            wrong = wcscmp(provider, PROVIDER) != 0;
    }
    SetupDiDestroyDeviceInfoList(set);
    if (!wrong) return 0;
    beside(inf, L"mj9000pad\\mj9000pad.inf");
    return UpdateDriverForPlugAndPlayDevicesW(NULL, HWID_PAD, inf, INSTALLFLAG_FORCE | INSTALLFLAG_NONINTERACTIVE, &reboot);
}

static int cmd_switch(int native)
{
    WCHAR inf[MAX_PATH];
    BOOL reboot = FALSE;
    beside(inf, native ? L"mj9000\\mj9000.inf" : L"mj9000raw\\mj9000raw.inf");

    if (!UpdateDriverForPlugAndPlayDevicesW(NULL, HWID, inf, INSTALLFLAG_FORCE | INSTALLFLAG_NONINTERACTIVE, &reboot)) {
        DWORD e = GetLastError();
        if (e == ERROR_ACCESS_DENIED && ask_service(native)) { printf("Switching to %s mode.\n", native ? "native" : "raw USB"); return 0; }
        if (e == ERROR_ACCESS_DENIED) fprintf(stderr, "Switching drivers needs an administrator prompt.\n");
        else if (e == ERROR_NO_SUCH_DEVINST) fprintf(stderr, "The controller is not connected.\n");
        else fprintf(stderr, "Windows refused the driver (error 0x%08lX).\n", e);
        return 1;
    }
    /* "Reboot" means a program would not let go of the controller. */
    if (reboot && usb_cycle()) reboot = FALSE;
    printf("Switched to %s mode.%s\n", native ? "native" : "raw USB", reboot ? " Unplug the controller and plug it in again to finish." : "");
    return 0;
}

static int level(const char *s, UINT8 *out)
{
    char *end;
    long v = strtol(s, &end, 10);
    if (end == s || *end || v < 0 || v > SBC_LAMP_MAX) return 0;
    *out = (UINT8)v;
    return 1;
}

static int cmd_lights(int argc, char **argv)
{
    UINT8 b[SBC_HID_FEATURE_MAX], out[SBC_HID_SETTINGS_LEN], flags = 0;
    SBC_SETTINGS s;
    HANDLE h = need_control();
    int i, ok = 1, reset = 0;
    if (h == INVALID_HANDLE_VALUE) return 1;
    if (!feature_get(h, SBC_HID_ID_SETTINGS, b) || !sbc_settings_decode(b, sizeof(b), &s, &flags)) {
        CloseHandle(h);
        return fail("Cannot read light settings");
    }
    flags = 0;
    for (i = 0; i < argc && ok; i++) {
        if (!strcmp(argv[i], "game"))          s.mode = SBC_LIGHTS_GAME;
        else if (!strcmp(argv[i], "simple"))   s.mode = SBC_LIGHTS_SIMPLE;
        else if (!strcmp(argv[i], "off"))      s.mode = SBC_LIGHTS_OFF;
        else if (!strcmp(argv[i], "save"))     flags = SBC_FLAG_SAVE;
        else if (!strcmp(argv[i], "defaults")) { sbc_settings_defaults(&s); reset = 1; }
        else if (i + 1 < argc && !strcmp(argv[i], "pressed")) ok = level(argv[++i], &s.pressed);
        else if (i + 1 < argc && !strcmp(argv[i], "idle"))    ok = level(argv[++i], &s.idle);
        else if (i + 1 < argc && !strcmp(argv[i], "gear"))    ok = level(argv[++i], &s.gear);
        else if (i + 1 < argc && !strcmp(argv[i], "startup")) {
            i++;
            ok = !strcmp(argv[i], "on") || !strcmp(argv[i], "off");
            s.startup = !strcmp(argv[i], "on");
        }
        else ok = 0;
    }
    if (!ok) { CloseHandle(h); fprintf(stderr, "Usage: mjctl lights [game|simple|off] [startup on|off] [pressed 0-15] [idle 0-15] [gear 0-15] [defaults] [save]\n"); return 2; }
    if (argc) {
        sbc_settings_encode(out, &s, flags);
        if (!feature_set(h, out, sizeof(out))) { CloseHandle(h); return fail("The driver rejected the light settings"); }
    }
    if (reset) { /* and whatever Mega Jockey Panel changed */
        SBC_PROFILE f;
        UINT8 p[SBC_HID_PROFILE_LEN];
        sbc_profile_defaults(&f);
        sbc_profile_encode(p, &f, flags);
        if (!feature_set(h, p, sizeof(p))) { CloseHandle(h); return fail("The driver rejected the light profile"); }
    }
    CloseHandle(h);
    printf("Lights %s: pressed %u, idle %u, gear %u, start-up %s%s\n",
           s.mode == SBC_LIGHTS_GAME ? "game" : s.mode ? "simple" : "off", s.pressed, s.idle, s.gear, s.startup ? "on" : "off",
           flags ? " (saved)" : argc ? " (until replugged; add \"save\" to keep)" : "");
    return 0;
}

static int lamps(HANDLE h, const UINT8 usb[SBC_USB_OUT_LEN], UINT8 hold)
{
    UINT8 r[SBC_HID_LAMPS_LEN];
    DWORD n;
    r[0] = SBC_HID_ID_LAMPS;
    r[1] = hold;
    memcpy(r + 2, usb + 2, SBC_USB_OUT_LEN - 2);
    return WriteFile(h, r, sizeof(r), &n, NULL);
}

static int cmd_lightshow(void)
{
    UINT8 o[SBC_USB_OUT_LEN];
    HANDLE h = need_control();
    int i, v, ok = 1;
    if (h == INVALID_HANDLE_VALUE) return 1;
    for (i = SBC_LAMP_FIRST; ok && i <= SBC_LAMP_LAST; i++) {
        sbc_out_init(o);
        sbc_out_set_lamp(o, i, SBC_LAMP_MAX);
        ok = lamps(h, o, 10);
        Sleep(120);
    }
    for (v = 0; ok && v < 3 * 2 * SBC_LAMP_MAX; v++) { /* a third at a time: all at once is more than the driver allows */
        int up = v % (2 * SBC_LAMP_MAX);
        sbc_out_init(o);
        for (i = SBC_LAMP_FIRST; i <= SBC_LAMP_LAST; i++)
            if (i % 3 == v / (2 * SBC_LAMP_MAX)) sbc_out_set_lamp(o, i, (UINT8)(up <= SBC_LAMP_MAX ? up : 2 * SBC_LAMP_MAX - up));
        ok = lamps(h, o, 10);
        Sleep(40);
    }
    for (v = 0; ok && v < 150; v++) { /* five seconds of a wave rolling across the panel */
        sbc_out_init(o);
        for (i = SBC_LAMP_FIRST; i <= SBC_LAMP_LAST; i++) {
            double w = sin(v * 0.2 + (i - SBC_LAMP_FIRST) * 0.6) * 15.99;
            sbc_out_set_lamp(o, i, (UINT8)(w > 0 ? w : 0));
        }
        ok = lamps(h, o, 10);
        Sleep(33);
    }
    sbc_out_init(o);
    if (ok) ok = lamps(h, o, SBC_HOLD_RELEASE);
    CloseHandle(h);
    return ok ? 0 : fail("The driver rejected a light update");
}

/* Reports for outputs are as long as the longest one. */
static int output(HANDLE h, const UINT8 *report, size_t len)
{
    UINT8 b[SBC_HID_LAMPS_LEN] = {0};
    DWORD n;
    memcpy(b, report, len);
    return WriteFile(h, b, sizeof(b), &n, NULL);
}

static const char *const gear_names[7] = { "Gear R", "Gear N", "Gear 1", "Gear 2", "Gear 3", "Gear 4", "Gear 5" };

/* mjctl light "Comm 1,Comm 2" 15 blink 5: single lamps, on top of everything else. */
static int cmd_light(int argc, char **argv)
{
    UINT8 r[SBC_HID_LIGHT_LEN] = { SBC_HID_ID_LIGHT, 30, SBC_LAMP_MAX };
    UINT64 lamps = 0;
    HANDLE h;
    char *name, *next;
    int i, ok;
    if (argc < 1) goto usage;
    if (!_stricmp(argv[0], "names")) {
        for (i = 0; i < SBC_LAMP_BUTTONS; i++) printf("%s\n", sbc_button_names[SBC_BTN_EJECT + i]);
        for (i = 0; i < 7; i++) printf("%s\n", gear_names[i]);
        return 0;
    }
    for (name = strtok_s(argv[0], ",", &next); name; name = strtok_s(NULL, ",", &next)) {
        UINT64 found = 0;
        while (*name == ' ') name++;
        for (i = 0; i < SBC_LAMP_BUTTONS; i++) if (!_stricmp(name, sbc_button_names[SBC_BTN_EJECT + i])) found = 1ULL << i;
        for (i = 0; i < 7; i++) if (!_stricmp(name, gear_names[i])) found = 1ULL << (SBC_LAMP_GEAR_R - SBC_LAMP_FIRST + i);
        if (!_stricmp(name, "all")) found = (1ULL << SBC_PANEL_LAMPS) - 1;
        if (!found) { fprintf(stderr, "There is no light called \"%s\". Their names: mjctl light names\n", name); return 2; }
        lamps |= found;
    }
    for (i = 1; i < argc; i++) {
        char *end;
        double v = strtod(argv[i], &end);
        if (!_stricmp(argv[i], "blink"))        r[2] = (UINT8)((r[2] & 15) | SBC_GUEST_BLINK << 4);
        else if (!_stricmp(argv[i], "pulse"))   r[2] = (UINT8)((r[2] & 15) | SBC_GUEST_PULSE << 4);
        else if (!_stricmp(argv[i], "forever")) r[1] = SBC_HOLD_FOREVER;
        else if (!_stricmp(argv[i], "release")) r[1] = SBC_HOLD_RELEASE;
        else if (end != argv[i] && !_stricmp(end, "s") && v >= 0.1 && v <= 25) r[1] = (UINT8)(v * 10 + 0.5);
        else if (level(argv[i], &r[2])) ;
        else goto usage;
    }
    for (i = 0; i < 5; i++) r[3 + i] = (UINT8)(lamps >> 8 * i);
    h = need_control();
    if (h == INVALID_HANDLE_VALUE) return 1;
    ok = output(h, r, sizeof(r));
    CloseHandle(h);
    return ok ? 0 : fail("The driver rejected the light");
usage:
    fprintf(stderr, "Usage: mjctl light NAMES [0-15] [blink|pulse] [SECONDSs|forever|release]\n"
                    "       mjctl light names\n"
                    "Example: mjctl light \"Comm 1,Comm 2\" 15 blink 5s\n");
    return 2;
}

static int cmd_play(int argc, char **argv)
{
    static const char *const names[SBC_WAVE_COUNT] = { "title", "flicker", "radar", "alarm", "ammo", "own" };
    UINT8 r[SBC_HID_PLAY_LEN] = { SBC_HID_ID_PLAY, 30, 0 };
    HANDLE h;
    int i, found = 0, ok;
    if (argc >= 1) {
        for (i = 0; i < SBC_WAVE_COUNT; i++) if (!_stricmp(argv[0], names[i])) { r[2] = (UINT8)i; found = 1; }
        if (!_stricmp(argv[0], "stop")) { r[1] = SBC_HOLD_RELEASE; found = 1; }
    }
    if (argc >= 2) { double v = atof(argv[1]); if (v < 0.1 || v > 25) found = 0; else r[1] = (UINT8)(v * 10 + 0.5); }
    if (!found) { fprintf(stderr, "Usage: mjctl play title|flicker|radar|alarm|ammo|own|stop [seconds, up to 25]\n"); return 2; }
    h = need_control();
    if (h == INVALID_HANDLE_VALUE) return 1;
    ok = output(h, r, sizeof(r));
    CloseHandle(h);
    return ok ? 0 : fail("The driver rejected the light show");
}

static int cmd_monitor(void)
{
    SBC_STATE s, last = {0};
    int first = 1, i;
    HANDLE h = need_control();
    if (h == INVALID_HANDLE_VALUE) return 1;
    printf("Move or press anything. Press any key here to stop.\n");
    while (!_kbhit()) {
        if (!read_state(h, &s, NULL)) { CloseHandle(h); return fail("Lost the controller"); }
        for (i = 0; !first && i < SBC_BTN_COUNT; i++)
            if ((s.buttons ^ last.buttons) >> i & 1)
                printf("button %2d  %-26s %s\n", i + 1, sbc_button_names[i], s.buttons >> i & 1 ? "ON" : "off");
        for (i = 0; !first && i < SBC_AXIS_COUNT; i++)
            if (abs((int)s.axis[i] - (int)last.axis[i]) >= 0x0800) printf("axis       %-26s %5u\n", sbc_axis_names[i], s.axis[i]);
            else s.axis[i] = last.axis[i];
        if (first || s.tuner != last.tuner) printf("tuner      %u\n", s.tuner);
        if (first || s.gear != last.gear) {
            if (s.gear >= 1)      printf("gear       %d\n", s.gear);
            else if (s.gear == 0) printf("gear       (between)\n");
            else                  printf("gear       %s\n", s.gear == SBC_GEAR_N ? "N" : "R");
        }
        last = s;
        first = 0;
        Sleep(5);
    }
    (void)_getch();
    CloseHandle(h);
    return 0;
}

static int cmd_calibrate(int reset)
{
    UINT8 b[SBC_HID_FEATURE_MAX], flags;
    SBC_AXIS_CAL cal[SBC_AXIS_COUNT];
    SBC_TRACK t[SBC_AXIS_COUNT];
    HANDLE h = need_control();
    int i, ok, done = 0, kept = 0;
    if (h == INVALID_HANDLE_VALUE) return 1;
    if (reset) sbc_cal_defaults(cal);
    else {
        UINT32 now, last = 0;
        SBC_STATE s;
        if (!feature_get(h, SBC_HID_ID_CAL, b) || !sbc_cal_decode(b, sizeof(b), cal, &flags)) { CloseHandle(h); return fail("Cannot read calibration"); }
        printf("Move every control to each of its edges and let go, in any order:\n"
               "  rotation lever      left, let go, right, let go\n"
               "  sight thumbstick    left, right, up, down, letting go each time\n"
               "  pedals              press fully, let go\n"
               "  aiming lever        to all four edges; it stays where you leave it\n\n"
               "Each one is ticked off here when it has been measured.\n\n");
        sbc_track_init(t);
        while (!_kbhit()) {
            if (!read_state(h, &s, &now)) { CloseHandle(h); return fail("Lost the controller"); }
            if (now != last) sbc_track_feed(t, &s, last ? now - last : 1);
            last = now;
            for (i = 0; i < SBC_AXIS_COUNT; i++) {
                if (done >> i & 1 || !sbc_track_done(&t[i], i)) continue;
                done |= 1 << i;
                printf("  [x] %s\n", sbc_axis_names[i]);
                if (done == (1 << SBC_AXIS_COUNT) - 1) printf("\nAll measured. Press a key to save.\n");
            }
            Sleep(3);
        }
        (void)_getch();
        printf("\n");
        for (i = 0; i < SBC_AXIS_COUNT; i++) {
            /* Stopped early: use what is complete and leave the rest alone. */
            if (done >> i & 1 && sbc_track_result(&t[i], i, &cal[i]))
                printf("%-13s %5u to %5u, centre %5u, deadzone %u\n", sbc_axis_names[i],
                       cal[i].min, cal[i].max, cal[i].center, cal[i].deadzone);
            else { kept++; printf("%-13s not measured, left as it was\n", sbc_axis_names[i]); }
        }
        if (kept == SBC_AXIS_COUNT) { CloseHandle(h); printf("Nothing to save.\n"); return 1; }
    }
    sbc_cal_encode(b, cal, SBC_FLAG_SAVE);
    ok = feature_set(h, b, sizeof(b));
    CloseHandle(h);
    if (!ok) return fail("The driver could not save the calibration");
    printf(reset ? "Calibration reset.\n" : "Calibration saved.\n");
    return 0;
}

/* ---- Service ------------------------------------------------------------ */
/* Does what needs rights an ordinary program lacks: switches mode when the combo
 * is held or a program asks, and restarts the controller when the controls page
 * adds or removes a virtual keyboard or gamepad. */

static SERVICE_STATUS_HANDLE g_status;
static HANDLE g_wake;
static volatile LONG g_stop, g_ask; /* g_ask: CONTROL_RAW, CONTROL_NATIVE or 0 */

static void service_state(DWORD state)
{
    SERVICE_STATUS s = { SERVICE_WIN32_OWN_PROCESS };
    s.dwCurrentState = state;
    s.dwControlsAccepted = state == SERVICE_RUNNING ? SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN : 0;
    SetServiceStatus(g_status, &s);
}

static DWORD WINAPI service_control(DWORD code, DWORD type, LPVOID data, LPVOID context)
{
    (void)type; (void)data; (void)context;
    if (code == SERVICE_CONTROL_STOP || code == SERVICE_CONTROL_SHUTDOWN) {
        service_state(SERVICE_STOP_PENDING);
        InterlockedExchange(&g_stop, 1);
    } else if (code == CONTROL_RAW || code == CONTROL_NATIVE) InterlockedExchange(&g_ask, (LONG)code);
    else return code == SERVICE_CONTROL_INTERROGATE ? NO_ERROR : ERROR_CALL_NOT_IMPLEMENTED;
    SetEvent(g_wake);
    return NO_ERROR;
}

/* May we look at the controller now? These programs want it for themselves, and
 * open it as they start or as a game in them does: stay out of the way entirely
 * for a while then. Later they either have it open, and we cannot, or only sit
 * there, such as Steelbound's launcher. Then look half as often. */
static int raw_may_look(int tick)
{
    static const WCHAR *const names[] = { L"xemu", L"steelbound", L"sb_ldr", L"sbc" };
    PROCESSENTRY32W e = { sizeof(e) };
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    int found = 0, starting = 0, i;
    ULARGE_INTEGER now, born;
    if (snap == INVALID_HANDLE_VALUE) return 0;
    GetSystemTimeAsFileTime((FILETIME *)&now);
    if (Process32FirstW(snap, &e)) do {
        _wcslwr_s(e.szExeFile, ARRAYSIZE(e.szExeFile));
        for (i = 0; i < ARRAYSIZE(names); i++) if (wcsstr(e.szExeFile, names[i])) {
            FILETIME end, kernel, user;
            HANDLE p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, e.th32ProcessID);
            found = 1;
            /* The clock may have been set back: then now is before born, a huge age. */
            if (!p || !GetProcessTimes(p, (FILETIME *)&born, &end, &kernel, &user) || now.QuadPart - born.QuadPart < 10 * 10000000ULL) starting = 1;
            if (p) CloseHandle(p);
            break;
        }
    } while (Process32NextW(snap, &e));
    CloseHandle(snap);
    return !starting && (!found || tick % 4 == 0);
}

/* In raw mode there is no driver of ours to watch for the combo, so look at the
 * controller now and then. Only one program can have it open: if that is not us,
 * this fails at once, and otherwise lets go again within a few milliseconds.
 * Returns 1 when the combo has been held long enough. */
static int raw_combo(SBC_COMBO_WATCH *w, UINT64 combo, int tick)
{
    WCHAR path[1024] = L"";
    WINUSB_INTERFACE_HANDLE usb;
    USB_INTERFACE_DESCRIPTOR d;
    ULONG timeout = 50, wrote;
    UCHAR in = 0, out = 0, i, lamps[SBC_USB_OUT_LEN], sent[SBC_USB_OUT_LEN];
    SBC_GUARD guard;
    HANDLE h;
    int held = 0;

    if (CM_Get_Device_Interface_ListW((LPGUID)&GUID_MJ_RAW, NULL, path, ARRAYSIZE(path), CM_GET_DEVICE_INTERFACE_LIST_PRESENT) != CR_SUCCESS || !*path) return 0;
    if (!raw_may_look(tick)) return 0;
    h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, NULL);
    if (h == INVALID_HANDLE_VALUE) return 0;
    if (WinUsb_Initialize(h, &usb)) {
        if (WinUsb_QueryInterfaceSettings(usb, 0, &d))
            for (i = 0; i < d.bNumEndpoints; i++) {
                WINUSB_PIPE_INFORMATION p;
                if (WinUsb_QueryPipe(usb, 0, i, &p) && p.PipeType == UsbdPipeTypeInterrupt && USB_ENDPOINT_DIRECTION_IN(p.PipeId)) in = p.PipeId;
                else if (p.PipeType == UsbdPipeTypeInterrupt) out = p.PipeId;
            }
        if (in && WinUsb_SetPipePolicy(usb, in, PIPE_TRANSFER_TIMEOUT, sizeof(timeout), &timeout)) {
            if (out) WinUsb_SetPipePolicy(usb, out, PIPE_TRANSFER_TIMEOUT, sizeof(timeout), &timeout);
            sbc_out_init(sent);
            ZeroMemory(&guard, sizeof(guard));
            for (;;) {
                UCHAR raw[64];
                ULONG n = 0;
                SBC_STATE s;
                if (!WinUsb_ReadPipe(usb, in, raw, sizeof(raw), &n, NULL) || !sbc_parse(raw, n, &s)) break;
                held = sbc_combo_feed(w, combo, s.buttons);
                if (held || !w->held) break;
                /* The same blinking as in the other mode. */
                sbc_out_init(lamps);
                sbc_combo_lamps(w, combo, lamps);
                sbc_out_guard(&guard, lamps, 0, SBC_KIND_USUAL);
                if (out && memcmp(lamps, sent, sizeof(lamps)) != 0 && WinUsb_WritePipe(usb, out, lamps, sizeof(lamps), &wrote, NULL)) memcpy(sent, lamps, sizeof(sent));
            }
            sbc_out_init(lamps);
            if (out && memcmp(lamps, sent, sizeof(lamps)) != 0) WinUsb_WritePipe(usb, out, lamps, sizeof(lamps), &wrote, NULL);
        }
        WinUsb_Free(usb);
    }
    CloseHandle(h);
    return held;
}

/* The combo, 0 if off. In raw mode nobody else knows it, so it is kept here. */
#define SERVICE_KEY L"SYSTEM\\CurrentControlSet\\Services\\MegaJockeySwitch\\Parameters"
static UINT64 combo_load(void)
{
    UINT64 v = SBC_COMBO;
    DWORD n = sizeof(v);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, SERVICE_KEY, L"Combo", RRF_RT_REG_QWORD, NULL, &v, &n) != ERROR_SUCCESS) return SBC_COMBO;
    return v & ~SBC_COMBO_ALLOWED || (v && !(v & (v - 1))) ? SBC_COMBO : v;
}

static void combo_save(UINT64 v)
{
    RegSetKeyValueW(HKEY_LOCAL_MACHINE, SERVICE_KEY, L"Combo", REG_QWORD, &v, sizeof(v));
}

static DWORD param_get(const WCHAR *name)
{
    DWORD v = 0, n = sizeof(v);
    return RegGetValueW(HKEY_LOCAL_MACHINE, SERVICE_KEY, name, RRF_RT_REG_DWORD, NULL, &v, &n) == ERROR_SUCCESS ? v : 0;
}

/* On the disk before this returns, not merely some time later. */
static int param_set(const WCHAR *name, DWORD v)
{
    HKEY key;
    LSTATUS e = RegCreateKeyExW(HKEY_LOCAL_MACHINE, SERVICE_KEY, 0, NULL, 0, KEY_SET_VALUE, NULL, &key, NULL);
    if (e == ERROR_SUCCESS) {
        e = RegSetValueExW(key, name, 0, REG_DWORD, (const BYTE *)&v, sizeof(v));
        if (e == ERROR_SUCCESS) e = RegFlushKey(key);
        RegCloseKey(key);
    }
    return e == ERROR_SUCCESS;
}

/* The gamepad as a device of its own (see vpad.h) involves a driver of Windows'
 * that is not ours to vouch for. So "PadStarting" is set while a new one settles.
 * If that is still there when the service starts, the PC went down meanwhile:
 * from then on the gamepad is part of the controller again, as it used to be. */
#define SETTLED 20000 /* ms */
static ULONGLONG g_pad_since, g_main_seen;
static int g_pad_new;

static void pad_settled(void)
{
    if (g_pad_new) param_set(L"PadStarting", 0);
    g_pad_new = 0;
}

static void pad_end(void)
{
    vpad_stop();
    pad_settled();
}

static void pad_give_up(void)
{
    param_set(L"SeparatePad", 0);
    pad_end();
}

/* Creates or removes the gamepad as needed. here: the controller has just answered
 * with these modes. Returns 1 if the controller has to restart to learn of a change. */
static int pad_tend(int here, UINT8 modes, UINT8 devices)
{
    static int again;
    ULONGLONG now = GetTickCount64();
    int separate = param_get(L"SeparatePad") != 0;
    if (here) g_main_seen = now;
    if (g_pad_new && now - g_pad_since > SETTLED) { pad_settled(); again = 0; }
    /* Its first installation may have gone wrong, or have found only Windows' plain
     * gamepad driver, from a time when ours was not there. The next round creates it anew. */
    if (g_pad_new && vpad_running() && again < 3 && (vpad_stale() || pad_driver())) { again++; vpad_stop(); return 0; }
    if (vpad_running() && (!separate || (here && !(modes & SBC_STATUS_WANTS_PAD)) || now - g_main_seen > 4000)) pad_end();
    if (!here) return 0;
    if (separate != ((modes & SBC_STATUS_SEPARATE) != 0)) return separate ? (devices & SBC_HAS_PAD) != 0 : (modes & SBC_STATUS_WANTS_PAD) != 0;
    if (!separate || !(modes & SBC_STATUS_WANTS_PAD) || vpad_running()) return 0;
    if (!param_set(L"PadStarting", 1)) return 0;
    g_pad_new = 1;
    g_pad_since = now;
    if (FAILED(vpad_start())) { pad_give_up(); return 1; }
    return 0;
}

static void service_loop(void)
{
    SBC_COMBO_WATCH watch = {0};
    UINT64 combo = combo_load();
    UINT8 b[SBC_HID_FEATURE_MAX], combos = 0;
    int known = 0, tick = 0, repairs = 0;
    ULONGLONG repaired = 0;
    if (param_get(L"PadStarting")) { param_set(L"SeparatePad", 0); param_set(L"PadStarting", 0); }
    while (!g_stop) {
        LONG ask = InterlockedExchange(&g_ask, 0);
        HANDLE h;
        if (repairs && !repaired) repaired = GetTickCount64();
        if (repairs && GetTickCount64() - repaired > 600000) { repairs = 0; repaired = 0; } /* that worked out */
        if (ask) { cmd_switch(ask == CONTROL_NATIVE); ZeroMemory(&watch, sizeof(watch)); known = 0; continue; }

        /* Opened anew each time: a handle kept open would keep Windows from
         * stopping the device when somebody wants to. */
        h = open_control();
        if (h != INVALID_HANDLE_VALUE) {
            int ok = feature_get(h, SBC_HID_ID_STATUS, b);
            UINT8 set[SBC_HID_FEATURE_MAX], flags;
            SBC_SETTINGS s;
            if (ok && feature_get(h, SBC_HID_ID_SETTINGS, set) && sbc_settings_decode(set, sizeof(set), &s, &flags) && combo != (s.nocombo ? 0 : s.combo))
                combo_save(combo = s.nocombo ? 0 : s.combo);
            CloseHandle(h);
            if (ok && b[57]) {
                Sleep(150); /* long enough for "nothing pressed" to reach Windows */
                usb_cycle();
                known = 0;
                WaitForSingleObject(g_wake, 1500);
                continue;
            }
            if (ok && pad_tend(1, b[58], b[56]) && repairs < 2) {
                repairs++;
                usb_cycle();
                known = 0;
                WaitForSingleObject(g_wake, 1500);
                continue;
            }
            /* Never more than twice: restarting for ever would be worse. */
            if (ok && !known && b[56] & SBC_HAS_PAD && repairs < 2 && pad_driver()) {
                repairs++;
                usb_cycle(); /* see there */
                WaitForSingleObject(g_wake, 1500);
                continue;
            }
            if (ok && known && b[55] != combos) { cmd_switch(0); ZeroMemory(&watch, sizeof(watch)); known = 0; continue; }
            if (ok) { combos = b[55]; known = 1; }
        } else {
            known = 0;
            pad_tend(0, 0, 0);
            if (++tick % 2 == 0 && combo && raw_combo(&watch, combo, tick)) { cmd_switch(1); continue; }
        }
        WaitForSingleObject(g_wake, 250);
    }
    pad_end();
}

static void WINAPI service_main(DWORD argc, LPWSTR *argv)
{
    (void)argc; (void)argv;
    g_wake = CreateEventW(NULL, FALSE, FALSE, NULL);
    g_status = RegisterServiceCtrlHandlerExW(SERVICE, service_control, NULL);
    if (!g_status || !g_wake) return;
    service_state(SERVICE_RUNNING);
    service_loop();
    service_state(SERVICE_STOPPED);
}

/* Tries the separate Xbox controller for a while: nothing stays behind. Not in
 * the help, since the service does this by itself. */
static int cmd_testpad(int seconds)
{
    HRESULT hr = vpad_start();
    if (FAILED(hr)) { fprintf(stderr, "Could not create the gamepad (error 0x%08lX).\n", (unsigned long)hr); return 1; }
    printf("created\n"); fflush(stdout);
    Sleep(seconds * 1000);
    vpad_stop();
    printf("gone\n");
    return 0;
}

/* mjctl pad separate|builtin */
static int cmd_pad(const char *how)
{
    int separate = !strcmp(how, "separate");
    if (!separate && strcmp(how, "builtin") != 0) { fprintf(stderr, "Usage: mjctl pad separate|builtin\n"); return 2; }
    if (!param_set(L"SeparatePad", separate)) { fprintf(stderr, "This needs an administrator prompt.\n"); return 1; }
    usb_cycle(); /* the driver reads it when it starts */
    printf("The Xbox controller is now %s.\n", separate ? "a device of its own" : "part of the controller's own driver; some programs will list it twice");
    return 0;
}

static int cmd_service(void)
{
    static const SERVICE_TABLE_ENTRYW table[] = { { SERVICE, service_main }, { NULL, NULL } };
    if (StartServiceCtrlDispatcherW(table)) return 0;
    fprintf(stderr, "Windows starts this by itself, as the service %ls.\n", SERVICE);
    return 1;
}

int main(int argc, char **argv)
{
    const char *c = argc > 1 ? argv[1] : "";
    if (!strcmp(c, "status"))    return cmd_status();
    if (!strcmp(c, "native"))    return cmd_switch(1);
    if (!strcmp(c, "raw"))       return cmd_switch(0);
    if (!strcmp(c, "service"))   return cmd_service();
    if (!strcmp(c, "pad"))       return cmd_pad(argc > 2 ? argv[2] : "");
    if (!strcmp(c, "testpad"))   return cmd_testpad(argc > 2 ? atoi(argv[2]) : 10);
    if (!strcmp(c, "restart"))   { if (usb_cycle()) return 0; return fail("Could not restart the controller"); }
    if (!strcmp(c, "lights"))    return cmd_lights(argc - 2, argv + 2);
    if (!strcmp(c, "lightshow")) return cmd_lightshow();
    if (!strcmp(c, "light"))     return cmd_light(argc - 2, argv + 2);
    if (!strcmp(c, "play"))      return cmd_play(argc - 2, argv + 2);
    if (!strcmp(c, "monitor"))   return cmd_monitor();
    if (!strcmp(c, "calibrate")) return cmd_calibrate(argc > 2 && !strcmp(argv[2], "reset"));
    printf("Mega Jockey 9000 driver control\n\n"
           "  mjctl status             what the controller is running on\n"
           "  mjctl native             be a Windows game controller\n"
           "  mjctl raw                be raw USB for Steelbound, xemu, SBC v3.1\n"
           "  mjctl restart            unplug and replug the controller, electrically (administrator)\n"
           "  mjctl pad separate|builtin   how games get the Xbox controller; builtin is the old way,\n"
           "                           should the separate one ever cause trouble (administrator)\n"
           "  mjctl monitor            print controls as they move\n"
           "  mjctl calibrate [reset]  measure and save each axis's travel\n"
           "  mjctl lights [game|simple|off] [startup on|off] [pressed 0-15] [idle 0-15]\n"
           "               [gear 0-15] [defaults] [save]\n"
           "  mjctl lightshow          try every lamp\n"
           "  mjctl light NAMES [0-15] [blink|pulse] [SECONDSs|forever|release]\n"
           "                           light some lamps on top of the rest: \"Comm 1,Comm 2\" 15 blink 5s\n"
           "  mjctl play SHOW [seconds]  title, flicker, radar, alarm, ammo, own, or stop\n");
    return *c ? 2 : 0;
}
