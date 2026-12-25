#include "sbc.h"
#include <string.h>

static uint16_t rd16(const uint8_t *p) { return (uint16_t)(p[0] | (p[1] << 8)); }
static void wr16(uint8_t *p, uint16_t v) { p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); }

const char *const sbc_button_names[SBC_BTN_COUNT] = {
    "Main Weapon", "Fire", "Lock On", "Eject", "Cockpit Hatch", "Ignition", "Start",
    "Open/Close", "Map Zoom In/Out", "Mode Select", "Sub Monitor Mode", "Zoom In", "Zoom Out",
    "Forecast Shooting System", "Manipulator", "Line Color Change", "Washing", "Extinguisher",
    "Chaff", "Tank Detach", "Override", "Night Scope", "F1", "F2", "F3", "Main Weapon Control",
    "Sub Weapon Control", "Magazine Change", "Comm 1", "Comm 2", "Comm 3", "Comm 4", "Comm 5",
    "Sight Change", "Filter Control", "Oxygen Supply", "Fuel Flow Rate", "Buffer Material",
    "VT Location Measurement"
};

const char *const sbc_axis_names[SBC_AXIS_COUNT] = {
    "Aim X", "Aim Y", "Rotation", "Sight X", "Sight Y",
    "Left pedal", "Middle pedal", "Right pedal"
};

int sbc_parse(const uint8_t *raw, size_t len, SBC_STATE *s)
{
    int i;
    if (len < SBC_USB_IN_LEN || raw[0] != 0x00 || raw[1] != SBC_USB_IN_LEN) return 0;

    s->buttons = 0;
    for (i = 0; i < 5; i++) s->buttons |= (uint64_t)raw[2 + i] << (8 * i);
    /* Bit 39 is always set on real hardware and is not a control. */
    s->buttons &= (1ULL << SBC_BTN_COUNT) - 1;

    for (i = 0; i < SBC_AXIS_COUNT; i++) s->axis[i] = rd16(raw + 8 + 2 * i);
    /* Rotation and sight are two's complement; make every axis unsigned. */
    s->axis[SBC_AXIS_ROTATION] ^= 0x8000;
    s->axis[SBC_AXIS_SIGHT_X]  ^= 0x8000;
    s->axis[SBC_AXIS_SIGHT_Y]  ^= 0x8000;

    s->tuner = raw[24] & 0x0F;
    s->gear  = (int8_t)raw[25];
    return 1;
}

/* ---- Calibration ------------------------------------------------------- */

void sbc_cal_defaults(SBC_AXIS_CAL cal[SBC_AXIS_COUNT])
{
    int i;
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        int pedal = i >= SBC_AXIS_PEDAL_LEFT;
        cal[i].min      = 0;
        cal[i].center   = pedal ? 0 : 0x8000;
        cal[i].max      = 0xFFC0; /* 10-bit ADC in the top bits */
        cal[i].deadzone = pedal ? 0x0200 : 0;
    }
    /* Spring-centred controls. A real rotation lever was seen to settle up to
     * 0A40h away from the middle, and that must not read as a turn. */
    cal[SBC_AXIS_ROTATION].deadzone = 0x0C00;
    cal[SBC_AXIS_SIGHT_X].deadzone  = 0x0C00;
    cal[SBC_AXIS_SIGHT_Y].deadzone  = 0x0C00;
}

int sbc_cal_valid(const SBC_AXIS_CAL *c)
{
    if (c->min >= c->max) return 0;
    if (c->center == c->min) return (uint32_t)c->min + c->deadzone < c->max;
    return c->center > c->min && c->center < c->max &&
           c->deadzone < c->center - c->min && c->deadzone < c->max - c->center;
}

uint16_t sbc_cal_apply(uint16_t v, const SBC_AXIS_CAL *c)
{
    uint32_t lo, hi;
    if (v >= c->max) return 0xFFFF;
    if (c->center == c->min) {
        lo = (uint32_t)c->min + c->deadzone;
        if (v <= lo) return 0;
        return (uint16_t)((v - lo) * 0xFFFFu / (c->max - lo));
    }
    if (v <= c->min) return 0;
    lo = (uint32_t)c->center - c->deadzone;
    hi = (uint32_t)c->center + c->deadzone;
    if (v < lo) return (uint16_t)((uint32_t)(v - c->min) * 0x8000u / (lo - c->min));
    if (v <= hi) return 0x8000;
    return (uint16_t)(0x8000u + (v - hi) * 0x7FFFu / (c->max - hi));
}

#define TRACK_EDGE  0x6000 /* this far from the middle counts as an edge       */
#define TRACK_REST  0x1800 /* springs settle well within this of their centre  */
#define TRACK_JITTER 0x0180
#define TRACK_STILL 50     /* reports, 0.2 s                                   */

static int is_aim(int axis)   { return axis == SBC_AXIS_AIM_X || axis == SBC_AXIS_AIM_Y; }
static int is_pedal(int axis) { return axis >= SBC_AXIS_PEDAL_LEFT; }

void sbc_track_init(SBC_TRACK t[SBC_AXIS_COUNT])
{
    int i;
    memset(t, 0, sizeof(SBC_TRACK) * SBC_AXIS_COUNT);
    for (i = 0; i < SBC_AXIS_COUNT; i++) t[i].lo = t[i].rest_lo = 0xFFFF;
}

void sbc_track_feed(SBC_TRACK t[SBC_AXIS_COUNT], const SBC_STATE *s, uint32_t reports)
{
    int i;
    for (i = 0; i < SBC_AXIS_COUNT; i++, t++) {
        uint16_t v = s->axis[i];
        int32_t  off = (int32_t)v - (is_pedal(i) ? 0 : 0x8000);
        int32_t  moved = (int32_t)v - t->still_at;

        if (v < t->lo) t->lo = v;
        if (v > t->hi) t->hi = v;
        if (off >= TRACK_EDGE)       t->from = 1;
        else if (off <= -TRACK_EDGE) t->from = -1;

        if (moved > TRACK_JITTER || moved < -TRACK_JITTER) { t->still_at = v; t->still_for = 0; }
        else t->still_for += reports;

        /* Count each return from an edge once, when it has come to a stop. */
        if (t->from && t->still_for >= TRACK_STILL && off < TRACK_REST && off > -TRACK_REST) {
            if (v < t->rest_lo) t->rest_lo = v;
            if (v > t->rest_hi) t->rest_hi = v;
            t->settled |= t->from < 0 ? 1 : 2;
            t->from = 0;
        }
    }
}

int sbc_track_done(const SBC_TRACK *t, int axis)
{
    if (is_aim(axis)) return t->lo <= 0x8000 - TRACK_EDGE && t->hi >= 0x8000 + TRACK_EDGE;
    return t->settled == (is_pedal(axis) ? 2 : 3);
}

