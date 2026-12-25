/*
 * Steel Battalion controller ("Mega Jockey 9000") protocol core.
 *
 * Plain C with no Windows dependencies: shared by the driver, mjctl and the
 * unit tests. See docs/PROTOCOL.md for how each fact was established.
 */
#ifndef SBC_H
#define SBC_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define SBC_VID 0x0A7B
#define SBC_PID 0xD000

#define SBC_DRIVER_VERSION_MAJOR 0
#define SBC_DRIVER_VERSION_MINOR 4

/* ---- USB side ---------------------------------------------------------- */

#define SBC_USB_IN_LEN  26 /* 00 1A <buttons:6> <axes:8 x u16le> <tuner> <gear> */
#define SBC_USB_OUT_LEN 22 /* 00 16 <lamps:20, one nibble each>                 */

/* Physical buttons, numbered by their bit position from byte 2 of the report. */
enum {
    SBC_BTN_MAIN_WEAPON, SBC_BTN_FIRE, SBC_BTN_LOCK_ON, SBC_BTN_EJECT,
    SBC_BTN_COCKPIT_HATCH, SBC_BTN_IGNITION, SBC_BTN_START, SBC_BTN_OPEN_CLOSE,
    SBC_BTN_MAP_ZOOM, SBC_BTN_MODE_SELECT, SBC_BTN_SUB_MONITOR, SBC_BTN_ZOOM_IN,
    SBC_BTN_ZOOM_OUT, SBC_BTN_FSS, SBC_BTN_MANIPULATOR, SBC_BTN_LINE_COLOR,
    SBC_BTN_WASHING, SBC_BTN_EXTINGUISHER, SBC_BTN_CHAFF, SBC_BTN_TANK_DETACH,
    SBC_BTN_OVERRIDE, SBC_BTN_NIGHT_SCOPE, SBC_BTN_F1, SBC_BTN_F2,
    SBC_BTN_F3, SBC_BTN_WEAPON_MAIN, SBC_BTN_WEAPON_SUB, SBC_BTN_MAGAZINE,
    SBC_BTN_COMM1, SBC_BTN_COMM2, SBC_BTN_COMM3, SBC_BTN_COMM4,
    SBC_BTN_COMM5, SBC_BTN_SIGHT_CHANGE, SBC_BTN_FILTER, SBC_BTN_OXYGEN,
    SBC_BTN_FUEL_FLOW, SBC_BTN_BUFFER_MATERIAL, SBC_BTN_VT_LOCATION,
    SBC_BTN_COUNT /* 39 */
};

/* Axes in the order both the USB report and our HID report carry them,
 * except that HID puts the middle pedal before the left one (see sbc.c). */
enum {
    SBC_AXIS_AIM_X, SBC_AXIS_AIM_Y, SBC_AXIS_ROTATION, SBC_AXIS_SIGHT_X,
    SBC_AXIS_SIGHT_Y, SBC_AXIS_PEDAL_LEFT, SBC_AXIS_PEDAL_MIDDLE,
    SBC_AXIS_PEDAL_RIGHT, SBC_AXIS_COUNT /* 8 */
};

/* Lamps are nibbles counted from byte 0 of the USB output report, low first.
 * Button b (EJECT..COMM5) has lamp b + 1; nibble 34 is not wired. */
#define SBC_LAMP_FIRST  4
#define SBC_LAMP_GEAR_R 35
#define SBC_LAMP_GEAR_N 36
#define SBC_LAMP_GEAR_1 37
#define SBC_LAMP_LAST   41
#define SBC_LAMP_MAX    15 /* brightest */

/* Gear lever byte; 0 means "between two gears". */
#define SBC_GEAR_R (-2)
#define SBC_GEAR_N (-1)

typedef struct {
    uint64_t buttons;               /* bit n = SBC_BTN_n                      */
    uint16_t axis[SBC_AXIS_COUNT];  /* unsigned; centred axes rest near 8000h */
    uint8_t  tuner;                 /* 0..15                                  */
    int8_t   gear;                  /* R -2, N -1, between 0, 1..5            */
} SBC_STATE;

