/*
 * The Xbox controller that games see, as a device of its own: a second user-mode
 * (UMDF 2) HID minidriver, for a software device that mjctl's service creates.
 *
 * Why not simply another collection of the controller's own driver: programs that
 * know XInput skip a gamepad they also see as a plain HID device only if its name
 * contains "IG_", as on every Xbox controller. The name comes from the parent's
 * hardware ID. The controller's is given by USB; a software device's is ours to
 * choose. Without this, such programs list the controller twice.
 *
 *   hidclass.sys -> mshidumdf.sys -> WUDFRd.sys ~~> WUDFHost.exe: this DLL
 *
 * There is no hardware here: the state comes through the memory in feed.h.
 */
#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <wdf.h>
#include <hidport.h>
#include "feed.h"

typedef struct {
    WDFQUEUE    ReadQueue; /* pending IOCTL_HID_READ_REPORT requests */
    WDFSPINLOCK Lock;      /* guards Report and Fresh                */
    UINT8       Report[SBC_HID_PAD_LEN];
    BOOLEAN     Fresh;
    HANDLE      Thread, Stop;
} PAD_CONTEXT;
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(PAD_CONTEXT, Ctx)

DRIVER_INITIALIZE                  DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD          EvtDeviceAdd;
EVT_WDF_DEVICE_D0_ENTRY            EvtD0Entry;
EVT_WDF_DEVICE_D0_EXIT             EvtD0Exit;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL EvtIoctl;

static void CompleteWith(WDFREQUEST Request, const void *data, size_t len)
{
    WDFMEMORY mem;
    size_t cap = 0;
    NTSTATUS status = WdfRequestRetrieveOutputMemory(Request, &mem);
    if (NT_SUCCESS(status)) {
        WdfMemoryGetBuffer(mem, &cap);
        status = cap < len ? STATUS_BUFFER_TOO_SMALL : WdfMemoryCopyFromBuffer(mem, 0, (PVOID)data, len);
    }
    WdfRequestCompleteWithInformation(Request, status, NT_SUCCESS(status) ? len : 0);
}

static void Deliver(PAD_CONTEXT *c)
{
    UINT8 report[SBC_HID_PAD_LEN];
    WDFREQUEST request = NULL;
    WdfSpinLockAcquire(c->Lock);
    if (c->Fresh && NT_SUCCESS(WdfIoQueueRetrieveNextRequest(c->ReadQueue, &request))) {
        CopyMemory(report, c->Report, sizeof(report));
        c->Fresh = FALSE;
    }
    WdfSpinLockRelease(c->Lock);
    if (request) CompleteWith(request, report, sizeof(report));
}

/* Passes changes on at once, and an unchanged state every 100 ms. */
static DWORD WINAPI Feeder(void *context)
{
    PAD_CONTEXT *c = context;
    FEED feed = {0};
    SBC_REPORTS none;
    ULONGLONG last = 0;
    sbc_reports_neutral(&none);
    for (;;) {
        HANDLE wait[2];
        UINT8 now[SBC_HID_PAD_LEN];
        wait[0] = c->Stop;
        feed_open(&feed, 0);
        wait[1] = feed.event;
        if (WaitForMultipleObjects(feed.data ? 2 : 1, wait, FALSE, 100) == WAIT_OBJECT_0) break;
        if (!feed.data || !feed_read(&feed, now)) CopyMemory(now, none.pad, sizeof(now));
        WdfSpinLockAcquire(c->Lock);
        if (memcmp(now, c->Report, sizeof(now)) != 0 || GetTickCount64() - last >= 90) {
            CopyMemory(c->Report, now, sizeof(now));
            c->Fresh = TRUE;
            last = GetTickCount64();
        }
        WdfSpinLockRelease(c->Lock);
        Deliver(c);
    }
    feed_close(&feed);
    return 0;
}