int sbc_track_result(const SBC_TRACK *t, int axis, SBC_AXIS_CAL *c)
{
    SBC_AXIS_CAL def[SBC_AXIS_COUNT], r;
    uint32_t margin, slop;

    if (t->hi < t->lo || t->hi - t->lo < 0x4000) return 0;
    margin = (uint32_t)(t->hi - t->lo) / 64; /* so that full travel is reachable */
    r.min = (uint16_t)(t->lo + margin);
    r.max = (uint16_t)(t->hi - margin);

    if (is_aim(axis)) {
        r.center = (uint16_t)(((uint32_t)r.min + r.max) / 2);
        r.deadzone = 0;
    } else {
        if (!t->settled) return 0;
        sbc_cal_defaults(def);
        if (is_pedal(axis)) {
            r.min = r.center = t->rest_lo;
            slop = (uint32_t)t->rest_hi - t->rest_lo + 0x100;
        } else {
            r.center = (uint16_t)(((uint32_t)t->rest_lo + t->rest_hi) / 2);
            slop = (uint32_t)(t->rest_hi - t->rest_lo) / 2 + 0x100;
        }
        r.deadzone = (uint16_t)(slop > def[axis].deadzone ? slop : def[axis].deadzone);
    }
    if (!sbc_cal_valid(&r)) return 0;
    *c = r;
    return 1;
}

/* ---- Lights ------------------------------------------------------------ */

void sbc_settings_defaults(SBC_SETTINGS *s)
{
    memset(s, 0, sizeof(*s));
    s->combo   = SBC_COMBO;
    s->mode    = SBC_LIGHTS_GAME;
    s->pressed = SBC_LAMP_MAX;
    s->idle    = 0;
    s->gear    = SBC_LAMP_MAX;
    s->startup = 1;
}

int sbc_settings_valid(const SBC_SETTINGS *s)
{
    return s->mode <= SBC_LIGHTS_GAME && s->startup <= 1 && s->nocombo <= 1 && s->pressed <= SBC_LAMP_MAX &&
           s->idle <= SBC_LAMP_MAX && s->gear <= SBC_LAMP_MAX &&
           !(s->combo & ~SBC_COMBO_ALLOWED) && s->combo & (s->combo - 1); /* two or more */
}

int sbc_combo_feed(SBC_COMBO_WATCH *w, uint64_t combo, uint64_t buttons)
{
    if (!(buttons & combo)) { w->armed = 1; w->held = w->slip = 0; return 0; }
    if (!w->armed) return 0;
    if ((buttons & combo) != combo) {
        if (w->held && ++w->slip > 200 / 4) w->held = w->slip = 0;
        return 0;
    }
    w->slip = 0;
    if (++w->held < SBC_COMBO_MS / 4) return 0;
    w->held = 0;
    w->armed = 0;
    return 1;
}

void sbc_combo_lamps(const SBC_COMBO_WATCH *w, uint64_t combo, uint8_t out[SBC_USB_OUT_LEN])
{
    int lamp;
    if (w->held < 200 / 4) return; /* not for a passing touch */
    for (lamp = SBC_LAMP_FIRST; lamp < SBC_LAMP_FIRST + SBC_LAMP_BUTTONS; lamp++)
        if (combo >> (lamp - 1) & 1) sbc_out_set_lamp(out, lamp, w->held / 25 & 1 ? 0 : SBC_LAMP_MAX);
}

void sbc_out_init(uint8_t out[SBC_USB_OUT_LEN])
{
    memset(out, 0, SBC_USB_OUT_LEN);
    out[1] = SBC_USB_OUT_LEN;
}

void sbc_out_set_lamp(uint8_t out[SBC_USB_OUT_LEN], int lamp, uint8_t level)
{
    uint8_t *b;
    if (lamp < SBC_LAMP_FIRST || lamp > SBC_LAMP_LAST) return;
    if (level > SBC_LAMP_MAX) level = SBC_LAMP_MAX;
    b = &out[lamp / 2];
    *b = (lamp & 1) ? (uint8_t)((*b & 0x0F) | (level << 4)) : (uint8_t)((*b & 0xF0) | level);
}

void sbc_profile_defaults(SBC_PROFILE *f)
{
    static const SBC_STEP steps[] = {
        { SBC_STEP_PRESS, SBC_BTN_COCKPIT_HATCH, 0 },
        { SBC_STEP_PAUSE, 0, 8 },
        { SBC_STEP_PRESS, SBC_BTN_IGNITION, 0 },
        { SBC_STEP_PAUSE, 0, 10 },
        { SBC_STEP_SWEEP, SBC_SWEEP_GAME, 4 },
        { SBC_STEP_GLOW,  0, 3 },
        { SBC_STEP_PRESS, SBC_BTN_START, 0 },
        { SBC_STEP_FLASH, 0, 5 },
    };
    static const uint8_t toggles[] = {
        SBC_BTN_FSS, SBC_BTN_MANIPULATOR, SBC_BTN_OVERRIDE, SBC_BTN_NIGHT_SCOPE
    };
    int i;
    memset(f, 0, sizeof(*f));
    f->attack = 4 * 16;
    f->release = 1 * 16;
    f->pulse = 2 * 16;
    f->restart = SBC_BTN_EJECT + 1;
    f->step_count = sizeof(steps) / sizeof(*steps);
    memcpy(f->step, steps, sizeof(steps));
    for (i = 0; i < SBC_LAMP_BUTTONS; i++) {
        f->light[i].bright = SBC_LAMP_MAX;
        f->light[i].dim = SBC_DIM_SHARED;
    }
    for (i = 0; i < (int)sizeof(toggles); i++) f->light[toggles[i] - SBC_BTN_EJECT].does = SBC_DO_TOGGLE;
}

static int has_lamp(int button) { return button >= SBC_BTN_EJECT && button <= SBC_BTN_COMM5; }

int sbc_profile_valid(const SBC_PROFILE *f)
{
    int i;
    if (!f->attack || f->attack > SBC_FULL || !f->release || f->release > SBC_FULL ||
        !f->pulse || f->pulse > SBC_FULL || f->restart > SBC_BTN_COUNT ||
        f->idle_effect >= SBC_IDLE_COUNT || f->step_count > SBC_MAX_STEPS) return 0;
    for (i = 0; i < f->step_count; i++) {
        const SBC_STEP *s = &f->step[i];
        if (s->type >= SBC_STEP_COUNT) return 0;
        if (s->type == SBC_STEP_PRESS && !has_lamp(s->arg)) return 0;
        if (s->type == SBC_STEP_WAVE && s->arg >= SBC_WAVE_COUNT) return 0;
        if (s->type == SBC_STEP_SWEEP && (s->arg >= SBC_SWEEP_COUNT || !s->time || s->time > 30)) return 0;
        if (s->type == SBC_STEP_FLASH && (s->time < 2 || s->time > 60)) return 0;
    }
    for (i = 0; i < SBC_LAMP_BUTTONS; i++) {
        const SBC_LIGHT *l = &f->light[i];
        if (l->does >= SBC_DO_COUNT || l->bright > SBC_LAMP_MAX || l->dim > SBC_DIM_SHARED ||
            l->attack > SBC_FULL || l->release > SBC_FULL || l->pulse > SBC_FULL || l->follows > SBC_CTL_COUNT) return 0;
    }
    return 1;
}

