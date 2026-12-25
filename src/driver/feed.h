/*
 * How the Xbox controller's state gets from the controller's driver to the
 * virtual gamepad's: a small shared memory that mjctl's service creates.
 *
 * One writer (driver.c), one reader (pad.c). seq is odd while the writer is at it.
 */
#pragma once
#include <windows.h>
#include "../core/sbc.h"

#define FEED_SECTION L"Global\\MegaJockeyPadFeed"
#define FEED_EVENT   L"Global\\MegaJockeyPadReady"
/* Everything for the system and administrators; the driver hosts run as Local Service. */
#define FEED_ACCESS  L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;LS)"
#define FEED_STALE   500 /* ms without a word from the controller: let go of everything */

typedef struct {
    volatile LONG seq;
    volatile LONG tick; /* GetTickCount of the last write; 0 = never */
    UINT8 report[SBC_HID_PAD_LEN];
} PAD_FEED;

typedef struct { HANDLE section, event; PAD_FEED *data; } FEED;

static __inline void feed_close(FEED *f)
{
    if (f->data)    UnmapViewOfFile(f->data);
    if (f->section) CloseHandle(f->section);
    if (f->event)   CloseHandle(f->event);
    ZeroMemory(f, sizeof(*f));
}

/* 0 while there is none, which is the case until the service runs. */
static __inline int feed_open(FEED *f, int write)
{
    if (f->data) return 1;
    f->section = OpenFileMappingW(write ? FILE_MAP_READ | FILE_MAP_WRITE : FILE_MAP_READ, FALSE, FEED_SECTION);
    f->event = OpenEventW(write ? EVENT_MODIFY_STATE : SYNCHRONIZE, FALSE, FEED_EVENT);
    if (f->section && f->event) f->data = MapViewOfFile(f->section, write ? FILE_MAP_READ | FILE_MAP_WRITE : FILE_MAP_READ, 0, 0, sizeof(PAD_FEED));
    if (f->data) return 1;
    feed_close(f);
    return 0;
}

static __inline void feed_write(FEED *f, const UINT8 report[SBC_HID_PAD_LEN])
{
    LONG now = (LONG)GetTickCount();
    InterlockedOr(&f->data->seq, 1); /* not +1: a writer that died half way left it odd */
    CopyMemory(f->data->report, report, SBC_HID_PAD_LEN);
    f->data->tick = now ? now : 1;
    InterlockedIncrement(&f->data->seq);
    SetEvent(f->event);
}

/* 0 if there is nothing recent, or if it kept changing under our eyes. */
static __inline int feed_read(const FEED *f, UINT8 report[SBC_HID_PAD_LEN])
{
    int tries;
    for (tries = 0; tries < 8; tries++) {
        LONG before = f->data->seq, tick;
        MemoryBarrier();
        CopyMemory(report, (const void *)f->data->report, SBC_HID_PAD_LEN);
        tick = f->data->tick;
        MemoryBarrier();
        if (before & 1 || before != f->data->seq) { YieldProcessor(); continue; }
        return tick && (DWORD)GetTickCount() - (DWORD)tick < FEED_STALE && report[0] == SBC_HID_ID_PAD;
    }
    return 0;
}
