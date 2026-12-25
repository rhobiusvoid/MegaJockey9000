/*
 * Mega Jockey 9000 driver: user-mode (UMDF 2) HID minidriver.
 *
 *   hidclass.sys -> mshidumdf.sys -> WUDFRd.sys ~~> WUDFHost.exe: this DLL -> USB
 *
 * mshidumdf and WUDFRd ship with Windows and are signed by Microsoft; nothing
 * of ours runs in the kernel. The driver keeps a continuous read going on the
 * controller's interrupt pipe, turns each packet into a HID joystick report and
 * runs the panel lights. All protocol knowledge lives in ../core/sbc.c.
 */
#define WIN32_NO_STATUS /* wdf.h brings the full set from ntstatus.h */
#include <windows.h>
#undef WIN32_NO_STATUS
#include <wdf.h>
#include <usb.h>
#include <wdfusb.h>
#include <hidport.h>
#include "../core/sbc.h"
#include "feed.h"

#define REG_SETTINGS    L"Settings"
#define REG_CALIBRATION L"Calibration"
#define REG_PROFILE     L"LightProfile"
#define REG_MAP         L"Controls"
#define REG_LAYER       L"SecondControls"
#define REG_MACROS      L"Macros"
#define REG_CURVES      L"Curves"
#define REG_SHOW        L"LightShow"

typedef struct {
    WDFQUEUE     ReadQueue;     /* pending IOCTL_HID_READ_REPORT requests     */
    WDFUSBDEVICE Usb;
    WDFUSBPIPE   InPipe, OutPipe;
    WDFREQUEST   LampRequest;   /* the one reusable interrupt OUT write       */
    WDFMEMORY    LampMemory;

    /* Everything below is guarded by Lock. */
    WDFSPINLOCK  Lock;
    SBC_SETTINGS Settings;
    SBC_PROFILE  Profile;
    SBC_PANEL    Panel;
    SBC_AXIS_CAL Cal[SBC_AXIS_COUNT];
    SBC_STATE    State;
    BOOLEAN      HaveState;
    UINT8        Raw[SBC_USB_IN_LEN];
    UINT32       Counter;
    SBC_CONTROLS Controls;
    SBC_MAPPER   Mapper;
    UINT8        Devices;       /* SBC_HAS_* that Windows has been told about */
    BOOLEAN      PadSeparate;   /* the gamepad is a device of its own, see pad.c */
    FEED         Feed;          /* and gets its state through this            */
    BOOLEAN      NeedsRestart;  /* the map needs other devices                */
    UINT16       LetGo;         /* reports left to send nothing pressed       */
    SBC_REPORTS  Reports;
    SBC_MOUSE    Mouse;         /* moved since the last mouse report          */
    UINT8        Fresh;         /* SBC_HAS_* whose report hidclass has not had */
    SBC_GUEST    Guest;
    SBC_COMBO_WATCH Combo;
    UINT8        ComboCount;    /* times it was completed; mjctl's service acts */
    UINT8        AppLamps[SBC_USB_OUT_LEN];
    BOOLEAN      AppOwnsLamps;
    ULONGLONG    AppUntil;      /* tick deadline, or MAXULONGLONG             */
    SBC_GUARD    Guard;
    UINT8        LampsWanted[SBC_USB_OUT_LEN];
    UINT8        LampsSent[SBC_USB_OUT_LEN];
    BOOLEAN      LampsKnown;    /* LampsSent reflects the hardware            */
    BOOLEAN      LampBusy, Running;
} DEVICE_CONTEXT;
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, Ctx)

DRIVER_INITIALIZE                        DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD                EvtDeviceAdd;
EVT_WDF_DEVICE_PREPARE_HARDWARE          EvtPrepareHardware;
EVT_WDF_DEVICE_D0_ENTRY                  EvtD0Entry;
EVT_WDF_DEVICE_D0_EXIT                   EvtD0Exit;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL       EvtIoctl;
EVT_WDF_USB_READER_COMPLETION_ROUTINE    EvtUsbRead;
EVT_WDF_USB_READERS_FAILED               EvtUsbReadersFailed;
EVT_WDF_REQUEST_COMPLETION_ROUTINE       EvtLampsWritten;

/* ---- Lights ------------------------------------------------------------ */

/* Starts a lamp write if the panel is out of date and none is in flight.
 * Changes made meanwhile are coalesced: completion calls back in here. */
static void LampsKick(DEVICE_CONTEXT *c)
{
    WDF_REQUEST_REUSE_PARAMS reuse;
    BOOLEAN send = FALSE;
    NTSTATUS status;

    WdfSpinLockAcquire(c->Lock);
    if (c->Running && !c->LampBusy &&
        (!c->LampsKnown || memcmp(c->LampsWanted, c->LampsSent, SBC_USB_OUT_LEN) != 0)) {
        memcpy(c->LampsSent, c->LampsWanted, SBC_USB_OUT_LEN);
        memcpy(WdfMemoryGetBuffer(c->LampMemory, NULL), c->LampsSent, SBC_USB_OUT_LEN);
        c->LampsKnown = TRUE;
        c->LampBusy = send = TRUE;
    }
    WdfSpinLockRelease(c->Lock);
    if (!send) return;

    WDF_REQUEST_REUSE_PARAMS_INIT(&reuse, WDF_REQUEST_REUSE_NO_FLAGS, STATUS_SUCCESS);
    WdfRequestReuse(c->LampRequest, &reuse);
    status = WdfUsbTargetPipeFormatRequestForWrite(c->OutPipe, c->LampRequest, c->LampMemory, NULL);
    if (NT_SUCCESS(status)) {
        WdfRequestSetCompletionRoutine(c->LampRequest, EvtLampsWritten, c);
        if (WdfRequestSend(c->LampRequest, WdfUsbTargetPipeGetIoTarget(c->OutPipe), WDF_NO_SEND_OPTIONS))
            return;
    }
    /* Not sent. The next input report, 4 ms away, tries again. */
    WdfSpinLockAcquire(c->Lock);
    c->LampBusy = FALSE;
    c->LampsKnown = FALSE;
    WdfSpinLockRelease(c->Lock);
}