enum { LAMP_FADE = 0, LAMP_UP, LAMP_DOWN, LAMP_PULSE, LAMP_DARK };

static void lamp_set(SBC_PANEL *p, int button, uint8_t mode, uint8_t speed)
{
    SBC_LAMP *l = &p->lamp[button + 1 - SBC_LAMP_FIRST];
    l->mode = mode;
    l->speed = speed;
}

static void lamp_set_all(SBC_PANEL *p, uint8_t mode, uint8_t speed)
{
    int b;
    for (b = SBC_BTN_EJECT; b <= SBC_BTN_COMM5; b++) lamp_set(p, b, mode, speed);
}

static uint8_t clamp(int v) { return (uint8_t)(v < 0 ? 0 : v > SBC_FULL ? SBC_FULL : v); }

/* One frame of one lamp. Holding its button beats everything but darkness. */
static void lamp_step(SBC_LAMP *l, int held, int attack, int release)
{
    int v = l->level;
    if (l->mode == LAMP_DARK) v -= release;
    else if (held) v += attack;
    else switch (l->mode) {
    case LAMP_FADE: v -= release; break;
    case LAMP_UP:   v += l->speed; break;
    case LAMP_DOWN: v -= l->speed; break;
    case LAMP_PULSE:
        v += l->falling ? -(int)l->speed : l->speed;
        if (v >= SBC_FULL) l->falling = 1;
        else if (v <= 0)   l->falling = 0;
        break;
    }
    l->level = clamp(v);
}

void sbc_panel_init(SBC_PANEL *p, int startup)
{
    memset(p, 0, sizeof(*p));
    p->startup = startup != 0;
    p->step = startup ? 0 : SBC_RUNNING;
}

/* A lamp level from the sine of a phase where 65536 is a full turn. The negative
 * half is dark, and as in the game the top is cut off: a peak stays at 15 for a
 * while. Bhaskara's approximation, good to 0.2 %. */
static uint8_t wave_level(uint32_t phase)
{
    uint32_t x = phase & 0xFFFF, q;
    if (x >= 0x8000) return 0;
    q = x * (0x8000 - x) >> 15;
    return clamp((int)(256 * 16 * q / (5 * 0x8000 - 4 * q)));
}

/* Line of Contact moves both shows 0.2 radians a frame and sets each lamp 0.6
 * (title screen) or 3.7 radians further on than the last. */
static uint8_t show_level(int wave, uint32_t frame, int i)
{
    return wave_level(frame * 2086u + (uint32_t)i * (wave == SBC_WAVE_ROLL ? 6258u : 38593u));
}

/* The game's sweep: every few frames the next buttons light for a moment. */
#define SWEEP_GROUPS 21
static int sweep_group(int button, int order)
{
    static const uint8_t game[SBC_LAMP_BUTTONS] = {
        /* Eject */ 20, /* Hatch */ 19, /* Ignition */ 18, /* Start */ 17,
        /* Open/Close, Map Zoom */ 16, 16, /* Mode, Sub Monitor */ 15, 15, /* Zoom */ 14, 14,
        /* FSS */ 11, /* Manipulator */ 12, /* Line Color */ 13, /* Washing */ 5,
        /* Extinguisher */ 7, /* Chaff */ 9, /* Tank Detach */ 11, /* Override */ 12,
        /* Night Scope */ 13, /* F1-F3 */ 11, 12, 13, /* Main, Sub, Magazine */ 6, 8, 10,
        /* Comm 1-5 */ 0, 1, 2, 3, 4
    };
    int i = button - SBC_BTN_EJECT;
    if (order == SBC_SWEEP_REVERSE) return SWEEP_GROUPS - 1 - game[i];
    if (order == SBC_SWEEP_SCATTER) return (i * 11 + 5) % SBC_LAMP_BUTTONS * SWEEP_GROUPS / SBC_LAMP_BUTTONS;
    return game[i];
}

static void step_next(SBC_PANEL *p, const SBC_PROFILE *f)
{
    p->clock = 0;
    if (++p->step >= f->step_count) p->step = SBC_RUNNING;
}

/* What the lamps do in normal use. A lamp the start-up is waiting on is left alone. */
static void running_frame(SBC_PANEL *p, const SBC_PROFILE *f, uint64_t hit, int except)
{
    int b;
    for (b = SBC_BTN_EJECT; b <= SBC_BTN_COMM5; b++) {
        const SBC_LIGHT *l = &f->light[b - SBC_BTN_EJECT];
        SBC_LAMP *lamp = &p->lamp[b + 1 - SBC_LAMP_FIRST];
        uint8_t pulse = l->pulse ? l->pulse : f->pulse;
        int on = p->lit_by >> b & 1;
        if (b == except) continue;
        if (hit >> b & 1) p->on ^= 1ULL << b;
        switch (l->does) {
        case SBC_DO_FLARE:  lamp_set(p, b, LAMP_FADE, 0); break;
        case SBC_DO_TOGGLE: lamp_set(p, b, p->on >> b & 1 ? LAMP_UP : LAMP_FADE, 16); break;
        case SBC_DO_STEADY: lamp_set(p, b, LAMP_UP, 16); break;
        case SBC_DO_PULSE:  lamp_set(p, b, LAMP_PULSE, pulse); break;
        case SBC_DO_DARK:   lamp_set(p, b, LAMP_DARK, 0); break;
        case SBC_DO_BLINK:
            /* In step with every other lamp blinking at this speed. */
            lamp_set(p, b, LAMP_UP, 0);
            lamp->level = p->ticks * pulse / SBC_FULL & 1 ? 0 : SBC_FULL;
            break;
        case SBC_DO_TOGGLE_PULSE:
            lamp_set(p, b, p->on >> b & 1 ? LAMP_PULSE : LAMP_FADE, pulse);
            break;
        case SBC_DO_INVERT:     lamp_set(p, b, on ? LAMP_DARK : LAMP_UP, 16); break;
        case SBC_DO_PULSE_HELD: lamp_set(p, b, on ? LAMP_PULSE : LAMP_FADE, pulse); break;
        }
    }
}

