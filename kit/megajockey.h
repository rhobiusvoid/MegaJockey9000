/*
 * Lights of the Mega Jockey 9000 (Steel Battalion controller) from C or C++.
 * One header, no other files. Needs the Mega Jockey 9000 driver 0.5 or later.
 * MIT License, like the rest of the project.
 *
 *     #include "megajockey.h"
 *
 *     HANDLE panel = mj_open();
 *     mj_light(panel, MJ_MAIN_WEAPON_CONTROL | MJ_SUB_WEAPON_CONTROL, 15, MJ_BLINK, 30);
 *     mj_play(panel, MJ_ALARM, 20);
 *     mj_close(panel);
 *
 * What you light goes on top of what the panel does by itself, for as long as you
 * say, in tenths of a second. Everything else carries on, so nothing has to be put
 * back. Every call returns 0 once the controller is gone; call mj_open() again
 * now and then. mj_open() looks at every HID device, so do not call it each frame.
 */
#ifndef MEGAJOCKEY_H
#define MEGAJOCKEY_H

#include <windows.h>
#include <setupapi.h>
#include <hidsdi.h>
#pragma comment(lib, "setupapi.lib")
#pragma comment(lib, "hid.lib")

/* Lamps; combine them with |. */
#define MJ_LAMP(n)                  (1ULL << (n))
#define MJ_EJECT                    MJ_LAMP(0)
#define MJ_COCKPIT_HATCH            MJ_LAMP(1)
#define MJ_IGNITION                 MJ_LAMP(2)
#define MJ_START                    MJ_LAMP(3)
#define MJ_OPEN_CLOSE               MJ_LAMP(4)
#define MJ_MAP_ZOOM                 MJ_LAMP(5)
#define MJ_MODE_SELECT              MJ_LAMP(6)
#define MJ_SUB_MONITOR              MJ_LAMP(7)
#define MJ_ZOOM_IN                  MJ_LAMP(8)
#define MJ_ZOOM_OUT                 MJ_LAMP(9)
#define MJ_FORECAST_SHOOTING        MJ_LAMP(10)
#define MJ_MANIPULATOR              MJ_LAMP(11)
#define MJ_LINE_COLOR               MJ_LAMP(12)
#define MJ_WASHING                  MJ_LAMP(13)
#define MJ_EXTINGUISHER             MJ_LAMP(14)
#define MJ_CHAFF                    MJ_LAMP(15)
#define MJ_TANK_DETACH              MJ_LAMP(16)
#define MJ_OVERRIDE                 MJ_LAMP(17)
#define MJ_NIGHT_SCOPE              MJ_LAMP(18)
#define MJ_F(n)                     MJ_LAMP(18 + (n)) /* 1..3 */
#define MJ_MAIN_WEAPON_CONTROL      MJ_LAMP(22)
#define MJ_SUB_WEAPON_CONTROL       MJ_LAMP(23)
#define MJ_MAGAZINE_CHANGE          MJ_LAMP(24)
#define MJ_COMM(n)                  MJ_LAMP(24 + (n)) /* 1..5 */
#define MJ_GEAR_R                   MJ_LAMP(31)
#define MJ_GEAR_N                   MJ_LAMP(32)
#define MJ_GEAR(n)                  MJ_LAMP(32 + (n)) /* 1..5 */
#define MJ_ALL                      (MJ_LAMP(38) - 1)

enum { MJ_STEADY, MJ_BLINK, MJ_PULSE };
enum { MJ_TITLE, MJ_FLICKER, MJ_RADAR, MJ_ALARM, MJ_AMMO /* three lamps only */, MJ_OWN /* made by the user */ };
#define MJ_RELEASE 0   /* as tenths: give the lamps back now */
#define MJ_FOREVER 255 /* as tenths: until released or unplugged */

static __inline HANDLE mj_open(void)
{
    GUID guid;
    HDEVINFO set;
    SP_DEVICE_INTERFACE_DATA itf;
    HANDLE h = INVALID_HANDLE_VALUE;
    DWORD i;
    HidD_GetHidGuid(&guid);
    set = SetupDiGetClassDevsW(&guid, NULL, NULL, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (set == INVALID_HANDLE_VALUE) return h;
    itf.cbSize = sizeof(itf);
    for (i = 0; h == INVALID_HANDLE_VALUE && SetupDiEnumDeviceInterfaces(set, NULL, &guid, i, &itf); i++) {
        union { SP_DEVICE_INTERFACE_DETAIL_DATA_W d; BYTE raw[1024]; } u;
        HIDD_ATTRIBUTES attr;
        PHIDP_PREPARSED_DATA pre;
        HIDP_CAPS caps;
        u.d.cbSize = sizeof(u.d);
        if (!SetupDiGetDeviceInterfaceDetailW(set, &itf, &u.d, sizeof(u), NULL, NULL)) continue;
        /* Ask for no access first: that never disturbs other devices. */
        h = CreateFileW(u.d.DevicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
        if (h == INVALID_HANDLE_VALUE) continue;
        caps.UsagePage = 0;
        attr.Size = sizeof(attr);
        if (HidD_GetAttributes(h, &attr) && attr.VendorID == 0x0A7B && attr.ProductID == 0xD000 && HidD_GetPreparsedData(h, &pre)) {
            HidP_GetCaps(pre, &caps);
            HidD_FreePreparsedData(pre);
        }
        CloseHandle(h);
        h = INVALID_HANDLE_VALUE;
        if (caps.UsagePage == 0xFF00)
            h = CreateFileW(u.d.DevicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
    }
    SetupDiDestroyDeviceInfoList(set);
    return h;
}

static __inline int mj_send(HANDLE panel, const BYTE *report, DWORD length)
{
    BYTE b[22] = {0}; /* Windows wants the length of the longest report */
    DWORD n;
    memcpy(b, report, length);
    return WriteFile(panel, b, sizeof(b), &n, NULL) != 0;
}

/* level 0..15; 0 keeps the lamps dark. */
static __inline int mj_light(HANDLE panel, ULONGLONG lamps, int level, int effect, int tenths)
{
    BYTE r[8];
    int i;
    r[0] = 17; r[1] = (BYTE)tenths; r[2] = (BYTE)((level & 15) | effect << 4);
    for (i = 0; i < 5; i++) r[3 + i] = (BYTE)(lamps >> 8 * i);
    return mj_send(panel, r, sizeof(r));
}

static __inline int mj_play(HANDLE panel, int show, int tenths)
{
    BYTE r[3];
    r[0] = 18; r[1] = (BYTE)tenths; r[2] = (BYTE)show;
    return mj_send(panel, r, sizeof(r));
}

static __inline void mj_close(HANDLE panel) { if (panel != INVALID_HANDLE_VALUE) CloseHandle(panel); }

#endif