void EvtLampsWritten(WDFREQUEST Request, WDFIOTARGET Target,
                     PWDF_REQUEST_COMPLETION_PARAMS Params, WDFCONTEXT Context)
{
    DEVICE_CONTEXT *c = Context;
    BOOLEAN ok = NT_SUCCESS(Params->IoStatus.Status);
    UNREFERENCED_PARAMETER(Request);
    UNREFERENCED_PARAMETER(Target);

    WdfSpinLockAcquire(c->Lock);
    c->LampBusy = FALSE;
    if (!ok) c->LampsKnown = FALSE;
    WdfSpinLockRelease(c->Lock);
    /* After a failure wait for the next input report instead of spinning. */
    if (ok) LampsKick(c);
}

/* Lock held. Once per USB report and nowhere else: the guard fades by that clock. */
static void LampsCompute(DEVICE_CONTEXT *c)
{
    if (c->AppOwnsLamps && GetTickCount64() >= c->AppUntil) c->AppOwnsLamps = FALSE;
    if (c->AppOwnsLamps)   memcpy(c->LampsWanted, c->AppLamps, SBC_USB_OUT_LEN);
    else if (c->HaveState) sbc_out_auto(c->LampsWanted, &c->State, &c->Panel, &c->Profile, &c->Settings);
    sbc_guest_lamps(&c->Guest, &c->Profile, c->LampsWanted);
    sbc_combo_lamps(&c->Combo, c->Settings.combo, c->LampsWanted);
    /* Last: whoever wants the lamps, only a few may be lit at once. Buttons held down and
     * lamps a game asks for go first. Button b has lamp b + 1, as counted from Eject. */
    sbc_out_guard(&c->Guard, c->LampsWanted, sbc_guest_holds(&c->Guest) |
                  (c->State.buttons >> SBC_BTN_EJECT & ((1ULL << SBC_LAMP_BUTTONS) - 1)),
                  c->AppOwnsLamps ? SBC_KIND_USUAL : sbc_out_kind(&c->Panel, &c->Profile, &c->Settings, &c->Guest));
}

/* ---- The gamepad as a device of its own --------------------------------- */

/* Decided by mjctl's service: it creates that device, and falls back to one built
 * into ours should it ever give trouble. */
static BOOLEAN PadIsSeparate(void)
{
    DWORD v = 0, n = sizeof(v);
    return RegGetValueW(HKEY_LOCAL_MACHINE, L"SYSTEM\\CurrentControlSet\\Services\\MegaJockeySwitch\\Parameters",
                        L"SeparatePad", RRF_RT_REG_DWORD, NULL, &v, &n) == ERROR_SUCCESS && v;
}

/* What Windows has to be told about in our own descriptor. */
static UINT8 OwnDevices(const DEVICE_CONTEXT *c)
{
    return sbc_map_devices(&c->Controls) & ~(c->PadSeparate ? SBC_HAS_PAD : 0);
}

/* Lock held. */
static void PadFeed(DEVICE_CONTEXT *c, const SBC_REPORTS *r, BOOLEAN fresh)
{
    if (!c->PadSeparate || !(sbc_map_devices(&c->Controls) & SBC_HAS_PAD)) return;
    if (!c->Feed.data && (c->Counter % 50 || !feed_open(&c->Feed, 1))) return;
    if (fresh) feed_write(&c->Feed, r->pad);
}

/* ---- Input ------------------------------------------------------------- */

static void CompleteWith(WDFREQUEST Request, const void *data, size_t len)
{
    WDFMEMORY mem;
    size_t cap = 0;
    NTSTATUS status = WdfRequestRetrieveOutputMemory(Request, &mem);
    if (NT_SUCCESS(status)) {
        WdfMemoryGetBuffer(mem, &cap);
        status = cap < len ? STATUS_BUFFER_TOO_SMALL
                           : WdfMemoryCopyFromBuffer(mem, 0, (PVOID)data, len);
    }
    WdfRequestCompleteWithInformation(Request, status, NT_SUCCESS(status) ? len : 0);
}