/* One frame of start-up. clock is 0 on a step's first frame. */
static void step_frame(SBC_PANEL *p, const SBC_PROFILE *f, uint64_t hit, uint64_t lit_hit)
{
    const SBC_STEP *s = &f->step[p->step];
    uint16_t t = p->clock;
    int b;

    if (p->clock < 0xFFFF) p->clock++;
    switch (s->type) {
    case SBC_STEP_PRESS:
        /* Whoever does not play along still has a panel that works. */
        running_frame(p, f, lit_hit, s->arg);
        lamp_set(p, s->arg, LAMP_PULSE, f->pulse);
        if (hit >> s->arg & 1 || (s->time && t >= s->time * 30)) {
            lamp_set(p, s->arg, LAMP_DOWN, 32);
            step_next(p, f);
        }
        break;
    case SBC_STEP_PAUSE:
        if (t + 1 >= s->time * 3) step_next(p, f);
        break;
    case SBC_STEP_SWEEP:
        for (b = SBC_BTN_EJECT; b <= SBC_BTN_COMM5; b++) {
            int on = sweep_group(b, s->arg) * s->time;
            if (t == 0)                     lamp_set(p, b, LAMP_DOWN, 48);
            if (t == on)                    lamp_set(p, b, LAMP_UP, 48);
            else if (t == on + s->time + 2) lamp_set(p, b, LAMP_DOWN, 48);
        }
        if (t + 1 >= SWEEP_GROUPS * s->time + 16) step_next(p, f);
        break;
    case SBC_STEP_GLOW:
        if (t == 0) lamp_set_all(p, LAMP_UP, 48);
        if (t >= s->time * 3 + 1) { lamp_set_all(p, LAMP_DOWN, 16); step_next(p, f); }
        break;
    case SBC_STEP_WAVE:
        p->show = s->arg + 1;
        if (s->time ? t + 1 >= s->time * 3 : (hit & ((1ULL << SBC_BTN_COUNT) - 1)) != 0) {
            lamp_set_all(p, LAMP_DOWN, 16);
            step_next(p, f);
        }
        break;
    case SBC_STEP_FLASH:
        p->jolt = 1000;
        p->jolt_div = s->time;
        lamp_set_all(p, LAMP_FADE, 0);
        step_next(p, f);
        break;
    }
}

void sbc_panel_frame(SBC_PANEL *p, const SBC_PROFILE *f, uint64_t controls)
{
    uint64_t hit = controls & ~p->held, lit_by = 0, lit_hit;
    int i, press;

    for (i = 0; i < SBC_LAMP_BUTTONS; i++) {
        int from = f->light[i].follows;
        if (controls >> (i + SBC_BTN_EJECT) & 1 || (from && controls >> (from - 1) & 1))
            lit_by |= 1ULL << (i + SBC_BTN_EJECT);
    }
    lit_hit = lit_by & ~p->lit_by;
    p->lit_by = lit_by;
    p->held = controls;
    p->ticks++;
    p->show = 0;
    if (p->step != SBC_RUNNING && p->step >= f->step_count) p->step = SBC_RUNNING;

    if (p->step == SBC_RUNNING && p->startup && f->step_count && f->restart && hit >> (f->restart - 1) & 1) {
        /* Out of the machine: the next one has to be started up again. */
        lamp_set_all(p, LAMP_FADE, 0);
        p->on = 0;
        p->clock = 0;
        p->step = 0;
        hit = lit_hit = 0; /* the first step may be waiting for this very button */
    }
    press = p->step == SBC_RUNNING || f->step[p->step].type == SBC_STEP_PRESS;
    if (p->step == SBC_RUNNING) running_frame(p, f, lit_hit, -1);
    else                        step_frame(p, f, hit, lit_hit);

    for (i = SBC_BTN_EJECT; i <= SBC_BTN_COMM5; i++) {
        const SBC_LIGHT *l = &f->light[i - SBC_BTN_EJECT];
        int held = (press ? lit_by : controls) >> i & 1;
        if (press && (l->does == SBC_DO_PULSE_HELD || l->does == SBC_DO_BLINK)) held = 0; /* moves by itself */
        lamp_step(&p->lamp[i + 1 - SBC_LAMP_FIRST], held,
                  l->attack ? l->attack : f->attack, l->release ? l->release : f->release);
    }

    /* Gear lamps switch over faster than buttons fade. */
    for (i = SBC_LAMP_GEAR_R; i <= SBC_LAMP_LAST; i++) {
        SBC_LAMP *l = &p->lamp[i - SBC_LAMP_FIRST];
        int mine = controls >> (SBC_CTL_GEAR_R + i - SBC_LAMP_GEAR_R) & 1;
        l->level = clamp(l->level + (mine ? 8 * 16 : -5 * 16));
    }

    if (p->show)
        for (i = 0; i < SBC_PANEL_LAMPS; i++) p->lamp[i].level = show_level(p->show - 1, p->ticks, i);

    if (p->jolt > 100) {
        for (i = 0; i < SBC_PANEL_LAMPS; i++) p->lamp[i].level = clamp(p->jolt * 20 * 16 / 1000);
        p->jolt = (uint16_t)(p->jolt - p->jolt / p->jolt_div - 1);
    } else p->jolt = 0;
}

/* What a touch is measured against. */
static void rest_here(SBC_PANEL *p, const SBC_STATE *s)
{
    p->gear = s->gear;
    p->tuner = s->tuner;
    memcpy(p->axis, s->axis, sizeof(p->axis));
}

void sbc_panel_preview(SBC_PANEL *p, const SBC_STATE *s)
{
    /* Without this a lever that came to rest near the limit of what counts as a
     * touch would end it by its noise alone; and right after sbc_panel_init the
     * gear and tuner would look as if they had just been moved. */
    rest_here(p, s);
    p->held = sbc_controls(s);
    p->seen = 0;
    p->preview = 1;
}

void sbc_panel_feed(SBC_PANEL *p, const SBC_PROFILE *f, const SBC_STATE *s)
{
    int i, touched;
    p->seen |= sbc_controls(s); /* a tap shorter than a frame still counts */
    p->divider += 30;
    if (p->divider < 250) return;
    p->divider -= 250;

    /* Moving the gear lever for part of a frame must not light two gears. */
    p->seen = (p->seen & ((1ULL << SBC_BTN_COUNT) - 1)) | (sbc_controls(s) & ~((1ULL << SBC_BTN_COUNT) - 1));
    touched = p->seen != p->held || s->gear != p->gear || s->tuner != p->tuner;
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        int d = (int)s->axis[i] - p->axis[i];
        if (d > 0x0800 || d < -0x0800) touched = 1;
    }
    if (touched) {
        p->quiet = 0;
        p->preview = 0;
        rest_here(p, s);
    } else if (p->quiet < 0xFFFFFFFFu) p->quiet++;

    sbc_panel_frame(p, f, p->seen);
    p->seen = 0;
}