/* Everything that is either on or off, in one numbering: the 39 buttons, then
 * gears R N 1-5, then tuner positions 0-15. Also the joystick button order. */
#define SBC_CTL_GEAR_R  39
#define SBC_CTL_TUNER_0 46
#define SBC_CTL_COUNT   62
uint64_t sbc_controls(const SBC_STATE *s);

/* Returns 1 and fills *s if raw is a well-formed input report, else 0. */
int sbc_parse(const uint8_t *raw, size_t len, SBC_STATE *s);

/* ---- Calibration ------------------------------------------------------- */

/* center == min marks a one-sided axis (pedal). Units are raw axis units. */
typedef struct {
    uint16_t min, center, max, deadzone;
} SBC_AXIS_CAL;

void     sbc_cal_defaults(SBC_AXIS_CAL cal[SBC_AXIS_COUNT]);
int      sbc_cal_valid(const SBC_AXIS_CAL *c);
uint16_t sbc_cal_apply(uint16_t v, const SBC_AXIS_CAL *c);

/* Measures calibration by watching the controls move, with no need to be told
 * what the user is doing. Feed it states; an axis is done once it has been to
 * its edges and, if it has a spring, has settled after leaving each of them.
 * The aiming lever has no spring: it gets plain end-to-end scaling. */
typedef struct {
    uint16_t lo, hi;            /* travel seen                                */
    uint16_t rest_lo, rest_hi;  /* where it settled; lo > hi until it has     */
    uint16_t still_at;          /* position it is currently holding           */
    uint32_t still_for;         /* ... for this many USB reports              */
    int8_t   from;              /* edge it left: -1, +1, or 0 once settled    */
    uint8_t  settled;           /* bit 0 from the low edge, bit 1 from high   */
} SBC_TRACK;

void sbc_track_init(SBC_TRACK t[SBC_AXIS_COUNT]);
/* reports: how many USB reports this state stands for (4 ms each). */
void sbc_track_feed(SBC_TRACK t[SBC_AXIS_COUNT], const SBC_STATE *s, uint32_t reports);
int  sbc_track_done(const SBC_TRACK *t, int axis);
/* Returns 0 and leaves *c untouched if there is too little to go on. */
int  sbc_track_result(const SBC_TRACK *t, int axis, SBC_AXIS_CAL *c);

/* ---- Automatic lights -------------------------------------------------- */

enum {
    SBC_LIGHTS_OFF    = 0,
    SBC_LIGHTS_SIMPLE = 1, /* a button is lit while it is held               */
    SBC_LIGHTS_GAME   = 2  /* behaves like the panel in Steel Battalion      */
};

typedef struct {
    uint8_t mode;    /* SBC_LIGHTS_*                              */
    uint8_t pressed; /* 0..15, button lamp while held             */
    uint8_t idle;    /* 0..15, button lamp otherwise              */
    uint8_t gear;    /* 0..15, lamp of the selected gear          */
    uint8_t startup; /* game mode only: 1 = play the start-up     */
    uint8_t nocombo; /* 1 = the mode switch combo is off          */
    uint64_t combo;  /* the buttons it takes, SBC_COMBO_ALLOWED   */
} SBC_SETTINGS;

void sbc_settings_defaults(SBC_SETTINGS *s);
int  sbc_settings_valid(const SBC_SETTINGS *s);

void sbc_out_init(uint8_t out[SBC_USB_OUT_LEN]);
void sbc_out_set_lamp(uint8_t out[SBC_USB_OUT_LEN], int lamp, uint8_t level);

/* Game mode. By default a re-implementation of how the panel behaves in Steel
 * Battalion, as far as it follows from the controls alone; see docs/LIGHTS.md.
 * A profile changes any part of it. Speeds are sixteenths of a brightness level
 * per frame, at 30 frames per second. */
#define SBC_LAMP_BUTTONS 30 /* Eject to Comm 5: the buttons that have a lamp */
#define SBC_MAX_STEPS    12