/* Hands fresh reports to waiting reads, for as long as there are both. */
static void InputDeliver(DEVICE_CONTEXT *c)
{
    for (;;) {
        UINT8 report[SBC_HID_INPUT_LEN]; /* the longest */
        WDFREQUEST request = NULL;
        size_t len = 0;

        WdfSpinLockAcquire(c->Lock);
        if (c->Fresh && NT_SUCCESS(WdfIoQueueRetrieveNextRequest(c->ReadQueue, &request))) {
            if (c->Fresh & SBC_HAS_MOUSE) {
                sbc_mouse_take(&c->Mouse, report);
                len = SBC_HID_MOUSE_LEN;
                if (!c->Mouse.x && !c->Mouse.y && !c->Mouse.wheel && !c->Mouse.pan) c->Fresh &= ~SBC_HAS_MOUSE;
            }
            else if (c->Fresh & SBC_HAS_POINTER) { memcpy(report, c->Reports.pointer, len = SBC_HID_POINTER_LEN); c->Fresh &= ~SBC_HAS_POINTER; }
            else if (c->Fresh & SBC_HAS_KEY) { memcpy(report, c->Reports.keys, len = SBC_HID_KEYS_LEN); c->Fresh &= ~SBC_HAS_KEY; }
            else if (c->Fresh & SBC_HAS_PAD) { memcpy(report, c->Reports.pad, len = SBC_HID_PAD_LEN); c->Fresh &= ~SBC_HAS_PAD; }
            else                             { memcpy(report, c->Reports.joy, len = SBC_HID_INPUT_LEN); c->Fresh = 0; }
        }
        WdfSpinLockRelease(c->Lock);
        if (!request) return;
        CompleteWith(request, report, len);
    }
}

/* Lock held. A mouse only reports movement, and none of it twice. */
static void MouseFeed(DEVICE_CONTEXT *c, const SBC_REPORTS *r)
{
    if (r->mouse.x || r->mouse.y || r->mouse.wheel || r->mouse.pan || r->mouse.buttons != c->Mouse.buttons) c->Fresh |= SBC_HAS_MOUSE;
    c->Mouse.x += r->mouse.x;
    c->Mouse.y += r->mouse.y;
    c->Mouse.wheel += r->mouse.wheel;
    c->Mouse.pan += r->mouse.pan;
    c->Mouse.buttons = r->mouse.buttons;
    if (r->pointed) c->Fresh |= SBC_HAS_POINTER;
    if (c->Devices & SBC_HAS_MOUSE) return;
    RtlZeroMemory(&c->Mouse, sizeof(c->Mouse)); /* or it would add up for good */
}

/* Lock held. Notices the mode switch combo. */
static void ComboFeed(DEVICE_CONTEXT *c, const SBC_STATE *s)
{
    if (c->Settings.nocombo) { RtlZeroMemory(&c->Combo, sizeof(c->Combo)); return; }
    if (!sbc_combo_feed(&c->Combo, c->Settings.combo, s->buttons)) return;
    c->ComboCount++;
    c->Panel.jolt = 1000; /* the whole panel flashes: got it */
    c->Panel.jolt_div = 5;
}

void EvtUsbRead(WDFUSBPIPE Pipe, WDFMEMORY Buffer, size_t Length, WDFCONTEXT Context)
{
    DEVICE_CONTEXT *c = Context;
    const UINT8 *raw = WdfMemoryGetBuffer(Buffer, NULL);
    SBC_REPORTS r;
    SBC_STATE s;
    BOOLEAN all;
    UNREFERENCED_PARAMETER(Pipe);

    if (!sbc_parse(raw, Length, &s)) return;

    WdfSpinLockAcquire(c->Lock);
    memcpy(c->Raw, raw, SBC_USB_IN_LEN);
    c->Counter++;
    /* A restart may follow: let go of everything first, or Windows would keep it
     * pressed. Without mjctl's service there is none, so carry on after that. */
    if (c->LetGo) { c->LetGo--; sbc_reports_neutral(&r); }
    else          sbc_map_run(&c->Mapper, &c->Controls, &s, c->Cal, &r);
    s.modes = c->Mapper.modes;
    sbc_aim(&s, c->Cal, c->Settings.aim.dead, c->Panel.aim);
    c->State = s;
    /* Send changes at once, and repeat an unchanged state every 100 ms so that
     * a program which has only just started reading learns it too. */
    all = !c->HaveState || c->Counter % 25 == 0;
    if (all || memcmp(r.joy, c->Reports.joy, sizeof(r.joy)) != 0)    c->Fresh |= SBC_HAS_JOY;
    if (all || memcmp(r.pad, c->Reports.pad, sizeof(r.pad)) != 0)    c->Fresh |= SBC_HAS_PAD;
    if (all || memcmp(r.keys, c->Reports.keys, sizeof(r.keys)) != 0) c->Fresh |= SBC_HAS_KEY;
    MouseFeed(c, &r);
    PadFeed(c, &r, (c->Fresh & SBC_HAS_PAD) != 0);
    c->Fresh &= c->Devices;
    c->Reports = r;
    c->HaveState = TRUE;
    ComboFeed(c, &s);
    sbc_panel_feed(&c->Panel, &c->Profile, &s);
    sbc_guest_tick(&c->Guest);
    LampsCompute(c);
    WdfSpinLockRelease(c->Lock);

    InputDeliver(c);
    LampsKick(c);
}

BOOLEAN EvtUsbReadersFailed(WDFUSBPIPE Pipe, NTSTATUS Status, USBD_STATUS UsbdStatus)
{
    UNREFERENCED_PARAMETER(Pipe);
    UNREFERENCED_PARAMETER(Status);
    UNREFERENCED_PARAMETER(UsbdStatus);
    return TRUE; /* reset the pipe and keep reading */
}

/* ---- Persistence ------------------------------------------------------- */

/* Windows keeps the device's own key for each USB port, and the controller has no
 * serial number to tell it by. So everything is saved here as well, and this copy
 * counts. The installer makes the key and lets this process write to it. */
#define SHARED_KEY L"SOFTWARE\\MegaJockey9000\\Controller"