void sbc_out_auto(uint8_t out[SBC_USB_OUT_LEN], const SBC_STATE *s,
                  const SBC_PANEL *p, const SBC_PROFILE *f, const SBC_SETTINGS *cfg)
{
    int i;
    sbc_out_init(out);
    if (cfg->mode == SBC_LIGHTS_OFF) return;

    if (cfg->mode == SBC_LIGHTS_GAME) {
        int idle = p->preview || (f->idle_minutes && p->quiet >= f->idle_minutes * 1800u) ? f->idle_effect : SBC_IDLE_NOTHING;
        for (i = 0; i < SBC_PANEL_LAMPS; i++) {
            int lamp = i + SBC_LAMP_FIRST, gear = lamp >= SBC_LAMP_GEAR_R;
            int v = p->lamp[i].level, floor = 0, top = cfg->gear;
            if (lamp == SBC_LAMP_GEAR_R - 1) continue; /* not wired */
            if (!gear) {
                const SBC_LIGHT *l = &f->light[i];
                top = cfg->pressed * l->bright / SBC_LAMP_MAX;
                floor = l->dim != SBC_DIM_SHARED ? l->dim : cfg->idle * l->bright / SBC_LAMP_MAX;
            }
            switch (idle) {
            case SBC_IDLE_DARK:    continue;
            case SBC_IDLE_WAVE:    v = show_level(SBC_WAVE_ROLL, p->ticks, i); floor = 0; break;
            case SBC_IDLE_FLICKER: v = show_level(SBC_WAVE_FLICKER, p->ticks, i); floor = 0; break;
            case SBC_IDLE_BREATHE: v = wave_level(p->ticks * 340u); floor = 0; break;
            }
            v = floor + v * (top - floor) / SBC_FULL;
            sbc_out_set_lamp(out, lamp, (uint8_t)v);
        }
        return;
    }

    for (i = SBC_BTN_EJECT; i <= SBC_BTN_COMM5; i++)
        sbc_out_set_lamp(out, i + 1, (s->buttons >> i & 1) ? cfg->pressed : cfg->idle);

    if (s->gear == SBC_GEAR_R)             sbc_out_set_lamp(out, SBC_LAMP_GEAR_R, cfg->gear);
    else if (s->gear == SBC_GEAR_N)        sbc_out_set_lamp(out, SBC_LAMP_GEAR_N, cfg->gear);
    else if (s->gear >= 1 && s->gear <= 5) sbc_out_set_lamp(out, SBC_LAMP_GEAR_1 + s->gear - 1, cfg->gear);
}

/* ---- HID --------------------------------------------------------------- */

static const uint8_t descriptor_joystick[] = {
    0x05, 0x01,                   /* Usage Page (Generic Desktop)             */
    0x09, 0x04,                   /* Usage (Joystick)                         */
    0xA1, 0x01,                   /* Collection (Application)                 */
    0x85, SBC_HID_ID_INPUT,       /*   Report ID                              */
    0x15, 0x00,                   /*   Logical Minimum (0)                    */
    0x27, 0xFF, 0xFF, 0x00, 0x00, /*   Logical Maximum (65535)                */
    0x35, 0x00,                   /*   Physical Minimum (0)                   */
    0x47, 0xFF, 0xFF, 0x00, 0x00, /*   Physical Maximum (65535)               */
    0x75, 0x10,                   /*   Report Size (16)                       */
    0x95, 0x08,                   /*   Report Count (8)                       */
    0x09, 0x30,                   /*   X      aim X                           */
    0x09, 0x31,                   /*   Y      aim Y                           */
    0x09, 0x32,                   /*   Z      rotation                        */
    0x09, 0x33,                   /*   Rx     sight X                         */
    0x09, 0x34,                   /*   Ry     sight Y                         */
    0x09, 0x35,                   /*   Rz     middle pedal (brake)            */
    0x09, 0x36,                   /*   Slider left pedal                      */
    0x09, 0x37,                   /*   Dial   right pedal (throttle)          */
    0x81, 0x02,                   /*   Input (Data,Var,Abs)                   */
    0x05, 0x09,                   /*   Usage Page (Button)                    */
    0x19, 0x01,                   /*   Usage Minimum (1)                      */
    0x29, SBC_CTL_COUNT,          /*   Usage Maximum (62)                     */
    0x25, 0x01,                   /*   Logical Maximum (1)                    */
    0x45, 0x01,                   /*   Physical Maximum (1)                   */
    0x75, 0x01,                   /*   Report Size (1)                        */
    0x95, SBC_CTL_COUNT,          /*   Report Count (62)                      */
    0x81, 0x02,                   /*   Input (Data,Var,Abs)                   */
    0x95, 64 - SBC_CTL_COUNT,     /*   Report Count (padding)                 */
    0x81, 0x03,                   /*   Input (Const)                          */
    0xC0                          /* End Collection                           */
};

static const uint8_t descriptor_control[] = {
    0x06, 0x00, 0xFF,             /* Usage Page (Vendor FF00)                 */
    0x09, 0x01,                   /* Usage (1)                                */
    0xA1, 0x01,                   /* Collection (Application)                 */
    0x15, 0x00,                   /*   Logical Minimum (0)                    */
    0x26, 0xFF, 0x00,             /*   Logical Maximum (255)                  */
    0x35, 0x00,                   /*   Physical Minimum (0)                   */
    0x46, 0xFF, 0x00,             /*   Physical Maximum (255)                 */
    0x75, 0x08,                   /*   Report Size (8)                        */
    0x85, SBC_HID_ID_LAMPS,       0x95, SBC_HID_LAMPS_LEN - 1,    0x09, 0x02, 0x91, 0x02,
    0x85, SBC_HID_ID_SETTINGS,    0x95, SBC_HID_SETTINGS_LEN - 1, 0x09, 0x03, 0xB1, 0x02,
    0x85, SBC_HID_ID_CAL,         0x95, SBC_HID_CAL_LEN - 1,      0x09, 0x04, 0xB1, 0x02,
    0x85, SBC_HID_ID_STATUS,      0x95, SBC_HID_STATUS_LEN - 1,   0x09, 0x05, 0xB1, 0x02,
    0x85, SBC_HID_ID_PROFILE,     0x95, SBC_HID_PROFILE_LEN - 1,  0x09, 0x06, 0xB1, 0x02,
    0x85, SBC_HID_ID_MAP,         0x95, SBC_HID_MAP_LEN - 1,      0x09, 0x08, 0xB1, 0x02,
    0xC0                          /* End Collection                           */
};