enum { /* what a button's lamp does. "On" means its button, or the control it
        * follows, is held. */
    SBC_DO_FLARE,        /* lights while on, then fades                       */
    SBC_DO_TOGGLE,       /* stays lit until switched on again                 */
    SBC_DO_STEADY,       /* always lit                                        */
    SBC_DO_PULSE,        /* always pulsing                                    */
    SBC_DO_DARK,         /* never lights                                      */
    SBC_DO_BLINK,        /* always blinking, hard on and off                  */
    SBC_DO_TOGGLE_PULSE, /* like toggle, but pulses while switched on         */
    SBC_DO_INVERT,       /* lit, dark while on                                */
    SBC_DO_PULSE_HELD,   /* pulses while on                                   */
    SBC_DO_COUNT
};

enum { /* start-up steps                arg          time                     */
    SBC_STEP_PRESS, /* pulse until pressed     button       seconds before moving on, 0 = never */
    SBC_STEP_PAUSE, /* do nothing              -            tenths of a second */
    SBC_STEP_SWEEP, /* run across the panel    SBC_SWEEP_*  frames per move, 1..30 */
    SBC_STEP_GLOW,  /* everything on, then out -            tenths of a second */
    SBC_STEP_WAVE,  /* a light show            SBC_WAVE_*   tenths of a second, 0 = until any button */
    SBC_STEP_FLASH, /* flash, dying away       -            1/time lost per frame, 2..60 */
    SBC_STEP_COUNT
};
enum { SBC_SWEEP_GAME, SBC_SWEEP_REVERSE, SBC_SWEEP_SCATTER, SBC_SWEEP_COUNT };
/* The two light shows in Line of Contact: its title screen, and a busier one. */
enum { SBC_WAVE_ROLL, SBC_WAVE_FLICKER, SBC_WAVE_COUNT };
enum { SBC_IDLE_NOTHING, SBC_IDLE_DARK, SBC_IDLE_WAVE, SBC_IDLE_BREATHE, SBC_IDLE_FLICKER, SBC_IDLE_COUNT };

typedef struct { uint8_t type, arg, time; } SBC_STEP;

#define SBC_DIM_SHARED 16 /* SBC_LIGHT.dim: use the shared idle brightness */

typedef struct {
    uint8_t does;                   /* SBC_DO_*                               */
    uint8_t bright;                 /* 0..15, scales the lamp when lit        */
    uint8_t dim;                    /* 0..15 when not lit, or SBC_DIM_SHARED  */
    uint8_t attack, release, pulse; /* 1..240, 0 = the shared speed           */
    uint8_t follows;                /* control + 1 that also works it, 0 none */
} SBC_LIGHT;

typedef struct {
    uint8_t   attack, release;  /* 1..240                                     */
    uint8_t   pulse;            /* 1..240                                     */
    uint8_t   restart;          /* button that replays start-up + 1, 0 = none */
    uint8_t   idle_minutes;     /* 0 = never                                  */
    uint8_t   idle_effect;      /* SBC_IDLE_*                                 */
    uint8_t   step_count;
    SBC_STEP  step[SBC_MAX_STEPS];
    SBC_LIGHT light[SBC_LAMP_BUTTONS]; /* from Eject                          */
} SBC_PROFILE;

void sbc_profile_defaults(SBC_PROFILE *f);
int  sbc_profile_valid(const SBC_PROFILE *f);

#define SBC_PANEL_LAMPS (SBC_LAMP_LAST - SBC_LAMP_FIRST + 1)
#define SBC_FULL        (SBC_LAMP_MAX * 16)
#define SBC_RUNNING     0xFF

typedef struct {
    uint8_t level;   /* 0..SBC_FULL */
    uint8_t mode;    /* internal    */
    uint8_t speed;
    uint8_t falling; /* second half of a pulse */
} SBC_LAMP;

