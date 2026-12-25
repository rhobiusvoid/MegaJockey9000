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
    s->modes = 0;
    s->aim = 0;
    s->lean = 0;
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
        cal[i].deadzone = pedal ? 0x0200 : 0x0600;
    }
    /* The aiming lever has no spring and rests wherever it is let go, so all it
     * gets above is enough to be put back in the middle by hand. */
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

/* An axis of the aiming lever with another dead zone, -32768..32767. */
static int aim_axis(uint16_t v, SBC_AXIS_CAL c, int dead)
{
    int room = c.center - c.min < c.max - c.center ? c.center - c.min : c.max - c.center, d = dead * 32768 / 100;
    c.deadzone = (uint16_t)(d < room * 3 / 4 ? d : room * 3 / 4);
    return sbc_cal_apply(v, &c) - 0x8000;
}

void sbc_aim(SBC_STATE *s, const SBC_AXIS_CAL cal[SBC_AXIS_COUNT], int dead, int was)
{
    int x = aim_axis(s->axis[SBC_AXIS_AIM_X], cal[SBC_AXIS_AIM_X], dead);
    int y = aim_axis(s->axis[SBC_AXIS_AIM_Y], cal[SBC_AXIS_AIM_Y], dead);
    int ax = x < 0 ? -x : x, ay = y < 0 ? -y : y, col = 1, row = 1;
    int far = (ax > ay ? ax : ay) * 2;
    s->lean = 0;
    s->aim = SBC_AIM_REST + 1;
    /* It takes a little more to leave rest than to come back to it, or a lever
     * standing right at the edge would have the lamps go back and forth. */
    if (far < (was == 0 || was == SBC_AIM_REST + 1 ? 0x0C00 : 0x0400)) return;
    far += far / 32; /* the last bit counts as all the way */
    s->lean = (uint16_t)(far > 0xFFFF ? 0xFFFF : far);
    /* Eight equal slices; 2/5 is close to the tangent of 22.5 degrees. */
    if (ax * 5 > ay * 2) col = x < 0 ? 0 : 2;
    if (ay * 5 > ax * 2) row = y < 0 ? 0 : 2;
    s->aim = (uint8_t)(row * 3 + col + 1);
}

#define TRACK_EDGE  0x6000 /* this far from the middle counts as an edge       */
#define TRACK_REST  0x1800 /* springs settle well within this of their centre  */
#define TRACK_JITTER 0x0180
#define TRACK_STILL 50     /* reports, 0.2 s                                   */

static int is_aim(int axis)   { return axis == SBC_AXIS_AIM_X || axis == SBC_AXIS_AIM_Y; }
static int is_pedal(int axis) { return axis >= SBC_AXIS_PEDAL_LEFT; }

void sbc_curve_defaults(SBC_CURVE c[SBC_AXIS_COUNT])
{
    int i;
    for (i = 0; i < SBC_AXIS_COUNT; i++) { c[i].curve = 0; c[i].start = 0; c[i].end = 100; }
}

int sbc_curve_valid(const SBC_CURVE *c)
{
    return c->curve >= -100 && c->curve <= 100 && c->start <= 50 && c->end >= 50 && c->end <= 100 && c->start < c->end;
}

/* x from 0 to full, both out and back. */
static uint32_t bend(uint32_t x, uint32_t full, const SBC_CURVE *c)
{
    uint64_t up = c->curve < 0 ? full - x : x, k = (uint64_t)(c->curve < 0 ? -c->curve : c->curve), y;
    if (!x) return 0;
    y = (up * (100 - k) + up * up / full * up / full * k) / 100;
    if (c->curve < 0) y = full - y;
    return (uint32_t)((full * (uint64_t)c->start + y * (c->end - c->start)) / 100);
}

uint16_t sbc_curve_apply(uint16_t v, int axis, const SBC_CURVE *c)
{
    if (!c->curve && !c->start && c->end == 100) return v;
    if (axis >= SBC_AXIS_PEDAL_LEFT) return (uint16_t)bend(v, 0xFFFF, c);
    if (v >= 0x8000) return (uint16_t)(0x8000 + bend(v - 0x8000u, 0x7FFF, c));
    return (uint16_t)(0x8000 - bend(0x8000u - v, 0x8000, c));
}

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
        r.deadzone = c->deadzone;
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

static void aim_light_defaults(SBC_AIM_LIGHT *a)
{
    a->start = 2;  /* the dimmest that does not flicker                       */
    a->bend  = 50; /* lamps look much brighter than their number at the low end */
    a->rest  = 3;
    a->dead  = 15; /* more than games need: a lamp that comes on is a statement  */
}

void sbc_settings_defaults(SBC_SETTINGS *s)
{
    memset(s, 0, sizeof(*s));
    s->combo   = SBC_COMBO;
    s->mode    = SBC_LIGHTS_GAME;
    s->pressed = SBC_LAMP_MAX;
    s->idle    = 0;
    s->gear    = SBC_LAMP_MAX;
    s->startup = 1;
    aim_light_defaults(&s->aim);
}