static const uint8_t descriptor_pad[] = {
    0x05, 0x01,                   /* Usage Page (Generic Desktop)             */
    0x09, 0x05,                   /* Usage (Gamepad)                          */
    0xA1, 0x01,                   /* Collection (Application)                 */
    0x85, SBC_HID_ID_PAD,         /*   Report ID                              */
    0x15, 0x00,                   /*   Logical Minimum (0)                    */
    0x27, 0xFF, 0xFF, 0x00, 0x00, /*   Logical Maximum (65535)                */
    0x35, 0x00,                   /*   Physical Minimum (0)                   */
    0x47, 0xFF, 0xFF, 0x00, 0x00, /*   Physical Maximum (65535)               */
    0x75, 0x10,                   /*   Report Size (16)                       */
    0x95, 0x04,                   /*   Report Count (4)                       */
    0x09, 0x30, 0x09, 0x31,       /*   X, Y    left stick                     */
    0x09, 0x33, 0x09, 0x34,       /*   Rx, Ry  right stick                    */
    0x81, 0x02,                   /*   Input (Data,Var,Abs)                   */
    0x26, 0xFF, 0x03,             /*   Logical Maximum (1023)                 */
    0x46, 0xFF, 0x03,             /*   Physical Maximum (1023)                */
    0x95, 0x02,                   /*   Report Count (2)                       */
    0x09, 0x32, 0x09, 0x35,       /*   Z, Rz   triggers                       */
    0x81, 0x02,                   /*   Input (Data,Var,Abs)                   */
    0x15, 0x01, 0x25, 0x08,       /*   Logical 1..8                           */
    0x35, 0x00, 0x46, 0x3B, 0x01, /*   Physical 0..315                        */
    0x65, 0x14,                   /*   Unit (degrees)                         */
    0x75, 0x08, 0x95, 0x01,       /*   one byte                               */
    0x09, 0x39,                   /*   Hat switch                             */
    0x81, 0x42,                   /*   Input (Data,Var,Abs,Null)              */
    0x65, 0x00,                   /*   Unit (none)                            */
    0x15, 0x00, 0x25, 0x01,       /*   Logical 0..1                           */
    0x35, 0x00, 0x45, 0x01,       /*   Physical 0..1                          */
    0x75, 0x01,                   /*   Report Size (1)                        */
    0x05, 0x09,                   /*   Usage Page (Button)                    */
    0x19, 0x01, 0x29, 0x0A,       /*   A B X Y LB RB Back Start LS RS         */
    0x95, 0x0A, 0x81, 0x02,       /*   Input (Data,Var,Abs)                   */
    0x05, 0x01, 0x09, 0x85,       /*   System Main Menu: the guide button     */
    0x95, 0x01, 0x81, 0x02,       /*   Input (Data,Var,Abs)                   */
    0x95, 0x05, 0x81, 0x03,       /*   padding                                */
    0x85, SBC_HID_ID_RUMBLE,      /*   Report ID                              */
    0x05, 0x0F,                   /*   Usage Page (Physical Interface)        */
    0x09, 0x21, 0xA1, 0x02,       /*   Set Effect Report, Collection          */
    0x09, 0x97,                   /*     DC Enable Actuators                  */
    0x75, 0x04, 0x95, 0x01, 0x91, 0x02,
    0x95, 0x01, 0x91, 0x03,       /*     padding                              */
    0x25, 0x64, 0x45, 0x64,       /*     0..100                               */
    0x09, 0x70,                   /*     Magnitude: triggers, strong, weak    */
    0x75, 0x08, 0x95, 0x04, 0x91, 0x02,
    0x26, 0xFF, 0x00, 0x46, 0xFF, 0x00,
    0x09, 0x50, 0x95, 0x01, 0x91, 0x02, /* Duration                           */
    0x09, 0xA7, 0x91, 0x02,       /*     Start Delay                          */
    0x09, 0x7C, 0x91, 0x02,       /*     Loop Count                           */
    0xC0,                         /*   End Collection                         */
    0xC0                          /* End Collection                           */
};

static const uint8_t descriptor_keys[] = {
    0x05, 0x01,                   /* Usage Page (Generic Desktop)             */
    0x09, 0x06,                   /* Usage (Keyboard)                         */
    0xA1, 0x01,                   /* Collection (Application)                 */
    0x85, SBC_HID_ID_KEYS,        /*   Report ID                              */
    0x05, 0x07,                   /*   Usage Page (Keyboard)                  */
    0x15, 0x00, 0x25, 0x01,       /*   Logical 0..1                           */
    0x35, 0x00, 0x45, 0x01,       /*   Physical 0..1                          */
    0x75, 0x01,                   /*   Report Size (1)                        */
    0x19, 0xE0, 0x29, 0xE7,       /*   Modifiers                              */
    0x95, 0x08, 0x81, 0x02,       /*   Input (Data,Var,Abs)                   */
    0x19, SBC_KEY_FIRST, 0x29, SBC_KEY_LAST, /* one bit per key               */
    0x95, SBC_KEY_LAST - SBC_KEY_FIRST + 1, 0x81, 0x02,
    0xC0                          /* End Collection                           */
};

size_t sbc_hid_descriptor(uint8_t out[SBC_HID_DESCRIPTOR_MAX], uint8_t devices)
{
    size_t n = 0;
#define ADD(d) (memcpy(out + n, d, sizeof(d)), n += sizeof(d))
    /* Existing games know the joystick by its place, so nothing goes before it. */
    if (devices & SBC_HAS_JOY) ADD(descriptor_joystick);
    ADD(descriptor_control);
    if (devices & SBC_HAS_PAD) ADD(descriptor_pad);
    if (devices & SBC_HAS_KEY) ADD(descriptor_keys);
#undef ADD
    return n;
}

/* ---- What each control sends -------------------------------------------- */

uint64_t sbc_controls(const SBC_STATE *s)
{
    uint64_t b = s->buttons & ((1ULL << SBC_BTN_COUNT) - 1);
    if (s->gear == SBC_GEAR_R)             b |= 1ULL << SBC_CTL_GEAR_R;
    else if (s->gear == SBC_GEAR_N)        b |= 1ULL << (SBC_CTL_GEAR_R + 1);
    else if (s->gear >= 1 && s->gear <= 5) b |= 1ULL << (SBC_CTL_GEAR_R + 1 + s->gear);
    return b | 1ULL << (SBC_CTL_TUNER_0 + (s->tuner & 15));
}

void sbc_map_defaults(SBC_MAP *m)
{
    int i;
    memset(m, 0, sizeof(*m));
    for (i = 0; i < SBC_CTL_COUNT; i++) m->control[i].code = (uint8_t)(i + 1);
}

static int key_ok(uint8_t k) { return (k >= SBC_KEY_FIRST && k <= SBC_KEY_LAST) || (k >= 0xE0 && k <= 0xE7); }

int sbc_map_valid(const SBC_MAP *m)
{
    int i;
    if (m->flags & ~SBC_MAP_NO_JOYSTICK) return 0;
    for (i = 0; i < SBC_CTL_COUNT; i++) {
        const SBC_ACTION *a = &m->control[i];
        if (a->kind >= SBC_SEND_COUNT || a->when >= SBC_WHEN_COUNT) return 0;
        if (a->kind == SBC_SEND_JOY && (a->code < 1 || a->code > SBC_CTL_COUNT)) return 0;
        if (a->kind == SBC_SEND_KEY && !key_ok(a->code)) return 0;
        if (a->kind == SBC_SEND_PAD && a->code >= SBC_PAD_COUNT) return 0;
    }
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        const SBC_AXIS_ACTION *a = &m->axis[i];
        if (a->kind >= SBC_SEND_COUNT) return 0;
        if (a->kind == SBC_SEND_KEY && ((a->a && !key_ok(a->a)) || (a->b && !key_ok(a->b)) || a->level < 5 || a->level > 95)) return 0;
        if (a->kind == SBC_SEND_PAD && (a->a >= SBC_PAD_AXES || a->b > 1)) return 0;
    }
    return 1;
}