typedef struct {
    SBC_LAMP lamp[SBC_PANEL_LAMPS];
    uint64_t seen;    /* controls on at any time since the last frame       */
    uint64_t held;    /* buttons down in the last frame                      */
    uint64_t lit_by;  /* buttons counted as held once links are followed     */
    uint64_t on;      /* toggles that are switched on                        */
    uint32_t quiet;   /* frames since anything was touched                   */
    uint32_t ticks;   /* frames since the beginning                          */
    uint16_t axis[SBC_AXIS_COUNT]; /* where the axes were last touched       */
    uint16_t divider; /* USB reports to frames                               */
    uint16_t clock;   /* frames in this step                                 */
    uint16_t jolt;    /* thousandths of a flash                              */
    uint8_t  jolt_div;
    uint8_t  step;    /* index into the profile's steps, or SBC_RUNNING      */
    uint8_t  startup, tuner;
    uint8_t  show;    /* light show covering the panel: SBC_WAVE_* + 1        */
    uint8_t  preview; /* 1 = idle lights now, until something is touched     */
    int8_t   gear;
} SBC_PANEL;

void sbc_panel_init(SBC_PANEL *p, int startup);
/* Call once per USB report (250 per second); runs frames at the game's 30. */
void sbc_panel_feed(SBC_PANEL *p, const SBC_PROFILE *f, const SBC_STATE *s);
void sbc_panel_frame(SBC_PANEL *p, const SBC_PROFILE *f, uint64_t controls);
/* Shows the idle lights until something changes from how it is in s. */
void sbc_panel_preview(SBC_PANEL *p, const SBC_STATE *s);

/* The panel as it should look now. */
void sbc_out_auto(uint8_t out[SBC_USB_OUT_LEN], const SBC_STATE *s,
                  const SBC_PANEL *p, const SBC_PROFILE *f, const SBC_SETTINGS *cfg);

/* ---- HID side ---------------------------------------------------------- */

/* Report 1, joystick collection: 8 axes, 62 buttons.
 * Buttons 1-39 are the physical ones, 40-46 gear R,N,1-5, 47-62 tuner 0-15. */
/* Report 1, input: the joystick. 8 x u16le axes, then 62 button bits. */
#define SBC_HID_ID_INPUT       1
#define SBC_HID_INPUT_LEN      25 /* id + 16 + 8 */

/* Report 2, output: application-controlled lights.
 * [1]    hold: 0 = give lights back to the driver, 1..254 = keep for that many
 *        tenths of a second, 255 = keep until released
 * [2..21] lamps, laid out exactly as bytes 2..21 of the USB output report     */
#define SBC_HID_ID_LAMPS       2
#define SBC_HID_LAMPS_LEN      22
#define SBC_HOLD_RELEASE       0
#define SBC_HOLD_FOREVER       255

#define SBC_FLAG_SAVE          0x01 /* also persist across replug and reboot  */
#define SBC_FLAG_RESTART       0x02 /* reports 3 and 6: play start-up again   */
#define SBC_FLAG_IDLE_NOW      0x04 /* report 6: idle lights until touched    */
#define SBC_FLAG_SKIP          0x08 /* report 6: end start-up now             */

/* Report 3, feature: [1] flags, [2] mode, [3] pressed, [4] idle, [5] gear,
 * [6] startup, [7] nocombo, [8..12] the combo's buttons, bit n = button n, or
 * all 0 for the usual four                                                  */
#define SBC_HID_ID_SETTINGS    3
#define SBC_HID_SETTINGS_LEN   13

/* Report 4, feature: [1] flags, then 8 x {min, center, max, deadzone} u16le */
#define SBC_HID_ID_CAL         4
#define SBC_HID_CAL_LEN        66

/* Report 5, read-only feature: [1] major, [2] minor, [3] 1 if an application
 * holds the lights, [4] start-up step or SBC_RUNNING, [5..8] USB report counter
 * u32le, [9..34] last raw report, [35..54] lamps now, laid out as in report 2,
 * [55] times the mode switch combo was held, [56] SBC_HAS_*, [57] 1 if the map
 * needs other devices than those: the USB device has to be restarted */
#define SBC_HID_ID_STATUS      5
#define SBC_HID_STATUS_LEN     58

/* Report 6, feature: [1] flags, then the profile: attack, release, pulse,
 * restart, idle minutes, idle effect, step count, 12 x {type, arg, time},
 * 30 x {does, bright, dim, attack, release, pulse, follows} */