void EvtIoctl(WDFQUEUE Queue, WDFREQUEST Request, size_t OutLen, size_t InLen, ULONG Code)
{
    PAD_CONTEXT *c = Ctx(WdfIoQueueGetDevice(Queue));
    UINT8 d[SBC_HID_DESCRIPTOR_MAX];
    size_t len = sbc_hid_pad_descriptor(d);
    NTSTATUS status;
    UNREFERENCED_PARAMETER(OutLen);
    UNREFERENCED_PARAMETER(InLen);

    switch (Code) {
    case IOCTL_HID_GET_DEVICE_DESCRIPTOR: {
        HID_DESCRIPTOR h = {0};
        h.bLength = sizeof(h);
        h.bDescriptorType = HID_HID_DESCRIPTOR_TYPE;
        h.bcdHID = 0x0111;
        h.bNumDescriptors = 1;
        h.DescriptorList[0].bReportType = HID_REPORT_DESCRIPTOR_TYPE;
        h.DescriptorList[0].wReportLength = (USHORT)len;
        CompleteWith(Request, &h, sizeof(h));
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
    case IOCTL_HID_GET_REPORT_DESCRIPTOR:
        CompleteWith(Request, d, len);
        return;
    case IOCTL_HID_GET_STRING: {
        PULONG in;
        PCWSTR s = NULL;
        status = WdfRequestRetrieveInputBuffer(Request, sizeof(ULONG), (PVOID *)&in, NULL);
        if (!NT_SUCCESS(status)) { WdfRequestComplete(Request, status); return; }
        if ((*in & 0xFFFF) == HID_STRING_ID_IMANUFACTURER) s = L"Capcom";
        if ((*in & 0xFFFF) == HID_STRING_ID_IPRODUCT)      s = L"Steel Battalion Controller (gamepad)";
        if (s) CompleteWith(Request, s, (wcslen(s) + 1) * sizeof(WCHAR));
        else   WdfRequestComplete(Request, STATUS_INVALID_PARAMETER);
        return;
    }
    case IOCTL_HID_READ_REPORT:
        status = WdfRequestForwardToIoQueue(Request, c->ReadQueue);
        if (!NT_SUCCESS(status)) WdfRequestComplete(Request, status);
        else Deliver(c);
        return;
    case IOCTL_UMDF_HID_GET_INPUT_REPORT: {
        UINT8 now[SBC_HID_PAD_LEN];
        WdfSpinLockAcquire(c->Lock);
        CopyMemory(now, c->Report, sizeof(now));
        WdfSpinLockRelease(c->Lock);
        CompleteWith(Request, now, sizeof(now));
        return;
    }
    case IOCTL_HID_WRITE_REPORT: /* rumble: the controller has no motors */
    case IOCTL_UMDF_HID_SET_OUTPUT_REPORT:
        WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, InLen);
        return;
    default:
        WdfRequestComplete(Request, STATUS_NOT_IMPLEMENTED);
        return;
    }
}

NTSTATUS EvtD0Entry(WDFDEVICE Device, WDF_POWER_DEVICE_STATE Previous)
{
    PAD_CONTEXT *c = Ctx(Device);
    SBC_REPORTS none;
    UNREFERENCED_PARAMETER(Previous);
    sbc_reports_neutral(&none);
    CopyMemory(c->Report, none.pad, sizeof(c->Report));
    c->Fresh = TRUE;
    c->Stop = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (c->Stop) c->Thread = CreateThread(NULL, 0, Feeder, c, 0, NULL);
    if (c->Thread) { SetThreadPriority(c->Thread, THREAD_PRIORITY_HIGHEST); return STATUS_SUCCESS; }
    if (c->Stop) { CloseHandle(c->Stop); c->Stop = NULL; }
    return STATUS_INSUFFICIENT_RESOURCES;
}

NTSTATUS EvtD0Exit(WDFDEVICE Device, WDF_POWER_DEVICE_STATE Target)
{
    PAD_CONTEXT *c = Ctx(Device);
    UNREFERENCED_PARAMETER(Target);
    if (c->Thread) {
        SetEvent(c->Stop);
        WaitForSingleObject(c->Thread, INFINITE); /* it never waits longer than 100 ms itself */
        CloseHandle(c->Thread);
        CloseHandle(c->Stop);
        c->Thread = c->Stop = NULL;
    }
    return STATUS_SUCCESS;
}

NTSTATUS EvtDeviceAdd(WDFDRIVER Driver, PWDFDEVICE_INIT Init)
{
    WDF_PNPPOWER_EVENT_CALLBACKS pnp;
    WDF_OBJECT_ATTRIBUTES attr;
    WDF_IO_QUEUE_CONFIG queue;
    PAD_CONTEXT *c;
    WDFDEVICE device;
    NTSTATUS status;
    UNREFERENCED_PARAMETER(Driver);

    WdfFdoInitSetFilter(Init); /* mshidumdf.sys above us is the function driver */
    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnp);
    pnp.EvtDeviceD0Entry = EvtD0Entry;
    pnp.EvtDeviceD0Exit = EvtD0Exit;
    WdfDeviceInitSetPnpPowerEventCallbacks(Init, &pnp);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attr, PAD_CONTEXT);
    status = WdfDeviceCreate(&Init, &attr, &device);
    if (!NT_SUCCESS(status)) return status;
    c = Ctx(device);

    WDF_OBJECT_ATTRIBUTES_INIT(&attr);
    attr.ParentObject = device;
    status = WdfSpinLockCreate(&attr, &c->Lock);
    if (!NT_SUCCESS(status)) return status;

    WDF_IO_QUEUE_CONFIG_INIT(&queue, WdfIoQueueDispatchManual);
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