uint8_t sbc_map_devices(const SBC_MAP *m)
{
    uint8_t has = m->flags & SBC_MAP_NO_JOYSTICK ? 0 : SBC_HAS_JOY;
    int i;
    for (i = 0; i < SBC_CTL_COUNT; i++)
        has |= m->control[i].kind == SBC_SEND_KEY ? SBC_HAS_KEY : m->control[i].kind == SBC_SEND_PAD ? SBC_HAS_PAD : 0;
    for (i = 0; i < SBC_AXIS_COUNT; i++)
        has |= m->axis[i].kind == SBC_SEND_KEY ? SBC_HAS_KEY : m->axis[i].kind == SBC_SEND_PAD ? SBC_HAS_PAD : 0;
    return has;
}

void sbc_reports_neutral(SBC_REPORTS *r)
{
    int i;
    memset(r, 0, sizeof(*r));
    r->joy[0] = SBC_HID_ID_INPUT;
    r->keys[0] = SBC_HID_ID_KEYS;
    r->pad[0] = SBC_HID_ID_PAD;
    for (i = 0; i < 5; i++) wr16(r->joy + 1 + 2 * i, 0x8000); /* pedals rest at 0 */
    for (i = 0; i < 4; i++) wr16(r->pad + 1 + 2 * i, 0x8000);
}

static void key_down(SBC_REPORTS *r, uint8_t k)
{
    if (k >= 0xE0) r->keys[1] |= (uint8_t)(1 << (k - 0xE0));
    else if (k) r->keys[2 + (k - SBC_KEY_FIRST) / 8] |= (uint8_t)(1 << (k - SBC_KEY_FIRST) % 8);
}

void sbc_map_run(SBC_MAPPER *w, const SBC_MAP *m, const SBC_STATE *s,
                 const SBC_AXIS_CAL cal[SBC_AXIS_COUNT], SBC_REPORTS *r)
{
    /* HID slot -> axis. Same axis and button layout as the 2026 community
     * driver releases, so existing bindings carry over. */
    static const uint8_t slot[SBC_AXIS_COUNT] = {
        SBC_AXIS_AIM_X, SBC_AXIS_AIM_Y, SBC_AXIS_ROTATION, SBC_AXIS_SIGHT_X, SBC_AXIS_SIGHT_Y,
        SBC_AXIS_PEDAL_MIDDLE, SBC_AXIS_PEDAL_LEFT, SBC_AXIS_PEDAL_RIGHT
    };
    /* up/down in bits 0-1, left/right in bits 2-3 -> hat, 1 = up, clockwise */
    static const uint8_t hat[16] = { 0, 1, 5, 0, 7, 8, 6, 7, 3, 2, 4, 3, 0, 1, 5, 0 };
    uint64_t now = sbc_controls(s), joy = 0;
    uint32_t pad = 0;
    int stick[4] = {0}, trigger[2] = {0};
    int i;

    sbc_reports_neutral(r);
    if (!w->ready) { w->was = now; w->ready = 1; } /* what is on already is not news */

    for (i = 0; i < SBC_CTL_COUNT; i++) {
        const SBC_ACTION *a = &m->control[i];
        int on = now >> i & 1, before = w->was >> i & 1;
        if (a->when != SBC_WHILE_ON) {
            if (on != before && (on || a->when == SBC_TAP_BOTH)) w->tap[i] = SBC_TAP_REPORTS;
            on = w->tap[i] != 0;
            if (w->tap[i]) w->tap[i]--;
        } else w->tap[i] = 0;
        if (!on) continue;
        if (a->kind == SBC_SEND_JOY)      joy |= 1ULL << (a->code - 1);
        else if (a->kind == SBC_SEND_KEY) key_down(r, a->code);
        else if (a->kind == SBC_SEND_PAD) pad |= 1u << a->code;
    }
    w->was = now;

    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        int axis = slot[i], v = sbc_cal_apply(s->axis[axis], &cal[axis]);
        int pedal = axis >= SBC_AXIS_PEDAL_LEFT;
        const SBC_AXIS_ACTION *a = &m->axis[axis];
        if (a->kind == SBC_SEND_JOY) wr16(r->joy + 1 + 2 * i, (uint16_t)v);
        else if (a->kind == SBC_SEND_KEY) {
            /* percent of the way out, with some slack so that a key does not chatter */
            int out = pedal ? v * 100 / 65535 : (v - 0x8000) * 100 / 0x7FFF, k;
            for (k = 0; k < 2; k++) {
                int far = k ? out : -out, need = a->level - (w->axis_on[axis] >> k & 1 ? 4 : 0);
                if (far >= need) { w->axis_on[axis] |= 1 << k; key_down(r, k ? a->b : a->a); }
                else w->axis_on[axis] &= ~(1 << k);
            }
        } else if (a->kind == SBC_SEND_PAD) {
            /* Deflection -32768..32767; a pedal only has the positive half. */
            int d = pedal ? v >> 1 : v - 0x8000;
            if (a->b) d = d == -0x8000 ? 0x7FFF : -d;
            if (a->a < SBC_PAD_AXIS_LT) {
                int *t = &stick[a->a];
                if ((d < 0 ? -d : d) > (*t < 0 ? -*t : *t)) *t = d; /* the furthest one wins */
            } else {
                int *t = &trigger[a->a - SBC_PAD_AXIS_LT];
                if (pedal && a->b) d += 0x7FFF; /* a reversed pedal rests pressed */
                if (d > 0 && d >> 5 > *t) *t = d >> 5;
            }
        }
    }

    for (i = 0; i < 8; i++) r->joy[17 + i] = (uint8_t)(joy >> (8 * i));
    if (pad >> SBC_PAD_LT & 1) trigger[0] = 1023;
    if (pad >> SBC_PAD_RT & 1) trigger[1] = 1023;
    for (i = 0; i < 4; i++) wr16(r->pad + 1 + 2 * i, (uint16_t)(stick[i] + 0x8000));
    for (i = 0; i < 2; i++) wr16(r->pad + 9 + 2 * i, (uint16_t)trigger[i]);
    r->pad[13] = hat[pad >> SBC_PAD_UP & 15];
    r->pad[14] = (uint8_t)pad;
    r->pad[15] = (uint8_t)(pad >> 8 & 7);
}

void sbc_map_encode(uint8_t out[SBC_HID_MAP_LEN], const SBC_MAP *m, uint8_t flags)
{
    uint8_t *p = out;
    int i;
    *p++ = SBC_HID_ID_MAP;
    *p++ = flags;
    *p++ = m->flags;
    for (i = 0; i < SBC_CTL_COUNT; i++) { *p++ = (uint8_t)(m->control[i].kind | m->control[i].when << 4); *p++ = m->control[i].code; }
    for (i = 0; i < SBC_AXIS_COUNT; i++) { *p++ = m->axis[i].kind; *p++ = m->axis[i].a; *p++ = m->axis[i].b; *p++ = m->axis[i].level; }
}