#define SBC_HID_ID_PROFILE     6
#define SBC_HID_PROFILE_LEN    (2 + 7 + 3 * SBC_MAX_STEPS + 7 * SBC_LAMP_BUTTONS)
#define SBC_PROFILE_V03_LEN    (2 + 7 + 3 * SBC_MAX_STEPS + SBC_LAMP_BUTTONS)

/* Report 7, input: a keyboard. [1] modifiers E0..E7, [2..15] keys 04..73 */
#define SBC_HID_ID_KEYS        7
#define SBC_HID_KEYS_LEN       16
#define SBC_KEY_FIRST          0x04
#define SBC_KEY_LAST           0x73

/* Report 8, feature: [1] flags, [2] SBC_MAP_*, 62 x {kind | when << 4, code},
 * 8 x {kind, a, b, level}. Always saved. */
#define SBC_HID_ID_MAP         8
#define SBC_HID_MAP_LEN        (3 + 2 * SBC_CTL_COUNT + 4 * SBC_AXIS_COUNT)

/* Report 9, input: a gamepad in the shape Windows' xinputhid.sys understands.
 * 4 x u16le sticks (centre 8000h), 2 x u16le triggers (0..1023), hat 1..8 or 0,
 * then 11 button bits */
#define SBC_HID_ID_PAD         9
#define SBC_HID_PAD_LEN        16

/* Report 10, output: vibration, in the shape Xbox controllers use. xinputhid.sys
 * does not start without it. There are no motors; the driver ignores it. */
#define SBC_HID_ID_RUMBLE      10
#define SBC_HID_RUMBLE_LEN     9

/* Windows wants every feature transfer to use the longest report's length. */
#define SBC_HID_FEATURE_MAX    SBC_HID_PROFILE_LEN

/* ---- What each control sends -------------------------------------------- */

enum { SBC_SEND_JOY, SBC_SEND_NOTHING, SBC_SEND_KEY, SBC_SEND_PAD, SBC_SEND_COUNT };
enum { SBC_WHILE_ON, SBC_TAP_ON, SBC_TAP_BOTH, SBC_WHEN_COUNT };

enum { /* SBC_SEND_PAD codes for controls */
    SBC_PAD_A, SBC_PAD_B, SBC_PAD_X, SBC_PAD_Y, SBC_PAD_LB, SBC_PAD_RB, SBC_PAD_BACK,
    SBC_PAD_START, SBC_PAD_LS, SBC_PAD_RS, SBC_PAD_GUIDE, SBC_PAD_UP, SBC_PAD_DOWN,
    SBC_PAD_LEFT, SBC_PAD_RIGHT, SBC_PAD_LT, SBC_PAD_RT, SBC_PAD_COUNT
};
enum { /* SBC_SEND_PAD codes for axes */
    SBC_PAD_LX, SBC_PAD_LY, SBC_PAD_RX, SBC_PAD_RY, SBC_PAD_AXIS_LT, SBC_PAD_AXIS_RT, SBC_PAD_AXES
};

typedef struct {
    uint8_t kind; /* SBC_SEND_*                                               */
    uint8_t when; /* SBC_WHILE_ON or SBC_TAP_*                                */
    uint8_t code; /* joystick button 1..62, HID key usage, or SBC_PAD_*       */
} SBC_ACTION;

typedef struct {
    uint8_t kind;  /* SBC_SEND_*                                              */
    uint8_t a, b;  /* key: usages for the low and high end, 0 = none
                    * pad: SBC_PAD_LX.., 1 = reversed                         */
    uint8_t level; /* key: percent of the way before it counts, 5..95         */
} SBC_AXIS_ACTION;

#define SBC_MAP_NO_JOYSTICK 0x01 /* hide the joystick from Windows */

typedef struct {
    uint8_t         flags;
    SBC_ACTION      control[SBC_CTL_COUNT];
    SBC_AXIS_ACTION axis[SBC_AXIS_COUNT];
} SBC_MAP;

void sbc_map_defaults(SBC_MAP *m);
int  sbc_map_valid(const SBC_MAP *m);

/* The devices Windows sees for a map; it needs a new descriptor to change them. */
#define SBC_HAS_JOY 1
#define SBC_HAS_PAD 2
#define SBC_HAS_KEY 4
uint8_t sbc_map_devices(const SBC_MAP *m);

