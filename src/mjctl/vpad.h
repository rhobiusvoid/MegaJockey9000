/* The Xbox controller as a device of its own. See ../driver/pad.c for why. */
#pragma once
#include <windows.h>

/* Creates the device and the memory that feeds it. It is gone as soon as
 * vpad_stop is called or this program ends, and is never there after a restart
 * of Windows until somebody creates it again. Returns 0 or an error code. */
HRESULT vpad_start(void);
void    vpad_stop(void);
int     vpad_running(void);
/* Windows wants to restart the gamepad, which happens while it installs its driver
 * and some program already has it open. XInput does not work until it is made anew. */
int     vpad_stale(void);