static void SharedSave(PCWSTR name, const void *data, ULONG len)
{
    HKEY key;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, SHARED_KEY, 0, KEY_SET_VALUE, &key) != ERROR_SUCCESS) return;
    RegSetValueExW(key, name, 0, REG_BINARY, (const BYTE *)data, len);
    RegCloseKey(key);
}

static NTSTATUS RegOpen(WDFDEVICE Device, ACCESS_MASK access, WDFKEY *key)
{
    /* The one key the framework lets a UMDF driver write: our service's subkey
     * of the device's hardware key. */
    return WdfDeviceOpenRegistryKey(Device, PLUGPLAY_REGKEY_DEVICE | WDF_REGKEY_DEVICE_SUBKEY,
                                    access, WDF_NO_OBJECT_ATTRIBUTES, key);
}

static NTSTATUS RegSave(WDFDEVICE Device, PCWSTR name, const void *data, ULONG len)
{
    UNICODE_STRING n;
    WDFKEY key;
    NTSTATUS status = RegOpen(Device, KEY_READ | KEY_SET_VALUE, &key);
    SharedSave(name, data, len);
    if (!NT_SUCCESS(status)) return status;
    RtlInitUnicodeString(&n, name);
    status = WdfRegistryAssignValue(key, &n, REG_BINARY, len, (PVOID)data);
    WdfRegistryClose(key);
    return status;
}

/* Bytes read, 0 if there is nothing usable. key: the port's own, or NULL. */
static ULONG RegLoad(WDFKEY key, PCWSTR name, UINT8 data[SBC_HID_FEATURE_MAX])
{
    UNICODE_STRING n;
    ULONG len = 0, type = 0;
    DWORD size = SBC_HID_FEATURE_MAX;
    if (RegGetValueW(HKEY_LOCAL_MACHINE, SHARED_KEY, name, RRF_RT_REG_BINARY, NULL, data, &size) == ERROR_SUCCESS && size) return size;
    if (!key) return 0;
    RtlInitUnicodeString(&n, name);
    if (!NT_SUCCESS(WdfRegistryQueryValue(key, &n, SBC_HID_FEATURE_MAX, data, &len, &type)) || type != REG_BINARY) return 0;
    SharedSave(name, data, len); /* saved before 0.8, or while the shared key was missing */
    return len;
}

static void ConfigLoad(WDFDEVICE Device, DEVICE_CONTEXT *c)
{
    UINT8 b[SBC_HID_FEATURE_MAX], flags;
    ULONG len;
    WDFKEY key = NULL;

    sbc_settings_defaults(&c->Settings);
    sbc_cal_defaults(c->Cal);
    sbc_profile_defaults(&c->Profile);
    sbc_controls_defaults(&c->Controls);
    if (!NT_SUCCESS(RegOpen(Device, KEY_READ, &key))) key = NULL; /* a port it was never saved on */

    /* Stored as the HID reports themselves; the decoders reject bad data. */
    if ((len = RegLoad(key, REG_SETTINGS, b)) != 0)    sbc_settings_decode(b, len, &c->Settings, &flags);
    if ((len = RegLoad(key, REG_CALIBRATION, b)) != 0) sbc_cal_decode(b, len, c->Cal, &flags);
    if ((len = RegLoad(key, REG_CURVES, b)) != 0)      sbc_curves_decode(b, len, c->Controls.curve, &flags);
    if ((len = RegLoad(key, REG_PROFILE, b)) != 0 && !sbc_profile_upgrade(b, len, &c->Profile)) sbc_profile_decode(b, len, &c->Profile, &flags);
    if ((len = RegLoad(key, REG_SHOW, b)) != 0)        sbc_show_decode(b, len, &c->Profile.show, &flags);
    if ((len = RegLoad(key, REG_MAP, b)) != 0)         sbc_map_decode(b, len, &c->Controls.map, &flags);
    if ((len = RegLoad(key, REG_LAYER, b)) != 0)       sbc_layer_decode(b, len, &c->Controls.layer, &flags);
    if ((len = RegLoad(key, REG_MACROS, b)) != 0)      sbc_macros_decode(b, len, &c->Controls.macros, &flags);
    if (key) WdfRegistryClose(key);
    c->Profile.aim = c->Settings.aim;
}

/* ---- HID requests ------------------------------------------------------ */

/* mshidumdf.sys cannot pass HID_XFER_PACKET's embedded pointer to user mode,
 * so it re-packs it. Reads: report ID in the input buffer, data goes to the
 * output buffer. Writes: data in the input buffer, and the report ID is the
 * *length* of the output buffer. */