#define SBC_TAP_REPORTS 20 /* a tap lasts 80 ms */

typedef struct {
    uint64_t was;                  /* controls on in the last report          */
    uint8_t  tap[SBC_CTL_COUNT];   /* reports left of a tap                   */
    uint8_t  ready;                /* was is meaningful                       */
    uint8_t  axis_on[SBC_AXIS_COUNT]; /* bit 0 low end, bit 1 high end        */
} SBC_MAPPER;

typedef struct {
    uint8_t joy[SBC_HID_INPUT_LEN];
    uint8_t keys[SBC_HID_KEYS_LEN];
    uint8_t pad[SBC_HID_PAD_LEN];
} SBC_REPORTS;

void sbc_reports_neutral(SBC_REPORTS *r);
/* Call once per USB report with a zeroed mapper to begin with. */
void sbc_map_run(SBC_MAPPER *w, const SBC_MAP *m, const SBC_STATE *s,
                 const SBC_AXIS_CAL cal[SBC_AXIS_COUNT], SBC_REPORTS *r);

/* Buttons held together ask for a mode switch: unless changed, these four. At
 * least two, and none of the toggle switches, which stay on by themselves. */
#define SBC_COMBO ((1ULL << SBC_BTN_EJECT) | (1ULL << SBC_BTN_COCKPIT_HATCH) | \
                   (1ULL << SBC_BTN_IGNITION) | (1ULL << SBC_BTN_START))
#define SBC_COMBO_ALLOWED ((1ULL << SBC_BTN_FILTER) - 1)
#define SBC_COMBO_MS 1500

typedef struct {
    uint16_t held, slip; /* USB reports, 4 ms each */
    uint8_t  armed;      /* they have all been let go of since the last switch */
} SBC_COMBO_WATCH;

/* Feed it every report, zeroed to begin with. Returns 1 once when the combo has
 * been held long enough. A finger may slip off for a moment; and after a switch
 * all of the buttons must be let go first, or holding on would switch back. */
int  sbc_combo_feed(SBC_COMBO_WATCH *w, uint64_t combo, uint64_t buttons);
/* Blinks the combo's own lamps while it is being held. */
void sbc_combo_lamps(const SBC_COMBO_WATCH *w, uint64_t combo, uint8_t out[SBC_USB_OUT_LEN]);

#define SBC_HID_DESCRIPTOR_MAX 512
size_t sbc_hid_descriptor(uint8_t out[SBC_HID_DESCRIPTOR_MAX], uint8_t devices);

/* Encoders take a full report buffer including the report ID byte.
 * Decoders return 0 and leave *s / cal untouched if the content is invalid. */
void sbc_settings_encode(uint8_t out[SBC_HID_SETTINGS_LEN], const SBC_SETTINGS *s, uint8_t flags);
int  sbc_settings_decode(const uint8_t *in, size_t len, SBC_SETTINGS *s, uint8_t *flags);
void sbc_profile_encode(uint8_t out[SBC_HID_PROFILE_LEN], const SBC_PROFILE *f, uint8_t flags);
int  sbc_profile_decode(const uint8_t *in, size_t len, SBC_PROFILE *f, uint8_t *flags);
/* Reads what driver 0.3 saved. */
int  sbc_profile_upgrade(const uint8_t *in, size_t len, SBC_PROFILE *f);
void sbc_map_encode(uint8_t out[SBC_HID_MAP_LEN], const SBC_MAP *m, uint8_t flags);
int  sbc_map_decode(const uint8_t *in, size_t len, SBC_MAP *m, uint8_t *flags);
void sbc_cal_encode(uint8_t out[SBC_HID_CAL_LEN], const SBC_AXIS_CAL cal[SBC_AXIS_COUNT], uint8_t flags);
int  sbc_cal_decode(const uint8_t *in, size_t len, SBC_AXIS_CAL cal[SBC_AXIS_COUNT], uint8_t *flags);

extern const char *const sbc_button_names[SBC_BTN_COUNT];
extern const char *const sbc_axis_names[SBC_AXIS_COUNT];

#ifdef __cplusplus
}
#endif
#endif