int sbc_map_decode(const uint8_t *in, size_t len, SBC_MAP *m, uint8_t *flags)
{
    SBC_MAP t;
    const uint8_t *p = in + 3;
    int i;
    if (len < SBC_HID_MAP_LEN || in[0] != SBC_HID_ID_MAP) return 0;
    t.flags = in[2];
    for (i = 0; i < SBC_CTL_COUNT; i++) { t.control[i].kind = *p & 15; t.control[i].when = *p++ >> 4; t.control[i].code = *p++; }
    for (i = 0; i < SBC_AXIS_COUNT; i++) { t.axis[i].kind = *p++; t.axis[i].a = *p++; t.axis[i].b = *p++; t.axis[i].level = *p++; }
    if (!sbc_map_valid(&t)) return 0;
    *m = t;
    *flags = in[1];
    return 1;
}

void sbc_settings_encode(uint8_t out[SBC_HID_SETTINGS_LEN], const SBC_SETTINGS *s, uint8_t flags)
{
    int i;
    memset(out, 0, SBC_HID_SETTINGS_LEN);
    out[0] = SBC_HID_ID_SETTINGS;
    out[1] = flags;
    out[2] = s->mode;
    out[3] = s->pressed;
    out[4] = s->idle;
    out[5] = s->gear;
    out[6] = s->startup;
    out[7] = s->nocombo;
    for (i = 0; i < 5; i++) out[8 + i] = (uint8_t)(s->combo >> 8 * i);
}

int sbc_settings_decode(const uint8_t *in, size_t len, SBC_SETTINGS *s, uint8_t *flags)
{
    SBC_SETTINGS t;
    size_t i;
    if (len < 8 || in[0] != SBC_HID_ID_SETTINGS) return 0;
    memset(&t, 0, sizeof(t));
    t.mode = in[2]; t.pressed = in[3]; t.idle = in[4]; t.gear = in[5]; t.startup = in[6]; t.nocombo = in[7];
    for (i = 8; i < SBC_HID_SETTINGS_LEN && i < len; i++) t.combo |= (uint64_t)in[i] << 8 * (i - 8);
    if (!t.combo) t.combo = SBC_COMBO;
    if (!sbc_settings_valid(&t)) return 0;
    *s = t;
    *flags = in[1];
    return 1;
}

void sbc_profile_encode(uint8_t out[SBC_HID_PROFILE_LEN], const SBC_PROFILE *f, uint8_t flags)
{
    uint8_t *p = out;
    int i;
    *p++ = SBC_HID_ID_PROFILE;
    *p++ = flags;
    *p++ = f->attack; *p++ = f->release; *p++ = f->pulse; *p++ = f->restart;
    *p++ = f->idle_minutes; *p++ = f->idle_effect; *p++ = f->step_count;
    for (i = 0; i < SBC_MAX_STEPS; i++) {
        int used = i < f->step_count;
        *p++ = used ? f->step[i].type : 0;
        *p++ = used ? f->step[i].arg : 0;
        *p++ = used ? f->step[i].time : 0;
    }
    for (i = 0; i < SBC_LAMP_BUTTONS; i++) {
        const SBC_LIGHT *l = &f->light[i];
        *p++ = l->does; *p++ = l->bright; *p++ = l->dim;
        *p++ = l->attack; *p++ = l->release; *p++ = l->pulse; *p++ = l->follows;
    }
}

int sbc_profile_decode(const uint8_t *in, size_t len, SBC_PROFILE *f, uint8_t *flags)
{
    SBC_PROFILE t;
    const uint8_t *p = in + 2;
    int i;
    if (len < SBC_HID_PROFILE_LEN || in[0] != SBC_HID_ID_PROFILE) return 0;
    t.attack = *p++; t.release = *p++; t.pulse = *p++; t.restart = *p++;
    t.idle_minutes = *p++; t.idle_effect = *p++; t.step_count = *p++;
    for (i = 0; i < SBC_MAX_STEPS; i++) { t.step[i].type = *p++; t.step[i].arg = *p++; t.step[i].time = *p++; }
    for (i = 0; i < SBC_LAMP_BUTTONS; i++) {
        SBC_LIGHT *l = &t.light[i];
        l->does = *p++; l->bright = *p++; l->dim = *p++;
        l->attack = *p++; l->release = *p++; l->pulse = *p++; l->follows = *p++;
    }
    if (!sbc_profile_valid(&t)) return 0;
    *f = t;
    *flags = in[1];
    return 1;
}

int sbc_profile_upgrade(const uint8_t *in, size_t len, SBC_PROFILE *f)
{
    uint8_t now[SBC_HID_PROFILE_LEN], flags;
    int i;
    if (len != SBC_PROFILE_V03_LEN) return 0;
    memset(now, 0, sizeof(now));
    memcpy(now, in, SBC_PROFILE_V03_LEN - SBC_LAMP_BUTTONS);
    for (i = 0; i < SBC_MAX_STEPS; i++) /* a time of 0 now means "until pressed" */
        if (now[9 + 3 * i] == SBC_STEP_WAVE && !now[11 + 3 * i]) now[11 + 3 * i] = 1;
    for (i = 0; i < SBC_LAMP_BUTTONS; i++) {
        uint8_t was = in[SBC_PROFILE_V03_LEN - SBC_LAMP_BUTTONS + i], *l = now + 9 + 3 * SBC_MAX_STEPS + 7 * i;
        l[0] = was >> 4;
        l[1] = was & 0x0F;
        l[2] = SBC_DIM_SHARED;
    }
    return sbc_profile_decode(now, sizeof(now), f, &flags);
}

void sbc_cal_encode(uint8_t out[SBC_HID_CAL_LEN], const SBC_AXIS_CAL cal[SBC_AXIS_COUNT], uint8_t flags)
{
    int i;
    out[0] = SBC_HID_ID_CAL;
    out[1] = flags;
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        uint8_t *p = out + 2 + 8 * i;
        wr16(p, cal[i].min); wr16(p + 2, cal[i].center);
        wr16(p + 4, cal[i].max); wr16(p + 6, cal[i].deadzone);
    }
}

int sbc_cal_decode(const uint8_t *in, size_t len, SBC_AXIS_CAL cal[SBC_AXIS_COUNT], uint8_t *flags)
{
    SBC_AXIS_CAL t[SBC_AXIS_COUNT];
    int i;
    if (len < SBC_HID_CAL_LEN || in[0] != SBC_HID_ID_CAL) return 0;
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        const uint8_t *p = in + 2 + 8 * i;
        t[i].min = rd16(p); t[i].center = rd16(p + 2);
        t[i].max = rd16(p + 4); t[i].deadzone = rd16(p + 6);
        if (!sbc_cal_valid(&t[i])) return 0;
    }
    memcpy(cal, t, sizeof(t));
    *flags = in[1];
    return 1;
}