static void HidGetReport(DEVICE_CONTEXT *c, WDFREQUEST Request, BOOLEAN feature)
{
    UINT8 out[SBC_HID_FEATURE_MAX] = {0};
    size_t len = 0;
    PUCHAR id;
    NTSTATUS status = WdfRequestRetrieveInputBuffer(Request, 1, (PVOID *)&id, NULL);
    if (!NT_SUCCESS(status)) { WdfRequestComplete(Request, status); return; }

    WdfSpinLockAcquire(c->Lock);
    if (!feature) {
        if (!c->HaveState) len = 0;
        else if (*id == SBC_HID_ID_INPUT) memcpy(out, c->Reports.joy, len = SBC_HID_INPUT_LEN);
        else if (*id == SBC_HID_ID_KEYS)  memcpy(out, c->Reports.keys, len = SBC_HID_KEYS_LEN);
        else if (*id == SBC_HID_ID_PAD)   memcpy(out, c->Reports.pad, len = SBC_HID_PAD_LEN);
        else if (*id == SBC_HID_ID_MOUSE) { out[0] = SBC_HID_ID_MOUSE; out[1] = c->Mouse.buttons; len = SBC_HID_MOUSE_LEN; }
        else if (*id == SBC_HID_ID_POINTER) memcpy(out, c->Reports.pointer, len = SBC_HID_POINTER_LEN);
    } else if (*id == SBC_HID_ID_SETTINGS) {
        sbc_settings_encode(out, &c->Settings, 0);
        len = SBC_HID_SETTINGS_LEN;
    } else if (*id == SBC_HID_ID_CAL) {
        sbc_cal_encode(out, c->Cal, 0);
        len = SBC_HID_CAL_LEN;
    } else if (*id == SBC_HID_ID_STATUS) {
        out[0] = SBC_HID_ID_STATUS;
        out[1] = SBC_DRIVER_VERSION_MAJOR;
        out[2] = SBC_DRIVER_VERSION_MINOR;
        out[3] = c->AppOwnsLamps;
        out[4] = c->Panel.step;
        memcpy(out + 5, &c->Counter, 4);
        memcpy(out + 9, c->Raw, SBC_USB_IN_LEN);
        memcpy(out + 35, c->LampsWanted + 2, SBC_USB_OUT_LEN - 2);
        out[55] = c->ComboCount;
        out[56] = c->Devices;
        out[57] = c->NeedsRestart;
        out[58] = c->Mapper.modes;
        if (c->PadSeparate) out[58] |= SBC_STATUS_SEPARATE | (sbc_map_devices(&c->Controls) & SBC_HAS_PAD ? SBC_STATUS_WANTS_PAD : 0);
        len = SBC_HID_STATUS_LEN;
    } else if (*id == SBC_HID_ID_MAP) {
        sbc_map_encode(out, &c->Controls.map, 0);
        len = SBC_HID_MAP_LEN;
    } else if (*id == SBC_HID_ID_LAYER) {
        sbc_layer_encode(out, &c->Controls.layer, 0);
        len = SBC_HID_LAYER_LEN;
    } else if (*id == SBC_HID_ID_MACROS) {
        sbc_macros_encode(out, &c->Controls.macros, 0);
        len = SBC_HID_MACROS_LEN;
    } else if (*id == SBC_HID_ID_CURVES) {
        sbc_curves_encode(out, c->Controls.curve, 0);
        len = SBC_HID_CURVES_LEN;
    } else if (*id == SBC_HID_ID_SHOW) {
        sbc_show_encode(out, &c->Profile.show, 0);
        len = SBC_HID_SHOW_LEN;
    } else if (*id == SBC_HID_ID_PROFILE) {
        sbc_profile_encode(out, &c->Profile, 0);
        len = SBC_HID_PROFILE_LEN;
    }
    WdfSpinLockRelease(c->Lock);

    if (len) CompleteWith(Request, out, len);
    else     WdfRequestComplete(Request, STATUS_INVALID_PARAMETER);
}