int sbc_settings_valid(const SBC_SETTINGS *s)
{
    return s->mode <= SBC_LIGHTS_GAME && s->startup <= 1 && s->nocombo <= 1 && s->pressed <= SBC_LAMP_MAX &&
           s->idle <= SBC_LAMP_MAX && s->gear <= SBC_LAMP_MAX &&
           s->aim.start >= 1 && s->aim.start <= SBC_LAMP_MAX && s->aim.bend >= -100 && s->aim.bend <= 100 && (s->aim.rest <= 60 || s->aim.rest == SBC_AIM_STAYS) && s->aim.dead <= 50 &&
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

static int out_lamp(const uint8_t *out, int lamp) { return out[lamp / 2] >> (4 * (lamp & 1)) & 15; }

/* Which of the 74HC595 chips on the main board lights a lamp. */
static int lamp_chip(int lamp)
{
    return lamp <= SBC_BTN_COCKPIT_HATCH + 1 ? 0  /* Eject, Cockpit Hatch        */
         : lamp <= SBC_BTN_ZOOM_OUT + 1      ? 1  /* Ignition to Zoom Out        */
         : lamp <= SBC_BTN_WASHING + 1       ? 2  /* FSS to Washing              */
         : lamp <= SBC_BTN_F3 + 1            ? 3  /* Extinguisher to F3          */
         : lamp <= SBC_BTN_COMM5 + 1         ? 4  /* Weapon Control and Comm     */
         :                                     5; /* the gears                   */
}

/* Who gets a place: those that go first, then the brightest, then those that are lit
 * already, so that places do not wander, then some from all over the panel. */
static int guard_places(const SBC_GUARD *g, const uint8_t *out, uint64_t first, int most, int on_chip, uint8_t *to, uint8_t *order)
{
    int chip[SBC_LAMP_CHIPS] = {0}, lamp, places;
    memset(to, 0, SBC_LAMP_LAST + 1);
    for (places = 0; places < most; places++) {
        int best = 0, top = 0;
        for (lamp = SBC_LAMP_FIRST; lamp <= SBC_LAMP_LAST; lamp++) {
            int v = out_lamp(out, lamp), i = lamp - SBC_LAMP_FIRST, rank;
            if (!v || to[lamp] || chip[lamp_chip(lamp)] >= on_chip) continue;
            rank = (int)(first >> i & 1) << 11 | v << 7 | (g->level[lamp] != 0) << 6 | (i * 11 + 5) % 38;
            if (rank > top) { top = rank; best = lamp; }
        }
        if (!best) break;
        order[places] = (uint8_t)best;
        to[best] = (uint8_t)out_lamp(out, best);
        chip[lamp_chip(best)]++;
    }
    return places;
}

void sbc_out_guard(SBC_GUARD *g, uint8_t out[SBC_USB_OUT_LEN], uint64_t first, int kind)
{
    uint8_t to[SBC_LAMP_LAST + 1], order[SBC_LAMP_WIRED];
    int chip[SBC_LAMP_CHIPS] = {0}, most, on_chip = SBC_LAMP_CHIP_AT_ONCE, lamp, n, places, lit = 0;

    sbc_out_set_lamp(out, SBC_LAMP_GEAR_R - 1, 0); /* not wired */
    for (lamp = SBC_LAMP_FIRST; lamp <= SBC_LAMP_LAST; lamp++) lit += g->level[lamp] != 0;

    /* The clock of the full panel, and of a flash of fewer. */
    if (lit > SBC_LAMP_SHOW || (kind == SBC_KIND_FLASH && lit > SBC_LAMP_AT_ONCE)) { g->run++; g->spent++; g->rest = 0; }
    else {
        g->run = 0;
        if (g->rest < SBC_FLASH_REST) g->rest++;
        else g->spent = 0;
    }

    most = kind == SBC_KIND_SHOW ? SBC_LAMP_SHOW : SBC_LAMP_AT_ONCE;
    places = guard_places(g, out, first, most, on_chip, to, order);
    if (kind != SBC_KIND_FLASH) g->over = 0;
    else {
        int one = SBC_FLASH_LONGEST - g->run, all = SBC_FLASH_LONGEST + SBC_FLASH_SHORTER - g->spent, high = 0;
        for (lamp = SBC_LAMP_FIRST; lamp <= SBC_LAMP_LAST; lamp++) if (!to[lamp] && g->level[lamp] > high) high = g->level[lamp];
        /* Time to go if the others need all that is left to fade out, or if there is not enough to begin. */
        if ((one < all ? one : all) <= 2 * high + 2 || (g->run <= 1 && all + g->run < SBC_FLASH_SHORTER)) g->over = 1;
        if (g->over) kind = SBC_KIND_USUAL;
        else places = guard_places(g, out, first, most = SBC_LAMP_WIRED, on_chip = 8, to, order);
    }

    /* One level every 8 ms, 120 ms from dark to full: as fast as a pressed button lights up in
     * the game. Its flash comes on within a frame. Down first, which makes room for others. */
    g->tick ^= 1;
    if (g->tick) {
        lit = 0;
        for (lamp = SBC_LAMP_FIRST; lamp <= SBC_LAMP_LAST; lamp++) {
            if (g->level[lamp] > to[lamp]) g->level[lamp]--;
            if (g->level[lamp]) { lit++; chip[lamp_chip(lamp)]++; }
        }
        for (n = 0; n < places; n++) {
            int *c = &chip[lamp_chip(lamp = order[n])], by = kind == SBC_KIND_FLASH ? 4 : 1;
            if (g->level[lamp] >= to[lamp]) continue;
            if (!g->level[lamp]) {
                if (lit >= most || *c >= on_chip) continue;
                lit++;
                ++*c;
            }
            g->level[lamp] = (uint8_t)(g->level[lamp] + by < to[lamp] ? g->level[lamp] + by : to[lamp]);
        }
    }
    for (lamp = SBC_LAMP_FIRST; lamp <= SBC_LAMP_LAST; lamp++) sbc_out_set_lamp(out, lamp, g->level[lamp]);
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
    aim_light_defaults(&f->aim);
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
            l->attack > SBC_FULL || l->release > SBC_FULL || l->pulse > SBC_FULL || l->follows > SBC_CTL_AIM + SBC_AIM_COUNT) return 0;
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
static int show_level(int wave, uint32_t frame, int i, const SBC_SHOW *own)
{
    /* How far to the right each lamp is, 0..255. The last seven are the gears. */
    static const uint8_t across[SBC_PANEL_LAMPS] = {
        240, 243, 243, 243, 184, 206, 184, 206, 184, 206, 160, 160, 160, 102, 128, 152, 147, 147, 147,
        134, 134, 134, 102, 128, 152, 95, 101, 108, 115, 122, 0, 29, 29, 29, 29, 29, 29, 29
    };
    int n, d;
    switch (wave) {
    case SBC_WAVE_RADAR: /* a beam from left to right every 2 seconds, with an afterglow of 16 lamps at most */
        /* The gears take turns: all seven are on one chip, which would leave one of them dark for good. */
        d = (int)(frame % 62 * 5) - (i > 30 ? 14 + 5 * (i - 31) : across[i]);
        return d < 0 || d > 60 ? 0 : d < 5 ? SBC_FULL : SBC_FULL * (60 - d) / 55;
    case SBC_WAVE_ALARM: /* everything, twice a second */
        n = (int)(frame % 16);
        return n < 8 ? SBC_FULL : clamp(SBC_FULL - (n - 7) * 80);
    case SBC_WAVE_AMMO: /* the three weapon buttons, three times and a break; the rest is not touched */
        if (i < SBC_BTN_WEAPON_MAIN - SBC_BTN_EJECT || i > SBC_BTN_MAGAZINE - SBC_BTN_EJECT) return -1;
        n = (int)(frame % 60);
        return n < 30 && n % 10 < 5 ? SBC_FULL : 0;
    case SBC_WAVE_OWN: {
        uint32_t total = 0;
        for (n = 0; n < own->count; n++) total += own->frame[n].time;
        if (!total) return 0;
        frame %= total;
        for (n = 0; frame >= own->frame[n].time; n++) frame -= own->frame[n].time;
        {
            const SBC_FRAME *now = &own->frame[n], *before = &own->frame[n ? n - 1 : own->count - 1];
            int to = now->lamps >> i & 1 ? now->level * 16 : 0, from = before->lamps >> i & 1 ? before->level * 16 : 0;
            return now->fade ? from + (to - from) * (int)(frame + 1) / now->time : to;
        }
    }
    default:
        return wave_level(frame * 2086u + (uint32_t)i * (wave == SBC_WAVE_ROLL ? 6258u : 38593u));
    }
}

int sbc_show_valid(const SBC_SHOW *s)
{
    int i;
    if (s->count > SBC_SHOW_FRAMES) return 0;
    for (i = 0; i < s->count; i++) {
        const SBC_FRAME *f = &s->frame[i];
        if (f->lamps >> SBC_PANEL_LAMPS || f->level > SBC_LAMP_MAX || f->fade > 1 || !f->time) return 0;
    }
    return 1;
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
        p->flash = 17; /* and those it takes to fade out */
        if (t >= (s->time < SBC_GLOW_MOST ? s->time : SBC_GLOW_MOST) * 3 + 1) { lamp_set_all(p, LAMP_DOWN, 16); step_next(p, f); }
        break;
    case SBC_STEP_WAVE:
        if (t == 0) p->show_from = p->ticks;
        p->show = s->arg + 1;
        if (s->time ? t + 1 >= s->time * 3 : (hit & ((1ULL << SBC_BTN_COUNT) - 1)) != 0) {
            lamp_set_all(p, LAMP_DOWN, 16);
            step_next(p, f);
        }
        break;
    case SBC_STEP_FLASH:
        p->jolt = 1000;
        p->jolt_div = s->time < SBC_JOLT_MOST ? s->time : SBC_JOLT_MOST;
        lamp_set_all(p, LAMP_FADE, 0);
        step_next(p, f);
        break;
    }
}

