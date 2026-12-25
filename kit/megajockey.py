"""Lights of the Mega Jockey 9000 (Steel Battalion controller) from Python.

Needs only Python 3 on Windows and the Mega Jockey 9000 driver 0.5 or later.
Copy this file next to your script:

    from megajockey import Panel, BLINK

    with Panel() as panel:
        panel.light(["Main Weapon Control"], level=15, effect=BLINK, seconds=3)
        panel.play("alarm", seconds=2)

What you light goes on top of what the panel does by itself, and only for as long
as you say. Everything else carries on as usual, so nothing has to be put back.
"""
import ctypes
from ctypes import wintypes

STEADY, BLINK, PULSE = 0, 1, 2
FOREVER = 25.5  # until you call release(), or the controller is unplugged

LAMPS = [
    "Eject", "Cockpit Hatch", "Ignition", "Start", "Open/Close", "Map Zoom In/Out", "Mode Select",
    "Sub Monitor Mode", "Zoom In", "Zoom Out", "Forecast Shooting System", "Manipulator",
    "Line Color Change", "Washing", "Extinguisher", "Chaff", "Tank Detach", "Override", "Night Scope",
    "F1", "F2", "F3", "Main Weapon Control", "Sub Weapon Control", "Magazine Change",
    "Comm 1", "Comm 2", "Comm 3", "Comm 4", "Comm 5", None,
    "Gear R", "Gear N", "Gear 1", "Gear 2", "Gear 3", "Gear 4", "Gear 5",
]
ALL = [name for name in LAMPS if name]
SHOWS = ["title", "flicker", "radar", "alarm", "ammo", "own"]

_REPORT = 22  # Windows wants every output report to be as long as the longest


class NotFound(Exception):
    """No controller with this driver is plugged in, or it is in Steelbound / xemu mode."""


def _tenths(seconds):
    return max(0, min(255, round(seconds * 10)))


def light_report(lamps, level=15, effect=STEADY, seconds=1.0):
    bits = 0
    for name in lamps:
        if name not in ALL:
            raise ValueError(f"There is no light called {name!r}")
        bits |= 1 << LAMPS.index(name)
    if not 0 <= level <= 15 or effect not in (STEADY, BLINK, PULSE):
        raise ValueError("level is 0 to 15, effect one of STEADY, BLINK, PULSE")
    return bytes([17, _tenths(seconds), level | effect << 4]) + bits.to_bytes(5, "little")


def show_report(show, seconds=1.0):
    return bytes([18, _tenths(seconds), SHOWS.index(show)])


class Panel:
    def __init__(self):
        self._handle = _open()

    def light(self, lamps, level=15, effect=STEADY, seconds=1.0):
        """Lights some lamps. Level 0 keeps them dark. Up to 25 seconds, or FOREVER."""
        self._send(light_report(lamps, level, effect, seconds))

    def release(self, lamps=ALL):
        """Gives lamps back at once."""
        self._send(light_report(lamps, 0, STEADY, 0))

    def play(self, show, seconds=1.0):
        """Plays one of SHOWS. "ammo" uses three lamps only; "own" is the user's own show."""
        self._send(show_report(show, seconds))

    def stop(self):
        self._send(show_report("title", 0))

    def close(self):
        if self._handle:
            _k32.CloseHandle(self._handle)
            self._handle = None

    def _send(self, report):
        written = wintypes.DWORD()
        if not self._handle or not _k32.WriteFile(self._handle, report.ljust(_REPORT, b"\0"), _REPORT, ctypes.byref(written), None):
            self.close()
            raise NotFound("The controller has gone")

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()


# ---- Finding the driver's control interface ---------------------------------

_hid = ctypes.WinDLL("hid")
_setup = ctypes.WinDLL("setupapi", use_last_error=True)
_k32 = ctypes.WinDLL("kernel32", use_last_error=True)
_INVALID = ctypes.c_void_p(-1).value


class _Guid(ctypes.Structure):
    _fields_ = [("data", ctypes.c_byte * 16)]


class _Interface(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("guid", _Guid), ("flags", wintypes.DWORD), ("reserved", ctypes.c_void_p)]


class _Detail(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("path", wintypes.WCHAR * 512)]


class _Caps(ctypes.Structure):
    _fields_ = [("usage", wintypes.USHORT), ("page", wintypes.USHORT), ("lengths", wintypes.USHORT * 3), ("rest", wintypes.USHORT * 27)]


_setup.SetupDiGetClassDevsW.restype = ctypes.c_void_p
_setup.SetupDiGetClassDevsW.argtypes = [ctypes.POINTER(_Guid), wintypes.LPCWSTR, wintypes.HWND, wintypes.DWORD]
_setup.SetupDiEnumDeviceInterfaces.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(_Guid), wintypes.DWORD, ctypes.POINTER(_Interface)]
_setup.SetupDiGetDeviceInterfaceDetailW.argtypes = [ctypes.c_void_p, ctypes.POINTER(_Interface), ctypes.POINTER(_Detail), wintypes.DWORD, ctypes.c_void_p, ctypes.c_void_p]
_setup.SetupDiDestroyDeviceInfoList.argtypes = [ctypes.c_void_p]
_k32.CreateFileW.restype = ctypes.c_void_p
_k32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
_k32.CloseHandle.argtypes = [ctypes.c_void_p]
_k32.WriteFile.argtypes = [ctypes.c_void_p, ctypes.c_char_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), ctypes.c_void_p]
_hid.HidD_GetPreparsedData.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p)]
_hid.HidD_FreePreparsedData.argtypes = [ctypes.c_void_p]
_hid.HidP_GetCaps.argtypes = [ctypes.c_void_p, ctypes.POINTER(_Caps)]


def _open():
    guid = _Guid()
    _hid.HidD_GetHidGuid(ctypes.byref(guid))
    found = _setup.SetupDiGetClassDevsW(ctypes.byref(guid), None, None, 0x12)  # present, interfaces
    try:
        item = _Interface(size=ctypes.sizeof(_Interface))
        index = 0
        while _setup.SetupDiEnumDeviceInterfaces(found, None, ctypes.byref(guid), index, ctypes.byref(item)):
            index += 1
            detail = _Detail(size=8 if ctypes.sizeof(ctypes.c_void_p) == 8 else 6)
            if not _setup.SetupDiGetDeviceInterfaceDetailW(found, ctypes.byref(item), ctypes.byref(detail), ctypes.sizeof(detail), None, None):
                continue
            if "vid_0a7b&pid_d000" not in detail.path.lower():
                continue
            handle = _k32.CreateFileW(detail.path, 0xC0000000, 3, None, 3, 0, None)
            if handle in (None, _INVALID):
                continue
            data, caps = ctypes.c_void_p(), _Caps()
            if _hid.HidD_GetPreparsedData(handle, ctypes.byref(data)):
                _hid.HidP_GetCaps(data, ctypes.byref(caps))
                _hid.HidD_FreePreparsedData(data)
            if caps.page == 0xFF00:
                return handle
            _k32.CloseHandle(handle)
    finally:
        _setup.SetupDiDestroyDeviceInfoList(found)
    raise NotFound("No Mega Jockey 9000 with driver 0.5 or later was found")


if __name__ == "__main__":
    import time
    with Panel() as panel:
        print("Comm 1 to 5, then the alarm")
        for n in range(1, 6):
            panel.light([f"Comm {n}"], seconds=1.5)
            time.sleep(0.3)
        time.sleep(1)
        panel.play("alarm", seconds=2)