static void HidSetReport(WDFDEVICE Device, WDFREQUEST Request, BOOLEAN feature)
{
    DEVICE_CONTEXT *c = Ctx(Device);
    NTSTATUS status;
    WDFMEMORY mem;
    size_t len, id;
    PUCHAR in;
    UINT8 flags = 0, keep[SBC_HID_FEATURE_MAX] = {0};
    int ok = 0;

    status = WdfRequestRetrieveOutputMemory(Request, &mem);
    if (!NT_SUCCESS(status)) goto done;
    WdfMemoryGetBuffer(mem, &id);
    status = WdfRequestRetrieveInputBuffer(Request, 1, (PVOID *)&in, &len);
    if (!NT_SUCCESS(status)) goto done;

    status = STATUS_INVALID_PARAMETER;
    if (in[0] != id) goto done;

    WdfSpinLockAcquire(c->Lock);
    if (!feature && id == SBC_HID_ID_LAMPS && len >= SBC_HID_LAMPS_LEN) {
        ok = 1;
        c->AppOwnsLamps = in[1] != SBC_HOLD_RELEASE;
        c->AppUntil = in[1] == SBC_HOLD_FOREVER ? MAXULONGLONG : GetTickCount64() + in[1] * 100ULL;
        sbc_out_init(c->AppLamps);
        memcpy(c->AppLamps + 2, in + 2, SBC_USB_OUT_LEN - 2);
    } else if (!feature && id == SBC_HID_ID_RUMBLE) {
        ok = 1; /* no motors */
    } else if (!feature && id == SBC_HID_ID_LIGHT) {
        ok = sbc_guest_light(&c->Guest, in, len);
    } else if (!feature && id == SBC_HID_ID_PLAY) {
        ok = sbc_guest_play(&c->Guest, in, len);
    } else if (feature && id == SBC_HID_ID_SETTINGS) {
        SBC_SETTINGS old = c->Settings;
        ok = sbc_settings_decode(in, len, &c->Settings, &flags);
        c->Profile.aim = c->Settings.aim;
        if (ok && (old.mode != c->Settings.mode || old.startup != c->Settings.startup || flags & SBC_FLAG_RESTART))
            sbc_panel_init(&c->Panel, c->Settings.startup);
        c->Panel.preview = 0; /* show what was just changed */
    } else if (feature && id == SBC_HID_ID_CAL) {
        ok = sbc_cal_decode(in, len, c->Cal, &flags);
    } else if (feature && id == SBC_HID_ID_PROFILE) {
        SBC_PROFILE old = c->Profile;
        ok = sbc_profile_decode(in, len, &c->Profile, &flags);
        /* Start over if asked to, or if the steps changed while playing them. */
        if (ok && (flags & SBC_FLAG_RESTART || (c->Panel.step != SBC_RUNNING &&
                   (old.step_count != c->Profile.step_count || memcmp(old.step, c->Profile.step, sizeof(old.step)) != 0))))
            sbc_panel_init(&c->Panel, c->Settings.startup);
        c->Panel.preview = 0;
        if (ok && flags & SBC_FLAG_IDLE_NOW) sbc_panel_preview(&c->Panel, &c->State);
        if (ok && flags & SBC_FLAG_SKIP) c->Panel.step = SBC_RUNNING;
    } else if (feature && id == SBC_HID_ID_CURVES) {
        ok = sbc_curves_decode(in, len, c->Controls.curve, &flags);
    } else if (feature && id == SBC_HID_ID_SHOW) {
        ok = sbc_show_decode(in, len, &c->Profile.show, &flags);
    } else if (feature && (id == SBC_HID_ID_MAP || id == SBC_HID_ID_LAYER || id == SBC_HID_ID_MACROS)) {
        ok = id == SBC_HID_ID_MAP   ? sbc_map_decode(in, len, &c->Controls.map, &flags)
           : id == SBC_HID_ID_LAYER ? sbc_layer_decode(in, len, &c->Controls.layer, &flags)
                                    : sbc_macros_decode(in, len, &c->Controls.macros, &flags);
        if (ok) {
            /* What was half done belongs to the old controls. */
            RtlZeroMemory(&c->Mapper, sizeof(c->Mapper));
            if (!(flags & SBC_FLAG_MORE)) {
                /* Windows reads the list of devices once, at the start. mjctl's
                 * service sees this in the status report and restarts us. */
                c->NeedsRestart = OwnDevices(c) != c->Devices;
                if (c->NeedsRestart) c->LetGo = 250;
            }
            flags |= SBC_FLAG_SAVE;
        }
    }
    WdfSpinLockRelease(c->Lock); /* the next USB report, 4 ms away, shows what changed */
    if (!ok) goto done;

    status = STATUS_SUCCESS;
    /* Whole, whatever length an older program sent; zeros stand for the usual. */
    memcpy(keep, in, len < sizeof(keep) ? len : sizeof(keep));
    if (flags & SBC_FLAG_SAVE)
        status = id == SBC_HID_ID_CAL     ? RegSave(Device, REG_CALIBRATION, keep, SBC_HID_CAL_LEN)
               : id == SBC_HID_ID_MAP     ? RegSave(Device, REG_MAP, keep, SBC_HID_MAP_LEN)
               : id == SBC_HID_ID_LAYER   ? RegSave(Device, REG_LAYER, keep, SBC_HID_LAYER_LEN)
               : id == SBC_HID_ID_MACROS  ? RegSave(Device, REG_MACROS, keep, SBC_HID_MACROS_LEN)
               : id == SBC_HID_ID_CURVES  ? RegSave(Device, REG_CURVES, keep, SBC_HID_CURVES_LEN)
               : id == SBC_HID_ID_SHOW    ? RegSave(Device, REG_SHOW, keep, SBC_HID_SHOW_LEN)
               : id == SBC_HID_ID_PROFILE ? RegSave(Device, REG_PROFILE, keep, SBC_HID_PROFILE_LEN)
                                          : RegSave(Device, REG_SETTINGS, keep, SBC_HID_SETTINGS_LEN);
    LampsKick(c);
    if (NT_SUCCESS(status)) { WdfRequestCompleteWithInformation(Request, status, len); return; }
done:
    WdfRequestComplete(Request, status);
}

static void HidGetString(WDFREQUEST Request)
{
    PULONG in;
    PCWSTR s = NULL;
    NTSTATUS status = WdfRequestRetrieveInputBuffer(Request, sizeof(ULONG), (PVOID *)&in, NULL);
    if (!NT_SUCCESS(status)) { WdfRequestComplete(Request, status); return; }

    switch (*in & 0xFFFF) {
    case HID_STRING_ID_IMANUFACTURER: s = L"Capcom"; break;
    case HID_STRING_ID_IPRODUCT:      s = L"Steel Battalion Controller"; break;
    }
    /* The controller has no serial number, and saying so beats inventing one. */
    if (s) CompleteWith(Request, s, (wcslen(s) + 1) * sizeof(WCHAR));
    else   WdfRequestComplete(Request, STATUS_INVALID_PARAMETER);
}