/* How bright the lamp for the aiming lever's direction should be now. */
static void aim_frame(SBC_PANEL *p, const SBC_PROFILE *f)
{
    int to = 0;
    p->pointed = 0;
    if (p->aim == SBC_AIM_REST + 1) {
        if (p->rested < 0xFFFF) p->rested++;
        if (f->aim.rest == SBC_AIM_STAYS || p->rested <= f->aim.rest * 30) to = SBC_FULL;
        p->aim_level = (uint8_t)to;
        return;
    }
    p->rested = 0;
    if (p->aim) {
        SBC_CURVE c = { 0, 0, 100 };
        c.curve = f->aim.bend;
        to = f->aim.start * 16;
        to += (int)((uint32_t)(SBC_FULL - to) * sbc_curve_apply(p->lean, SBC_AXIS_PEDAL_LEFT, &c) / 0xFFFF);
        /* Its noise must not make a lamp jump between two levels. */
        if (p->aim_level && to != SBC_FULL && to - p->aim_level < 6 && p->aim_level - to < 6) to = p->aim_level;
    }
    p->aim_level = (uint8_t)to;
}

void sbc_panel_frame(SBC_PANEL *p, const SBC_PROFILE *f, uint64_t controls)
{
    uint64_t hit = controls & ~p->held, lit_by = 0, lit_hit;
    int i, press;

    aim_frame(p, f);
    for (i = 0; i < SBC_LAMP_BUTTONS; i++) {
        int from = f->light[i].follows;
        /* A direction only shows; it must not switch a lamp that toggles. */
        if (from > SBC_CTL_AIM) { if (p->aim_level && from == SBC_CTL_AIM + p->aim) p->pointed |= 1ULL << (i + SBC_BTN_EJECT); from = 0; }
        if (controls >> (i + SBC_BTN_EJECT) & 1 || (from && controls >> (from - 1) & 1))
            lit_by |= 1ULL << (i + SBC_BTN_EJECT);
    }
    lit_hit = lit_by & ~p->lit_by;
    p->lit_by = lit_by;
    p->held = controls;
    p->ticks++;
    p->show = 0;
    if (p->flash) p->flash--;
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
    if (!press) p->pointed = 0;
    if (p->step == SBC_RUNNING) running_frame(p, f, lit_hit, -1);
    else                        step_frame(p, f, hit, lit_hit);

    for (i = SBC_BTN_EJECT; i <= SBC_BTN_COMM5; i++) {
        const SBC_LIGHT *l = &f->light[i - SBC_BTN_EJECT];
        int held = (press ? lit_by : controls) >> i & 1;
        if (press && (l->does == SBC_DO_PULSE_HELD || l->does == SBC_DO_BLINK)) held = 0; /* moves by itself */
        int up = l->attack ? l->attack : f->attack, down = l->release ? l->release : f->release;
        SBC_LAMP *lamp = &p->lamp[i + 1 - SBC_LAMP_FIRST];
        if (press && !held && p->pointed >> i & 1 && lamp->mode == LAMP_FADE) {
            /* Not lit by anything else, so it can show how far the lever leans. */
            int v = lamp->level, to = p->aim_level;
            lamp->level = clamp(v < to ? (v + up < to ? v + up : to) : (v - down > to ? v - down : to));
        } else lamp_step(lamp, held, up, down);
    }

    /* Gear lamps switch over faster than buttons fade. */
    for (i = SBC_LAMP_GEAR_R; i <= SBC_LAMP_LAST; i++) {
        SBC_LAMP *l = &p->lamp[i - SBC_LAMP_FIRST];
        int mine = controls >> (SBC_CTL_GEAR_R + i - SBC_LAMP_GEAR_R) & 1;
        l->level = clamp(l->level + (mine ? 8 * 16 : -5 * 16));
    }

    if (p->show)
        for (i = 0; i < SBC_PANEL_LAMPS; i++) {
            int v = show_level(p->show - 1, p->show - 1 > SBC_WAVE_FLICKER ? p->ticks - p->show_from : p->ticks, i, &f->show);
            p->lamp[i].level = clamp(v);
        }

    if (p->jolt > 100) {
        p->flash = 17;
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
    p->aim = s->aim;
    p->lean = s->lean;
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

static int idle_now(const SBC_PANEL *p, const SBC_PROFILE *f)
{
    return p->preview || (f->idle_minutes && p->quiet >= f->idle_minutes * 1800u) ? f->idle_effect : SBC_IDLE_NOTHING;
}

int sbc_out_kind(const SBC_PANEL *p, const SBC_PROFILE *f, const SBC_SETTINGS *cfg, const SBC_GUEST *g)
{
    int idle = idle_now(p, f);
    if (g && sbc_guest_holds(g)) return SBC_KIND_USUAL;
    if (g && g->show) return g->show - 1 == SBC_WAVE_ROLL || g->show - 1 == SBC_WAVE_FLICKER ? SBC_KIND_SHOW : SBC_KIND_USUAL;
    if (cfg->mode != SBC_LIGHTS_GAME) return SBC_KIND_USUAL;
    if (idle) return idle == SBC_IDLE_WAVE || idle == SBC_IDLE_FLICKER ? SBC_KIND_SHOW : SBC_KIND_USUAL;
    if (p->show) return p->show - 1 == SBC_WAVE_ROLL || p->show - 1 == SBC_WAVE_FLICKER ? SBC_KIND_SHOW : SBC_KIND_USUAL;
    return p->flash ? SBC_KIND_FLASH : SBC_KIND_USUAL;
}

void sbc_out_auto(uint8_t out[SBC_USB_OUT_LEN], const SBC_STATE *s,
                  const SBC_PANEL *p, const SBC_PROFILE *f, const SBC_SETTINGS *cfg)
{
    int i;
    sbc_out_init(out);
    if (cfg->mode == SBC_LIGHTS_OFF) return;

    if (cfg->mode == SBC_LIGHTS_GAME) {
        int idle = idle_now(p, f);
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
            case SBC_IDLE_WAVE:    v = show_level(SBC_WAVE_ROLL, p->ticks, i, NULL); floor = 0; break;
            case SBC_IDLE_FLICKER: v = show_level(SBC_WAVE_FLICKER, p->ticks, i, NULL); floor = 0; break;
            case SBC_IDLE_RADAR:   v = show_level(SBC_WAVE_RADAR, p->ticks, i, NULL); floor = 0; break;
            case SBC_IDLE_ALARM:   v = show_level(SBC_WAVE_ALARM, p->ticks, i, NULL); floor = 0; break;
            case SBC_IDLE_AMMO:    v = clamp(show_level(SBC_WAVE_AMMO, p->ticks, i, NULL)); floor = 0; break;
            case SBC_IDLE_OWN:     v = show_level(SBC_WAVE_OWN, p->ticks, i, &f->show); floor = 0; break;
            case SBC_IDLE_BREATHE: v = wave_level(p->ticks * 340u); floor = 0; break;
            }
            v = floor + v * (top - floor) / SBC_FULL;
            /* Turned down, a lamp the aiming lever has just lit would be out or flicker. */
            if (!idle && !gear && !p->show && p->pointed >> (lamp - 1) & 1 && v < f->aim.start) v = f->aim.start < top ? f->aim.start : top;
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

/* ---- Lights from games -------------------------------------------------- */

static uint16_t hold_reports(uint8_t tenths) { return tenths == SBC_HOLD_FOREVER ? 0xFFFF : (uint16_t)(tenths * 25); }

int sbc_guest_light(SBC_GUEST *g, const uint8_t *in, size_t len)
{
    int i;
    if (len < SBC_HID_LIGHT_LEN || in[0] != SBC_HID_ID_LIGHT || in[2] >> 4 >= SBC_GUEST_COUNT) return 0;
    for (i = 0; i < SBC_PANEL_LAMPS; i++) {
        if (!(in[3 + i / 8] >> i % 8 & 1)) continue;
        g->lamp[i].level = in[2] & 15;
        g->lamp[i].effect = in[2] >> 4;
        g->lamp[i].left = hold_reports(in[1]);
    }
    return 1;
}

int sbc_guest_play(SBC_GUEST *g, const uint8_t *in, size_t len)
{
    if (len < SBC_HID_PLAY_LEN || in[0] != SBC_HID_ID_PLAY || in[2] >= SBC_WAVE_COUNT) return 0;
    if (!g->show || g->show != in[2] + 1) g->show_from = g->clock; /* asking again only makes it last longer */
    g->show_left = hold_reports(in[1]);
    g->show = g->show_left ? in[2] + 1 : 0;
    return 1;
}

void sbc_guest_tick(SBC_GUEST *g)
{
    int i;
    g->clock++;
    for (i = 0; i < SBC_PANEL_LAMPS; i++)
        if (g->lamp[i].left && g->lamp[i].left != 0xFFFF) g->lamp[i].left--;
    if (g->show && g->show_left != 0xFFFF && !--g->show_left) g->show = 0;
}

uint64_t sbc_guest_holds(const SBC_GUEST *g)
{
    uint64_t holds = 0;
    int i;
    for (i = 0; i < SBC_PANEL_LAMPS; i++) if (g->lamp[i].left && g->lamp[i].level) holds |= 1ULL << i;
    return holds;
}

void sbc_guest_lamps(const SBC_GUEST *g, const SBC_PROFILE *f, uint8_t out[SBC_USB_OUT_LEN])
{
    uint32_t t = g->clock % 250, tri = t < 125 ? t : 249 - t; /* one second */
    int i;
    for (i = 0; i < SBC_PANEL_LAMPS; i++) {
        if (i == SBC_LAMP_GEAR_R - 1 - SBC_LAMP_FIRST) continue; /* not wired */
        if (g->show) {
            int v = show_level(g->show - 1, (g->clock - g->show_from) * 3 / 25, i, &f->show);
            if (v >= 0) sbc_out_set_lamp(out, i + SBC_LAMP_FIRST, (uint8_t)(v / 16));
        }
        if (g->lamp[i].left) {
            uint8_t v = g->lamp[i].level;
            if (g->lamp[i].effect == SBC_GUEST_BLINK) v = g->clock % 125 < 63 ? v : 0;
            if (g->lamp[i].effect == SBC_GUEST_PULSE) v = (uint8_t)(v * tri / 124);
            sbc_out_set_lamp(out, i + SBC_LAMP_FIRST, v);
        }
    }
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
    0x85, SBC_HID_ID_LAYER,       0x95, SBC_HID_LAYER_LEN - 1,    0x09, 0x0B, 0xB1, 0x02,
    0x85, SBC_HID_ID_MACROS,      0x95, SBC_HID_MACROS_LEN - 1,   0x09, 0x0C, 0xB1, 0x02,
    0x85, SBC_HID_ID_CURVES,      0x95, SBC_HID_CURVES_LEN - 1,   0x09, 0x0F, 0xB1, 0x02,
    0x85, SBC_HID_ID_SHOW,        0x95, SBC_HID_SHOW_LEN - 1,     0x09, 0x10, 0xB1, 0x02,
    0x85, SBC_HID_ID_LIGHT,       0x95, SBC_HID_LIGHT_LEN - 1,    0x09, 0x11, 0x91, 0x02,
    0x85, SBC_HID_ID_PLAY,        0x95, SBC_HID_PLAY_LEN - 1,     0x09, 0x12, 0x91, 0x02,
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

static const uint8_t descriptor_mouse[] = {
    0x05, 0x01,                   /* Usage Page (Generic Desktop)             */
    0x09, 0x02,                   /* Usage (Mouse)                            */
    0xA1, 0x01,                   /* Collection (Application)                 */
    0x85, SBC_HID_ID_MOUSE,       /*   Report ID                              */
    0x09, 0x01, 0xA1, 0x00,       /*   Pointer, Collection (Physical)         */
    0x05, 0x09,                   /*     Usage Page (Button)                  */
    0x19, 0x01, 0x29, 0x05,       /*     1..5                                 */
    0x15, 0x00, 0x25, 0x01, 0x35, 0x00, 0x45, 0x01,
    0x75, 0x01, 0x95, 0x05, 0x81, 0x02,
    0x95, 0x03, 0x81, 0x03,       /*     padding                              */
    0x05, 0x01,                   /*     Usage Page (Generic Desktop)         */
    0x16, 0x01, 0x80, 0x26, 0xFF, 0x7F, /* -32767..32767                      */
    0x36, 0x01, 0x80, 0x46, 0xFF, 0x7F,
    0x09, 0x30, 0x09, 0x31,       /*     X, Y                                 */
    0x75, 0x10, 0x95, 0x02, 0x81, 0x06, /* Input (Data,Var,Rel)               */
    0x15, 0x81, 0x25, 0x7F, 0x35, 0x81, 0x45, 0x7F, /* -127..127              */
    0x09, 0x38,                   /*     Wheel                                */
    0x75, 0x08, 0x95, 0x01, 0x81, 0x06,
    0x05, 0x0C, 0x0A, 0x38, 0x02, 0x81, 0x06, /* AC Pan                       */
    0xC0,
    0xC0                          /* End Collection                           */
};

/* Windows cannot take both ways of pointing in one device. */
static const uint8_t descriptor_pointer[] = {
    0x05, 0x01,                   /* Usage Page (Generic Desktop)             */
    0x09, 0x02,                   /* Usage (Mouse)                            */
    0xA1, 0x01,                   /* Collection (Application)                 */
    0x85, SBC_HID_ID_POINTER,     /*   Report ID                              */
    0x09, 0x01, 0xA1, 0x00,       /*   Pointer, Collection (Physical)         */
    0x05, 0x09, 0x19, 0x01, 0x29, 0x03, /* buttons, never pressed             */
    0x15, 0x00, 0x25, 0x01, 0x35, 0x00, 0x45, 0x01,
    0x75, 0x01, 0x95, 0x03, 0x81, 0x02,
    0x95, 0x05, 0x81, 0x03,       /*     padding                              */
    0x05, 0x01,                   /*     Usage Page (Generic Desktop)         */
    0x26, 0xFF, 0x7F, 0x46, 0xFF, 0x7F, /* 0..32767                           */
    0x09, 0x30, 0x09, 0x31,       /*     X, Y                                 */
    0x75, 0x10, 0x95, 0x02, 0x81, 0x02, /* Input (Data,Var,Abs)               */
    0xC0,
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
    if (devices & SBC_HAS_MOUSE) ADD(descriptor_mouse);
    if (devices & SBC_HAS_POINTER) ADD(descriptor_pointer);
#undef ADD
    return n;
}

size_t sbc_hid_pad_descriptor(uint8_t out[SBC_HID_DESCRIPTOR_MAX])
{
    memcpy(out, descriptor_pad, sizeof(descriptor_pad));
    return sizeof(descriptor_pad);
}

/* ---- What each control sends -------------------------------------------- */

uint64_t sbc_controls(const SBC_STATE *s)
{
    uint64_t b = s->buttons & ((1ULL << SBC_BTN_COUNT) - 1);
    if (s->gear == SBC_GEAR_R)             b |= 1ULL << SBC_CTL_GEAR_R;
    else if (s->gear == SBC_GEAR_N)        b |= 1ULL << (SBC_CTL_GEAR_R + 1);
    else if (s->gear >= 1 && s->gear <= 5) b |= 1ULL << (SBC_CTL_GEAR_R + 1 + s->gear);
    return b | 1ULL << (SBC_CTL_TUNER_0 + (s->tuner & 15)) | (uint64_t)(s->modes & 3) << SBC_CTL_SHIFTED;
}

void sbc_map_defaults(SBC_MAP *m)
{
    int i;
    memset(m, 0, sizeof(*m));
    for (i = 0; i < SBC_CTL_COUNT; i++) m->control[i].code = (uint8_t)(i + 1);
}

static int key_ok(uint8_t k) { return (k >= SBC_KEY_FIRST && k <= SBC_KEY_LAST) || (k >= 0xE0 && k <= 0xE7); }

static int action_ok(const SBC_ACTION *a, int macros)
{
    if (a->when >= SBC_WHEN_COUNT) return 0;
    switch (a->kind) {
    case SBC_SEND_JOY:     return a->code >= 1 && a->code <= SBC_CTL_COUNT;
    case SBC_SEND_NOTHING: return 1;
    case SBC_SEND_KEY:     return key_ok(a->code);
    case SBC_SEND_PAD:     return a->code < SBC_PAD_COUNT;
    case SBC_SEND_MOUSE:   return a->code < SBC_MOUSE_COUNT;
    case SBC_SEND_MACRO:   return macros && a->code < SBC_MACRO_COUNT;
    }
    return 0;
}

static int axis_ok(const SBC_AXIS_ACTION *a)
{
    switch (a->kind) {
    case SBC_SEND_JOY: case SBC_SEND_NOTHING: return 1;
    case SBC_SEND_KEY:   return (!a->a || key_ok(a->a)) && (!a->b || key_ok(a->b)) && a->level >= 5 && a->level <= 95;
    case SBC_SEND_PAD:   return a->a < SBC_PAD_AXES && a->b <= 1;
    case SBC_SEND_MOUSE: return a->a < SBC_MOUSE_AXES && a->b >> 1 < SBC_MOUSE_WAYS && a->level >= 1 && a->level <= 100 &&
                                !(a->b >> 1 == SBC_MOUSE_PLACE && a->a > SBC_MOUSE_Y);
    }
    return 0;
}

int sbc_map_valid(const SBC_MAP *m)
{
    int i;
    if (m->flags & ~SBC_MAP_NO_JOYSTICK) return 0;
    for (i = 0; i < SBC_CTL_COUNT; i++) if (!action_ok(&m->control[i], 1)) return 0;
    for (i = 0; i < SBC_AXIS_COUNT; i++) if (!axis_ok(&m->axis[i])) return 0;
    return 1;
}

void sbc_layer_defaults(SBC_LAYER *l)
{
    int i;
    memset(l, 0, sizeof(*l));
    for (i = 0; i < SBC_CTL_COUNT; i++) l->control[i].kind = SBC_SEND_SAME;
    for (i = 0; i < SBC_AXIS_COUNT; i++) l->axis[i].kind = SBC_SEND_SAME;
    for (i = 0; i < 2 * SBC_DIALS; i++) {
        SBC_DIAL *d = &l->dial[i / SBC_DIALS][i % SBC_DIALS];
        d->way = i / SBC_DIALS ? SBC_DIAL_SAME : SBC_DIAL_PLACES;
        d->up.kind = d->down.kind = SBC_SEND_NOTHING;
    }
}

int sbc_layer_valid(const SBC_LAYER *l)
{
    int i;
    if (l->shift > SBC_CTL_COUNT || l->mouse > SBC_CTL_COUNT || l->shift_way >= SBC_ON_COUNT || l->mouse_way >= SBC_ON_COUNT) return 0;
    for (i = 0; i < 2 * SBC_DIALS; i++) {
        const SBC_DIAL *d = &l->dial[i / SBC_DIALS][i % SBC_DIALS];
        if (d->way > (i / SBC_DIALS ? SBC_DIAL_SAME : SBC_DIAL_MOVES) || !action_ok(&d->up, 1) || !action_ok(&d->down, 1)) return 0;
    }
    for (i = 0; i < SBC_CTL_COUNT; i++) if (l->control[i].kind != SBC_SEND_SAME && !action_ok(&l->control[i], 1)) return 0;
    for (i = 0; i < SBC_AXIS_COUNT; i++) if (l->axis[i].kind != SBC_SEND_SAME && !axis_ok(&l->axis[i])) return 0;
    return 1;
}

int sbc_macros_valid(const SBC_MACROS *m)
{
    int i, total = 0;
    for (i = 0; i < SBC_MACRO_COUNT; i++) {
        if (m->macro[i].end >= SBC_MACRO_ENDS) return 0;
        total += m->macro[i].steps;
    }
    if (total > SBC_MACRO_STEPS) return 0;
    for (i = 0; i < total; i++) {
        SBC_ACTION a = { m->step[i].kind, 0, m->step[i].code };
        if (m->step[i].hold > 1 || !action_ok(&a, 0)) return 0;
    }
    return 1;
}

void sbc_controls_defaults(SBC_CONTROLS *c)
{
    memset(c, 0, sizeof(*c));
    sbc_map_defaults(&c->map);
    sbc_layer_defaults(&c->layer);
    sbc_curve_defaults(c->curve);
}

static uint8_t kind_device(uint8_t kind)
{
    return kind == SBC_SEND_KEY ? SBC_HAS_KEY : kind == SBC_SEND_PAD ? SBC_HAS_PAD : kind == SBC_SEND_MOUSE ? SBC_HAS_MOUSE : 0;
}

static uint8_t action_device(const SBC_ACTION *a, const SBC_MACROS *m)
{
    int i, first = 0;
    uint8_t has = 0;
    if (a->kind != SBC_SEND_MACRO) return kind_device(a->kind);
    for (i = 0; i < a->code; i++) first += m->macro[i].steps;
    for (i = 0; i < m->macro[a->code].steps; i++) has |= kind_device(m->step[first + i].kind);
    return has;
}

static uint8_t axis_device(const SBC_AXIS_ACTION *a)
{
    return a->kind == SBC_SEND_MOUSE && a->b >> 1 == SBC_MOUSE_PLACE ? SBC_HAS_POINTER : kind_device(a->kind);
}

uint8_t sbc_map_devices(const SBC_CONTROLS *c)
{
    uint8_t has = c->map.flags & SBC_MAP_NO_JOYSTICK ? 0 : SBC_HAS_JOY;
    int i, set;
    for (i = 0; i < SBC_CTL_COUNT; i++) {
        has |= action_device(&c->map.control[i], &c->macros);
        if (c->layer.shift) has |= action_device(&c->layer.control[i], &c->macros);
    }
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        has |= axis_device(&c->map.axis[i]);
        if (c->layer.shift) has |= axis_device(&c->layer.axis[i]);
    }
    for (set = 0; set < (c->layer.shift ? 2 : 1); set++)
        for (i = 0; i < SBC_DIALS; i++) {
            const SBC_DIAL *d = &c->layer.dial[set][i];
            if (d->way == SBC_DIAL_MOVES) has |= action_device(&d->up, &c->macros) | action_device(&d->down, &c->macros);
        }
    return has;
}

void sbc_reports_neutral(SBC_REPORTS *r)
{
    int i;
    memset(r, 0, sizeof(*r));
    r->joy[0] = SBC_HID_ID_INPUT;
    r->keys[0] = SBC_HID_ID_KEYS;
    r->pad[0] = SBC_HID_ID_PAD;
    r->pointer[0] = SBC_HID_ID_POINTER;
    for (i = 0; i < 5; i++) wr16(r->joy + 1 + 2 * i, 0x8000); /* pedals rest at 0 */
    for (i = 0; i < 4; i++) wr16(r->pad + 1 + 2 * i, 0x8000);
}

static int32_t take(int32_t *from, int32_t max)
{
    int32_t v = *from > max ? max : *from < -max ? -max : *from;
    *from -= v;
    return v;
}

void sbc_mouse_take(SBC_MOUSE *m, uint8_t out[SBC_HID_MOUSE_LEN])
{
    out[0] = SBC_HID_ID_MOUSE;
    out[1] = m->buttons;
    wr16(out + 2, (uint16_t)take(&m->x, 32767));
    wr16(out + 4, (uint16_t)take(&m->y, 32767));
    out[6] = (uint8_t)take(&m->wheel, 127);
    out[7] = (uint8_t)take(&m->pan, 127);
}

static void key_down(SBC_REPORTS *r, uint8_t k)
{
    if (k >= 0xE0) r->keys[1] |= (uint8_t)(1 << (k - 0xE0));
    else if (k) r->keys[2 + (k - SBC_KEY_FIRST) / 8] |= (uint8_t)(1 << (k - SBC_KEY_FIRST) % 8);
}

typedef struct { uint64_t joy; uint32_t pad; uint32_t macros; uint8_t mouse_on; SBC_REPORTS *r; } SENDING;

/* begins: in this report for the first time, which is what turns the wheel. */
static void send(SENDING *o, uint8_t kind, uint8_t code, int begins)
{
    switch (kind) {
    case SBC_SEND_JOY:   o->joy |= 1ULL << (code - 1); break;
    case SBC_SEND_KEY:   key_down(o->r, code); break;
    case SBC_SEND_PAD:   o->pad |= 1u << code; break;
    case SBC_SEND_MACRO: o->macros |= 1u << code; break;
    case SBC_SEND_MOUSE:
        if (!o->mouse_on) break;
        if (code <= SBC_MOUSE_FORWARD) o->r->mouse.buttons |= (uint8_t)(1 << code);
        else if (!begins) break;
        else if (code == SBC_MOUSE_WHEEL_UP)   o->r->mouse.wheel++;
        else if (code == SBC_MOUSE_WHEEL_DOWN) o->r->mouse.wheel--;
        else if (code == SBC_MOUSE_WHEEL_LEFT) o->r->mouse.pan--;
        else                                   o->r->mouse.pan++;
        break;
    }
}

/* Whether what a control puts on is on. */
static int put_on(uint8_t control, uint8_t way, uint8_t mode, uint64_t now, uint64_t hit, uint8_t *pressed_on)
{
    if (!control) return 0;
    if (way == SBC_ON_WHILE) { *pressed_on &= ~mode; return now >> (control - 1) & 1; }
    if (hit >> (control - 1) & 1) *pressed_on ^= mode;
    return (*pressed_on & mode) != 0;
}

#define DIAL_ON  10 /* reports each move is sent for, and the pause after it */
#define MACRO_GAP 5 /* reports between steps, so that the same key twice is two presses */
#define WHEEL_REPEAT 25

static void run_dial(SBC_MAPPER *w, int i, const SBC_DIAL *d, int at, SENDING *o)
{
    int moved = at - w->dial[i].at;
    if (at < 0) moved = 0; /* the gear lever is between two gears */
    else w->dial[i].at = (int8_t)at;
    if (i == SBC_DIAL_TUNER && moved) moved = moved > 8 ? moved - 16 : moved < -8 ? moved + 16 : moved; /* it goes round */
    if (d->way != SBC_DIAL_MOVES) { w->dial[i].left = 0; return; }
    if (moved) {
        int left = w->dial[i].left;
        if ((left > 0) != (moved > 0)) left = 0; /* turned back: forget what was still to come */
        left += moved;
        w->dial[i].left = (int8_t)(left > 15 ? 15 : left < -15 ? -15 : left);
    }
    if (!w->dial[i].clock) {
        if (!w->dial[i].left) return;
        w->dial[i].act = w->dial[i].left > 0 ? d->up : d->down;
        w->dial[i].left += w->dial[i].left > 0 ? -1 : 1;
        w->dial[i].clock = 2 * DIAL_ON;
    }
    if (w->dial[i].clock > DIAL_ON) send(o, w->dial[i].act.kind, w->dial[i].act.code, w->dial[i].clock == 2 * DIAL_ON);
    w->dial[i].clock--;
}

static void run_macros(SBC_MAPPER *w, const SBC_MACROS *m, SENDING *o)
{
    int i, n, first = 0;
    uint32_t held = o->macros;
    for (i = 0; i < SBC_MACRO_COUNT; first += m->macro[i++].steps) {
        int count = m->macro[i].steps, down = held >> i & 1;
        const SBC_MACRO_STEP *s = &m->step[first];
        /* on: 1 running, 2 done but its control is still held */
        if (!w->macro[i].on && down && count) { w->macro[i].on = 1; w->macro[i].step = 0; w->macro[i].clock = 0; }
        if (!w->macro[i].on) continue;
        if (w->macro[i].step >= count) {
            if (!down || !count) { w->macro[i].on = 0; continue; }
            if (m->macro[i].end == SBC_MACRO_REPEAT) { w->macro[i].step = 0; w->macro[i].clock = 0; }
            else if (m->macro[i].end == SBC_MACRO_ONCE) continue;
        }
        for (n = 0; n < w->macro[i].step && n < count; n++) if (s[n].hold) send(o, s[n].kind, s[n].code, 0);
        if (w->macro[i].step < count) {
            const SBC_MACRO_STEP *now = &s[w->macro[i].step];
            int on = now->time * 5 / 2, gap = now->hold || now->kind == SBC_SEND_NOTHING ? 0 : MACRO_GAP;
            if (on < 1) on = 1;
            if (w->macro[i].clock < on) send(o, now->kind, now->code, w->macro[i].clock == 0);
            if (++w->macro[i].clock >= on + gap) { w->macro[i].clock = 0; w->macro[i].step++; }
        }
    }
}

/* An axis as a mouse. v is the axis, from 0 to 65535. */
static void run_mouse(SBC_MAPPER *w, int axis, const SBC_AXIS_ACTION *a, int v, SBC_REPORTS *r)
{
    int pedal = axis >= SBC_AXIS_PEDAL_LEFT, way = a->b >> 1, sign = a->b & 1 ? -1 : 1;
    int scale = a->a < SBC_MOUSE_WHEEL ? 80 : 1; /* the wheel counts in notches */
    int first = !(w->tracking >> axis & 1), was = w->held_at[axis];

    if (way == SBC_MOUSE_SPEED) {
        int d = pedal ? v >> 1 : v - 0x8000;
        w->tracking &= ~(1 << axis);
        w->rest[a->a] += sign * d * a->level * scale / 500; /* at 100: 4000 a second, or 50 notches */
        return;
    }
    /* Its noise, a few units of a ten-bit converter, must not move anything. */
    if (first) w->held_at[axis] = v;
    else if (v > was + 160) w->held_at[axis] = v - 160;
    else if (v < was - 160) w->held_at[axis] = v + 160;
    w->tracking |= 1 << axis;
    if (way == SBC_MOUSE_FOLLOW) {
        if (!first) w->rest[a->a] += sign * (w->held_at[axis] - was) * a->level * scale / 4; /* end to end at 100: 4000 */
    } else if (first || w->held_at[axis] != was) {
        int at = w->held_at[axis];
        if (at < 400) at = 0; else if (at > 65135) at = 65535; /* so that the noise margin does not keep it off the edges */
        if (sign < 0) at = 65535 - at;
        w->place[a->a] = (uint16_t)(16384 + (at - 32768) / 2 * a->level / 100);
        r->pointed = 1;
    }
}

void sbc_map_run(SBC_MAPPER *w, const SBC_CONTROLS *c, const SBC_STATE *s,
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
    const SBC_LAYER *l = &c->layer;
    uint64_t now = sbc_controls(s), hit, skip = 0;
    int stick[4] = {0}, trigger[2] = {0};
    SENDING o = {0};
    int i, second;

    sbc_reports_neutral(r);
    o.r = r;
    if (!w->ready) { /* what is on already is not news */
        w->was = now;
        w->dial[SBC_DIAL_GEAR].at = 1;
        w->dial[SBC_DIAL_TUNER].at = (int8_t)s->tuner;
        w->place[0] = w->place[1] = 16384; /* where an axis nobody points with stays */
        if (s->gear) w->dial[SBC_DIAL_GEAR].at = (int8_t)(s->gear < 0 ? s->gear + 2 : s->gear + 1);
    }
    hit = now & ~w->was;

    /* The two that put something on do nothing else. */
    if (l->shift) skip |= 1ULL << (l->shift - 1);
    if (l->mouse) skip |= 1ULL << (l->mouse - 1);
    w->modes = 0;
    if (put_on(l->shift, l->shift_way, SBC_MODE_SHIFTED, now, hit, &w->pressed_on)) w->modes |= SBC_MODE_SHIFTED;
    if (!l->mouse || put_on(l->mouse, l->mouse_way, SBC_MODE_MOUSE, now, hit, &w->pressed_on)) w->modes |= SBC_MODE_MOUSE;
    second = w->modes & SBC_MODE_SHIFTED;
    o.mouse_on = (w->modes & SBC_MODE_MOUSE) != 0;
    if (!w->ready) { if (second) w->second = now; w->ready = 1; }
    /* A control keeps the set it was pressed in, or letting go of shift first
     * would leave something half done. */
    w->second = (w->second & ~hit) | (second ? hit : 0);

    for (i = 0; i < SBC_CTL_COUNT; i++) {
        const SBC_ACTION *a = &c->map.control[i];
        int on = now >> i & 1, before = w->was >> i & 1, begins = on && !before, from = w->second >> i & 1;
        int dial = i < SBC_CTL_GEAR_R ? -1 : i < SBC_CTL_TUNER_0 ? SBC_DIAL_GEAR : SBC_DIAL_TUNER;
        if (from && l->control[i].kind != SBC_SEND_SAME) a = &l->control[i];
        if (dial >= 0) { /* sent by its moves instead */
            const SBC_DIAL *d = &l->dial[from][dial];
            if (d->way == SBC_DIAL_SAME) d = &l->dial[0][dial];
            if (d->way == SBC_DIAL_MOVES) { w->tap[i] = 0; continue; }
        }
        if (skip >> i & 1) { w->tap[i] = 0; continue; }
        if (a->when != SBC_WHILE_ON) {
            begins = on != before && (on || a->when == SBC_TAP_BOTH);
            if (begins) w->tap[i] = SBC_TAP_REPORTS;
            on = w->tap[i] != 0;
            if (w->tap[i]) w->tap[i]--;
        } else if (!on || a->kind != SBC_SEND_MOUSE) w->tap[i] = 0;
        else { /* the wheel goes on turning */
            if (begins || w->tap[i] >= WHEEL_REPEAT) { w->tap[i] = 0; begins = 1; }
            w->tap[i]++;
        }
        if (on) send(&o, a->kind, a->code, begins);
    }
    w->was = now;

    for (i = 0; i < SBC_DIALS; i++) {
        const SBC_DIAL *d = &l->dial[second][i];
        int at = i == SBC_DIAL_TUNER ? s->tuner : !s->gear ? -1 : s->gear < 0 ? s->gear + 2 : s->gear + 1;
        if (d->way == SBC_DIAL_SAME) d = &l->dial[0][i];
        run_dial(w, i, d, at, &o);
    }
    run_macros(w, &c->macros, &o);

    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        int axis = slot[i], plain = sbc_cal_apply(s->axis[axis], &cal[axis]), v = sbc_curve_apply((uint16_t)plain, axis, &c->curve[axis]);
        int pedal = axis >= SBC_AXIS_PEDAL_LEFT;
        const SBC_AXIS_ACTION *a = &c->map.axis[axis];
        if (second && l->axis[axis].kind != SBC_SEND_SAME) a = &l->axis[axis];
        if (a->kind != SBC_SEND_KEY) w->axis_on[axis] = 0;
        if (a->kind != SBC_SEND_MOUSE || !o.mouse_on) w->tracking &= ~(1 << axis);
        if (a->kind == SBC_SEND_JOY) wr16(r->joy + 1 + 2 * i, (uint16_t)v);
        else if (a->kind == SBC_SEND_MOUSE) { if (o.mouse_on) run_mouse(w, axis, a, v, r); }
        else if (a->kind == SBC_SEND_KEY) {
            /* percent of the way out, with some slack so that a key does not chatter */
            int out = pedal ? plain * 100 / 65535 : (plain - 0x8000) * 100 / 0x7FFF, k;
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
    for (i = 0; i < SBC_MOUSE_AXES; i++) {
        int32_t whole = w->rest[i] / 32768;
        w->rest[i] = o.mouse_on ? w->rest[i] - whole * 32768 : 0;
        *(i == SBC_MOUSE_X ? &r->mouse.x : i == SBC_MOUSE_Y ? &r->mouse.y : i == SBC_MOUSE_WHEEL ? &r->mouse.wheel : &r->mouse.pan) += whole;
    }
    for (i = 0; i < 2; i++) wr16(r->pointer + 2 + 2 * i, w->place[i]);

    for (i = 0; i < 8; i++) r->joy[17 + i] = (uint8_t)(o.joy >> (8 * i));
    if (o.pad >> SBC_PAD_LT & 1) trigger[0] = 1023;
    if (o.pad >> SBC_PAD_RT & 1) trigger[1] = 1023;
    for (i = 0; i < 4; i++) wr16(r->pad + 1 + 2 * i, (uint16_t)(stick[i] + 0x8000));
    for (i = 0; i < 2; i++) wr16(r->pad + 9 + 2 * i, (uint16_t)trigger[i]);
    r->pad[13] = hat[o.pad >> SBC_PAD_UP & 15];
    r->pad[14] = (uint8_t)o.pad;
    r->pad[15] = (uint8_t)(o.pad >> 8 & 7);
}

static uint8_t *put_controls(uint8_t *p, const SBC_ACTION *control, const SBC_AXIS_ACTION *axis)
{
    int i;
    for (i = 0; i < SBC_CTL_COUNT; i++) { *p++ = (uint8_t)(control[i].kind | control[i].when << 4); *p++ = control[i].code; }
    for (i = 0; i < SBC_AXIS_COUNT; i++) { *p++ = axis[i].kind; *p++ = axis[i].a; *p++ = axis[i].b; *p++ = axis[i].level; }
    return p;
}

static void get_controls(const uint8_t *p, SBC_ACTION *control, SBC_AXIS_ACTION *axis)
{
    int i;
    for (i = 0; i < SBC_CTL_COUNT; i++) { control[i].kind = *p & 15; control[i].when = *p++ >> 4; control[i].code = *p++; }
    for (i = 0; i < SBC_AXIS_COUNT; i++) { axis[i].kind = *p++; axis[i].a = *p++; axis[i].b = *p++; axis[i].level = *p++; }
}

void sbc_layer_encode(uint8_t out[SBC_HID_LAYER_LEN], const SBC_LAYER *l, uint8_t flags)
{
    uint8_t *p = out + 6;
    int i;
    out[0] = SBC_HID_ID_LAYER; out[1] = flags;
    out[2] = l->shift; out[3] = l->shift_way; out[4] = l->mouse; out[5] = l->mouse_way;
    for (i = 0; i < 2 * SBC_DIALS; i++) {
        const SBC_DIAL *d = &l->dial[i / SBC_DIALS][i % SBC_DIALS];
        *p++ = d->way; *p++ = d->up.kind; *p++ = d->up.code; *p++ = d->down.kind; *p++ = d->down.code;
    }
    put_controls(p, l->control, l->axis);
}

int sbc_layer_decode(const uint8_t *in, size_t len, SBC_LAYER *l, uint8_t *flags)
{
    SBC_LAYER t;
    const uint8_t *p = in + 6;
    int i;
    if (len < SBC_HID_LAYER_LEN || in[0] != SBC_HID_ID_LAYER) return 0;
    memset(&t, 0, sizeof(t));
    t.shift = in[2]; t.shift_way = in[3]; t.mouse = in[4]; t.mouse_way = in[5];
    for (i = 0; i < 2 * SBC_DIALS; i++) {
        SBC_DIAL *d = &t.dial[i / SBC_DIALS][i % SBC_DIALS];
        d->way = *p++; d->up.kind = *p++; d->up.code = *p++; d->down.kind = *p++; d->down.code = *p++;
    }
    get_controls(p, t.control, t.axis);
    if (!sbc_layer_valid(&t)) return 0;
    *l = t;
    *flags = in[1];
    return 1;
}

void sbc_macros_encode(uint8_t out[SBC_HID_MACROS_LEN], const SBC_MACROS *m, uint8_t flags)
{
    uint8_t *p = out;
    int i;
    *p++ = SBC_HID_ID_MACROS; *p++ = flags;
    for (i = 0; i < SBC_MACRO_COUNT; i++) { *p++ = m->macro[i].steps; *p++ = m->macro[i].end; }
    for (i = 0; i < SBC_MACRO_STEPS; i++) { *p++ = (uint8_t)(m->step[i].kind | m->step[i].hold << 4); *p++ = m->step[i].code; *p++ = m->step[i].time; }
}

int sbc_macros_decode(const uint8_t *in, size_t len, SBC_MACROS *m, uint8_t *flags)
{
    SBC_MACROS t;
    const uint8_t *p = in + 2;
    int i;
    if (len < SBC_HID_MACROS_LEN || in[0] != SBC_HID_ID_MACROS) return 0;
    for (i = 0; i < SBC_MACRO_COUNT; i++) { t.macro[i].steps = *p++; t.macro[i].end = *p++; }
    for (i = 0; i < SBC_MACRO_STEPS; i++) { t.step[i].kind = *p & 15; t.step[i].hold = *p++ >> 4; t.step[i].code = *p++; t.step[i].time = *p++; }
    if (!sbc_macros_valid(&t)) return 0;
    *m = t;
    *flags = in[1];
    return 1;
}

void sbc_curves_encode(uint8_t out[SBC_HID_CURVES_LEN], const SBC_CURVE c[SBC_AXIS_COUNT], uint8_t flags)
{
    int i;
    out[0] = SBC_HID_ID_CURVES; out[1] = flags;
    for (i = 0; i < SBC_AXIS_COUNT; i++) { out[2 + 3 * i] = (uint8_t)c[i].curve; out[3 + 3 * i] = c[i].start; out[4 + 3 * i] = c[i].end; }
}

int sbc_curves_decode(const uint8_t *in, size_t len, SBC_CURVE c[SBC_AXIS_COUNT], uint8_t *flags)
{
    SBC_CURVE t[SBC_AXIS_COUNT];
    int i;
    if (len < SBC_HID_CURVES_LEN || in[0] != SBC_HID_ID_CURVES) return 0;
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        t[i].curve = (int8_t)in[2 + 3 * i]; t[i].start = in[3 + 3 * i]; t[i].end = in[4 + 3 * i];
        if (!sbc_curve_valid(&t[i])) return 0;
    }
    memcpy(c, t, sizeof(t));
    *flags = in[1];
    return 1;
}

void sbc_show_encode(uint8_t out[SBC_HID_SHOW_LEN], const SBC_SHOW *s, uint8_t flags)
{
    int i, n;
    memset(out, 0, SBC_HID_SHOW_LEN);
    out[0] = SBC_HID_ID_SHOW; out[1] = flags; out[2] = s->count;
    for (i = 0; i < s->count; i++) {
        uint8_t *p = out + 3 + 7 * i;
        for (n = 0; n < 5; n++) p[n] = (uint8_t)(s->frame[i].lamps >> 8 * n);
        p[5] = (uint8_t)(s->frame[i].level | s->frame[i].fade << 4);
        p[6] = s->frame[i].time;
    }
}

int sbc_show_decode(const uint8_t *in, size_t len, SBC_SHOW *s, uint8_t *flags)
{
    SBC_SHOW t;
    int i, n;
    if (len < SBC_HID_SHOW_LEN || in[0] != SBC_HID_ID_SHOW || in[2] > SBC_SHOW_FRAMES) return 0;
    memset(&t, 0, sizeof(t));
    t.count = in[2];
    for (i = 0; i < t.count; i++) {
        const uint8_t *p = in + 3 + 7 * i;
        for (n = 0; n < 5; n++) t.frame[i].lamps |= (uint64_t)p[n] << 8 * n;
        t.frame[i].level = p[5] & 15; t.frame[i].fade = p[5] >> 4; t.frame[i].time = p[6];
    }
    if (!sbc_show_valid(&t)) return 0;
    *s = t;
    *flags = in[1];
    return 1;
}

void sbc_map_encode(uint8_t out[SBC_HID_MAP_LEN], const SBC_MAP *m, uint8_t flags)
{
    uint8_t *p = out;
    *p++ = SBC_HID_ID_MAP;
    *p++ = flags;
    *p++ = m->flags;
    put_controls(p, m->control, m->axis);
}

int sbc_map_decode(const uint8_t *in, size_t len, SBC_MAP *m, uint8_t *flags)
{
    SBC_MAP t;
    const uint8_t *p = in + 3;
    if (len < SBC_HID_MAP_LEN || in[0] != SBC_HID_ID_MAP) return 0;
    t.flags = in[2];
    get_controls(p, t.control, t.axis);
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
    out[13] = s->aim.start; out[14] = (uint8_t)s->aim.bend; out[15] = s->aim.rest; out[16] = (uint8_t)(s->aim.dead + 1);
}

int sbc_settings_decode(const uint8_t *in, size_t len, SBC_SETTINGS *s, uint8_t *flags)
{
    SBC_SETTINGS t;
    size_t i;
    if (len < 8 || in[0] != SBC_HID_ID_SETTINGS) return 0;
    memset(&t, 0, sizeof(t));
    t.mode = in[2]; t.pressed = in[3]; t.idle = in[4]; t.gear = in[5]; t.startup = in[6]; t.nocombo = in[7];
    for (i = 8; i < 13 && i < len; i++) t.combo |= (uint64_t)in[i] << 8 * (i - 8);
    if (!t.combo) t.combo = SBC_COMBO;
    aim_light_defaults(&t.aim);
    if (len > 16 && in[16]) t.aim.dead = (uint8_t)(in[16] - 1);
    if (len > 15 && in[13]) { /* not from before 0.7 */ t.aim.start = in[13]; t.aim.bend = (int8_t)in[14]; t.aim.rest = in[15]; }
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
    t.show = f->show; /* these come in reports of their own */
    t.aim = f->aim;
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