void EvtIoctl(WDFQUEUE Queue, WDFREQUEST Request, size_t OutLen, size_t InLen, ULONG Code)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    DEVICE_CONTEXT *c = Ctx(device);
    NTSTATUS status;
    UNREFERENCED_PARAMETER(OutLen);
    UNREFERENCED_PARAMETER(InLen);

    switch (Code) {
    case IOCTL_HID_GET_DEVICE_DESCRIPTOR: {
        UINT8 unused[SBC_HID_DESCRIPTOR_MAX];
        HID_DESCRIPTOR d = {0};
        d.bLength = sizeof(d);
        d.bDescriptorType = HID_HID_DESCRIPTOR_TYPE;
        d.bcdHID = 0x0111;
        d.bNumDescriptors = 1;
        d.DescriptorList[0].bReportType = HID_REPORT_DESCRIPTOR_TYPE;
        d.DescriptorList[0].wReportLength = (USHORT)sbc_hid_descriptor(unused, c->Devices);
        CompleteWith(Request, &d, sizeof(d));
        return;
    }
    case IOCTL_HID_GET_DEVICE_ATTRIBUTES: {
        HID_DEVICE_ATTRIBUTES a = {0};
        a.Size = sizeof(a);
        a.VendorID = SBC_VID;
        a.ProductID = SBC_PID;
        a.VersionNumber = 0x0100;
        CompleteWith(Request, &a, sizeof(a));
        return;
    }
    case IOCTL_HID_GET_REPORT_DESCRIPTOR: {
        UINT8 d[SBC_HID_DESCRIPTOR_MAX];
        size_t len = sbc_hid_descriptor(d, c->Devices);
        CompleteWith(Request, d, len);
        return;
    }
    case IOCTL_HID_GET_STRING:
        HidGetString(Request);
        return;
    case IOCTL_HID_READ_REPORT:
        status = WdfRequestForwardToIoQueue(Request, c->ReadQueue);
        if (!NT_SUCCESS(status)) WdfRequestComplete(Request, status);
        else InputDeliver(c); /* a change may have arrived with no read pending */
        return;
    case IOCTL_HID_WRITE_REPORT:
    case IOCTL_UMDF_HID_SET_OUTPUT_REPORT:
        HidSetReport(device, Request, FALSE);
        return;
    case IOCTL_UMDF_HID_SET_FEATURE:
        HidSetReport(device, Request, TRUE);
        return;
    case IOCTL_UMDF_HID_GET_FEATURE:
        HidGetReport(c, Request, TRUE);
        return;
    case IOCTL_UMDF_HID_GET_INPUT_REPORT:
        HidGetReport(c, Request, FALSE);
        return;
    default:
        WdfRequestComplete(Request, STATUS_NOT_IMPLEMENTED);
        return;
    }
}

/* ---- PnP and power ----------------------------------------------------- */

NTSTATUS EvtPrepareHardware(WDFDEVICE Device, WDFCMRESLIST Raw, WDFCMRESLIST Translated)
{
    DEVICE_CONTEXT *c = Ctx(Device);
    WDF_USB_DEVICE_CREATE_CONFIG create;
    WDF_USB_DEVICE_SELECT_CONFIG_PARAMS select;
    WDF_USB_CONTINUOUS_READER_CONFIG reader;
    WDF_OBJECT_ATTRIBUTES attr;
    WDFUSBINTERFACE itf;
    NTSTATUS status;
    BYTE i;
    UNREFERENCED_PARAMETER(Raw);
    UNREFERENCED_PARAMETER(Translated);

    if (c->Usb) return STATUS_SUCCESS; /* resource rebalance */

    WDF_USB_DEVICE_CREATE_CONFIG_INIT(&create, USBD_CLIENT_CONTRACT_VERSION_602);
    status = WdfUsbTargetDeviceCreateWithParameters(Device, &create, WDF_NO_OBJECT_ATTRIBUTES, &c->Usb);
    if (!NT_SUCCESS(status)) return status;
    WDF_USB_DEVICE_SELECT_CONFIG_PARAMS_INIT_SINGLE_INTERFACE(&select);
    status = WdfUsbTargetDeviceSelectConfig(c->Usb, WDF_NO_OBJECT_ATTRIBUTES, &select);
    if (!NT_SUCCESS(status)) return status;

    itf = select.Types.SingleInterface.ConfiguredUsbInterface;
    for (i = 0; i < WdfUsbInterfaceGetNumConfiguredPipes(itf); i++) {
        WDF_USB_PIPE_INFORMATION info;
        WDFUSBPIPE pipe;
        WDF_USB_PIPE_INFORMATION_INIT(&info);
        pipe = WdfUsbInterfaceGetConfiguredPipe(itf, i, &info);
        if (info.PipeType != WdfUsbPipeTypeInterrupt) continue;
        WdfUsbTargetPipeSetNoMaximumPacketSizeCheck(pipe);
        if (WdfUsbTargetPipeIsInEndpoint(pipe)) c->InPipe = pipe;
        else                                    c->OutPipe = pipe;
    }
    if (!c->InPipe || !c->OutPipe) return STATUS_DEVICE_CONFIGURATION_ERROR;

    WDF_USB_CONTINUOUS_READER_CONFIG_INIT(&reader, EvtUsbRead, c, 32); /* wMaxPacketSize */
    reader.EvtUsbTargetPipeReadersFailed = EvtUsbReadersFailed;
    status = WdfUsbTargetPipeConfigContinuousReader(c->InPipe, &reader);
    if (!NT_SUCCESS(status)) return status;

    WDF_OBJECT_ATTRIBUTES_INIT(&attr);
    attr.ParentObject = Device;
    status = WdfRequestCreate(&attr, WdfUsbTargetPipeGetIoTarget(c->OutPipe), &c->LampRequest);
    if (!NT_SUCCESS(status)) return status;
    return WdfMemoryCreate(&attr, NonPagedPoolNx, 0, SBC_USB_OUT_LEN, &c->LampMemory, NULL);
}

NTSTATUS EvtD0Entry(WDFDEVICE Device, WDF_POWER_DEVICE_STATE Previous)
{
    DEVICE_CONTEXT *c = Ctx(Device);
    NTSTATUS status;
    UNREFERENCED_PARAMETER(Previous);

    status = WdfIoTargetStart(WdfUsbTargetPipeGetIoTarget(c->OutPipe));
    if (!NT_SUCCESS(status)) return status;

    WdfSpinLockAcquire(c->Lock);
    sbc_out_init(c->LampsWanted);
    RtlZeroMemory(&c->Guard, sizeof(c->Guard));
    sbc_panel_init(&c->Panel, c->Settings.startup);
    RtlZeroMemory(&c->Mapper, sizeof(c->Mapper));
    RtlZeroMemory(&c->Mouse, sizeof(c->Mouse));
    RtlZeroMemory(&c->Guest, sizeof(c->Guest));
    sbc_reports_neutral(&c->Reports);
    c->HaveState = c->LampsKnown = c->LampBusy = FALSE;
    c->Fresh = 0;
    RtlZeroMemory(&c->Combo, sizeof(c->Combo));
    c->Running = TRUE;
    WdfSpinLockRelease(c->Lock);

    status = WdfIoTargetStart(WdfUsbTargetPipeGetIoTarget(c->InPipe));
    if (!NT_SUCCESS(status)) c->Running = FALSE;
    return status;
}

NTSTATUS EvtD0Exit(WDFDEVICE Device, WDF_POWER_DEVICE_STATE Target)
{
    DEVICE_CONTEXT *c = Ctx(Device);
    WDFIOTARGET out = WdfUsbTargetPipeGetIoTarget(c->OutPipe);
    UNREFERENCED_PARAMETER(Target);

    WdfSpinLockAcquire(c->Lock);
    c->Running = FALSE;
    if (c->Feed.data) { SBC_REPORTS none; sbc_reports_neutral(&none); feed_write(&c->Feed, none.pad); }
    WdfSpinLockRelease(c->Lock);
    WdfIoTargetStop(WdfUsbTargetPipeGetIoTarget(c->InPipe), WdfIoTargetCancelSentIo);
    WdfIoTargetStop(out, WdfIoTargetCancelSentIo);

    WdfSpinLockAcquire(c->Lock); /* no more reports now */
    feed_close(&c->Feed);
    WdfSpinLockRelease(c->Lock);

    /* Leave the panel dark. Fails harmlessly if the controller is gone. */
    if (NT_SUCCESS(WdfIoTargetStart(out))) {
        UINT8 dark[SBC_USB_OUT_LEN];
        WDF_MEMORY_DESCRIPTOR mem;
        WDF_REQUEST_SEND_OPTIONS opt;
        sbc_out_init(dark);
        WDF_MEMORY_DESCRIPTOR_INIT_BUFFER(&mem, dark, sizeof(dark));
        WDF_REQUEST_SEND_OPTIONS_INIT(&opt, WDF_REQUEST_SEND_OPTION_TIMEOUT);
        WDF_REQUEST_SEND_OPTIONS_SET_TIMEOUT(&opt, WDF_REL_TIMEOUT_IN_MS(100));
        (void)WdfUsbTargetPipeWriteSynchronously(c->OutPipe, NULL, &opt, &mem, NULL);
        WdfIoTargetStop(out, WdfIoTargetCancelSentIo);
    }
    return STATUS_SUCCESS;
}

NTSTATUS EvtDeviceAdd(WDFDRIVER Driver, PWDFDEVICE_INIT Init)
{
    WDF_PNPPOWER_EVENT_CALLBACKS pnp;
    WDF_OBJECT_ATTRIBUTES attr;
    WDF_IO_QUEUE_CONFIG queue;
    DEVICE_CONTEXT *c;
    WDFDEVICE device;
    NTSTATUS status;
    UNREFERENCED_PARAMETER(Driver);

    WdfFdoInitSetFilter(Init); /* mshidumdf.sys above us is the function driver */
    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnp);
    pnp.EvtDevicePrepareHardware = EvtPrepareHardware;
    pnp.EvtDeviceD0Entry = EvtD0Entry;
    pnp.EvtDeviceD0Exit = EvtD0Exit;
    WdfDeviceInitSetPnpPowerEventCallbacks(Init, &pnp);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attr, DEVICE_CONTEXT);
    status = WdfDeviceCreate(&Init, &attr, &device);
    if (!NT_SUCCESS(status)) return status;
    c = Ctx(device);

    WDF_OBJECT_ATTRIBUTES_INIT(&attr);
    attr.ParentObject = device;
    status = WdfSpinLockCreate(&attr, &c->Lock);
    if (!NT_SUCCESS(status)) return status;
    ConfigLoad(device, c);
    c->PadSeparate = PadIsSeparate();
    c->Devices = OwnDevices(c);

    WDF_IO_QUEUE_CONFIG_INIT(&queue, WdfIoQueueDispatchManual); /* first: the other one uses it */
    queue.PowerManaged = WdfFalse;
    status = WdfIoQueueCreate(device, &queue, WDF_NO_OBJECT_ATTRIBUTES, &c->ReadQueue);
    if (!NT_SUCCESS(status)) return status;

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queue, WdfIoQueueDispatchParallel);
    queue.EvtIoDeviceControl = EvtIoctl;
    queue.PowerManaged = WdfFalse;
    return WdfIoQueueCreate(device, &queue, WDF_NO_OBJECT_ATTRIBUTES, NULL);
}

NTSTATUS DriverEntry(PDRIVER_OBJECT DriverObject, PUNICODE_STRING RegistryPath)
{
    WDF_DRIVER_CONFIG config;
    WDF_DRIVER_CONFIG_INIT(&config, EvtDeviceAdd);
    return WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
}
