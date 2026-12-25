/* Unit tests for the protocol core. No framework: exit code is the result. */
#include "../src/core/sbc.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "motion.h"

static int fails, checks;
#define CHECK(c) do { checks++; if (!(c)) { fails++; printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #c); } } while (0)

/* Captured from a real controller at rest, tuner at 2, first gear. */
static const uint8_t REST[26] = {
    0x00,0x1a, 0x00,0x00,0x00,0x00,0x80,0x00, 0x00,0x82, 0xc0,0x87, 0xc0,0x00, 0x80,0x00,
    0x00,0x01, 0xc0,0x00, 0x80,0x00, 0x40,0x00, 0x02, 0x01 };

static uint16_t ax(const uint8_t *r, int slot) { return (uint16_t)(r[1 + 2*slot] | r[2 + 2*slot] << 8); }
static int btn(const uint8_t *r, int n) { return r[17 + (n-1)/8] >> ((n-1)%8) & 1; }

static void test_parse(void)
{
    SBC_STATE s; uint8_t r[26]; int b;
    CHECK(sbc_parse(REST, 26, &s));
    CHECK(s.buttons == 0);               /* constant bit 39 must not leak */
    CHECK(s.axis[SBC_AXIS_AIM_X] == 0x8200 && s.axis[SBC_AXIS_AIM_Y] == 0x87C0);
    CHECK(s.axis[SBC_AXIS_ROTATION] == 0x80C0);
    CHECK(s.axis[SBC_AXIS_PEDAL_RIGHT] == 0x0040);
    CHECK(s.tuner == 2 && s.gear == 1);
    CHECK(!sbc_parse(REST, 25, &s));     /* short */
    memcpy(r, REST, 26); r[1] = 0x14; CHECK(!sbc_parse(r, 26, &s));
    for (b = 0; b < SBC_BTN_COUNT; b++) {
        memcpy(r, REST, 26); r[2 + b/8] |= 1 << (b%8);
        CHECK(sbc_parse(r, 26, &s) && s.buttons == 1ULL << b);
    }
    memcpy(r, REST, 26); r[12] = 0x00; r[13] = 0x80; sbc_parse(r, 26, &s); CHECK(s.axis[SBC_AXIS_ROTATION] == 0);
    memcpy(r, REST, 26); r[12] = 0xC0; r[13] = 0x7F; sbc_parse(r, 26, &s); CHECK(s.axis[SBC_AXIS_ROTATION] == 0xFFC0);
}

static void test_cal(void)
{
    SBC_AXIS_CAL cal[SBC_AXIS_COUNT], bad; int i; uint32_t v;
    sbc_cal_defaults(cal);
    for (i = 0; i < SBC_AXIS_COUNT; i++) {
        uint16_t prev = 0;
        CHECK(sbc_cal_valid(&cal[i]));
        CHECK(sbc_cal_apply(0, &cal[i]) == 0);
        CHECK(sbc_cal_apply(0xFFC0, &cal[i]) == 0xFFFF && sbc_cal_apply(0xFFFF, &cal[i]) == 0xFFFF);
        if (i < SBC_AXIS_PEDAL_LEFT) CHECK(sbc_cal_apply(cal[i].center, &cal[i]) == 0x8000);
        for (v = 0; v <= 0xFFFF; v++) {  /* monotonic over the whole range */
            uint16_t o = sbc_cal_apply((uint16_t)v, &cal[i]);
            if (o < prev) { CHECK(!"monotonic"); break; }
            prev = o;
        }
    }
    bad = cal[0]; bad.max = bad.min;                 CHECK(!sbc_cal_valid(&bad));
    bad = cal[0]; bad.center = 0xFFFF;               CHECK(!sbc_cal_valid(&bad));
    bad = cal[0]; bad.deadzone = 0x8000;             CHECK(!sbc_cal_valid(&bad));
    bad = cal[SBC_AXIS_PEDAL_LEFT]; bad.deadzone = 0xFFFF; CHECK(!sbc_cal_valid(&bad));
}

static void hold(SBC_TRACK *t, SBC_STATE *s, int axis, uint16_t v, uint32_t reports)
{
    s->axis[axis] = v;
    while (reports--) sbc_track_feed(t, s, 1);
}

static void test_track(void)
{
    static const int ax3[3] = { SBC_AXIS_ROTATION, SBC_AXIS_SIGHT_X, SBC_AXIS_SIGHT_Y };
    SBC_TRACK t[SBC_AXIS_COUNT]; SBC_AXIS_CAL c, before; SBC_STATE s; size_t i; int a;

    /* The real recording: every spring-centred axis completes, and wherever it
     * settled reads as exact centre while both edges read as full travel. */
    sbc_parse(REST, 26, &s); sbc_track_init(t);
    for (i = 0; i < sizeof MOTION / sizeof *MOTION; i++) {
        for (a = 0; a < 3; a++) s.axis[ax3[a]] = MOTION[i][a];
        sbc_track_feed(t, &s, 4);
    }
    for (a = 0; a < 3; a++) {
        const SBC_TRACK *k = &t[ax3[a]];
        CHECK(sbc_track_done(k, ax3[a]) && sbc_track_result(k, ax3[a], &c));
        CHECK(sbc_cal_apply(k->rest_lo, &c) == 0x8000 && sbc_cal_apply(k->rest_hi, &c) == 0x8000);
        CHECK(sbc_cal_apply(k->lo, &c) == 0 && sbc_cal_apply(k->hi, &c) == 0xFFFF);
        CHECK(c.deadzone < 0x1800);
        CHECK(sbc_cal_apply(MOTION[i - 1][a], &c) == 0x8000);
        printf("  recorded %-9s rest %d..%d, deadzone %d\n", sbc_axis_names[ax3[a]],
               k->rest_lo - 0x8000, k->rest_hi - 0x8000, c.deadzone);
    }
    CHECK(!sbc_track_done(&t[SBC_AXIS_AIM_X], SBC_AXIS_AIM_X));
    CHECK(!sbc_track_done(&t[SBC_AXIS_PEDAL_LEFT], SBC_AXIS_PEDAL_LEFT));
    before = c;
    CHECK(!sbc_track_result(&t[SBC_AXIS_AIM_X], SBC_AXIS_AIM_X, &c) && !memcmp(&c, &before, sizeof c));

    /* Aiming lever: linear, no matter where it is left standing. */
    sbc_track_init(t); a = SBC_AXIS_AIM_Y;
    hold(t, &s, a, 0, 5); CHECK(!sbc_track_done(&t[a], a));
    hold(t, &s, a, 65472, 5); hold(t, &s, a, 0x9000, 500);
    c.deadzone = 0x0600;
    CHECK(sbc_track_done(&t[a], a) && sbc_track_result(&t[a], a, &c) && c.deadzone == 0x0600 && c.center == 32736);
    /* Measuring again leaves alone what somebody chose. */
    c.deadzone = 0x1333; CHECK(sbc_track_result(&t[a], a, &c) && c.deadzone == 0x1333);

    /* Passing through the middle, or being held off centre, is not rest. */
    a = SBC_AXIS_ROTATION;
    hold(t, &s, a, 0x0100, 100); hold(t, &s, a, 0x8000, 10); hold(t, &s, a, 0xFF00, 100);
    CHECK(!t[a].settled && !sbc_track_result(&t[a], a, &c));
    hold(t, &s, a, 0xB000, 500); CHECK(!t[a].settled);
    hold(t, &s, a, 0x8200, 60);  CHECK(t[a].settled == 2 && !sbc_track_done(&t[a], a));
    hold(t, &s, a, 0x0100, 10); hold(t, &s, a, 0x7E00, 60); CHECK(sbc_track_done(&t[a], a));

    /* Pedal: released reads zero. */
    a = SBC_AXIS_PEDAL_RIGHT;
    hold(t, &s, a, 64, 100); CHECK(!sbc_track_done(&t[a], a));
    hold(t, &s, a, 65472, 10); hold(t, &s, a, 0x0400, 60);
    CHECK(sbc_track_done(&t[a], a) && sbc_track_result(&t[a], a, &c));
    CHECK(sbc_cal_apply(0x0400, &c) == 0 && sbc_cal_apply(65472, &c) == 0xFFFF);
}

/* The joystick report with nothing remapped. */
static uint8_t map_devices(const SBC_MAP *m) { SBC_CONTROLS c; sbc_controls_defaults(&c); c.map = *m; return sbc_map_devices(&c); }
static void map_run(SBC_MAPPER *w, const SBC_MAP *m, const SBC_STATE *s, const SBC_AXIS_CAL *cal, SBC_REPORTS *r)
{
    SBC_CONTROLS c; sbc_controls_defaults(&c); c.map = *m; sbc_map_run(w, &c, s, cal, r);
}

static void sbc_hid_input(uint8_t *r, const SBC_STATE *s, const SBC_AXIS_CAL *cal)
{
    SBC_MAPPER w = {0}; SBC_MAP m; SBC_REPORTS all;
    sbc_map_defaults(&m); map_run(&w, &m, s, cal, &all); memcpy(r, all.joy, SBC_HID_INPUT_LEN);
}

static void test_hid_input(void)
{
    SBC_STATE s; SBC_AXIS_CAL cal[SBC_AXIS_COUNT]; uint8_t r[SBC_HID_INPUT_LEN]; int g, t, n, on;
    sbc_cal_defaults(cal);
    sbc_parse(REST, 26, &s);
    sbc_hid_input(r, &s, cal);
    CHECK(r[0] == 1 && ax(r, 2) == 0x8000 && ax(r, 3) == 0x8000 && ax(r, 4) == 0x8000);
    CHECK(ax(r, 5) == 0 && ax(r, 6) == 0 && ax(r, 7) == 0);
    s.axis[SBC_AXIS_PEDAL_MIDDLE] = 0xFFC0; sbc_hid_input(r, &s, cal);
    CHECK(ax(r, 5) == 0xFFFF && ax(r, 6) == 0 && ax(r, 7) == 0);

    for (g = -2; g <= 5; g++) for (t = 0; t < 16; t++) {
        int want = g == 0 ? 0 : g < 0 ? 42 + g : 41 + g;
        s.gear = (int8_t)g; s.tuner = (uint8_t)t; s.buttons = 0;
        sbc_hid_input(r, &s, cal);
        for (n = 1, on = 0; n <= 64; n++) on += btn(r, n);
        CHECK(on == (g ? 2 : 1));
        if (want) CHECK(btn(r, want));
        CHECK(btn(r, 47 + t));
    }
    s.gear = 0x40; sbc_hid_input(r, &s, cal);  /* garbage gear is ignored */
    for (n = 1, on = 0; n <= 64; n++) on += btn(r, n);
    CHECK(on == 1);
}

static void test_lights(void)
{
    SBC_STATE s; SBC_SETTINGS c; SBC_PANEL p; SBC_PROFILE f; uint8_t o[22];
    sbc_parse(REST, 26, &s); sbc_settings_defaults(&c); sbc_profile_defaults(&f); sbc_panel_init(&p, 0); s.gear = 1;
    c.mode = SBC_LIGHTS_SIMPLE;
    sbc_out_auto(o, &s, &p, &f, &c);
    CHECK(o[0] == 0 && o[1] == 0x16 && o[18] == 0xF0);
    s.buttons = 1ULL << SBC_BTN_EJECT; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0x0F);
    s.buttons = 1ULL << SBC_BTN_COMM5; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[16] == 0xF0);
    s.gear = SBC_GEAR_R; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[17] == 0xF0 && o[18] == 0);
    s.gear = 5; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[20] == 0xF0);
    s.buttons = 0; c.idle = 3; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0x33 && o[17] == 0);
    c.mode = SBC_LIGHTS_OFF; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0 && o[20] == 0);
    /* Game mode scales between idle and pressed, and leaves lamp 34 dark. */
    c.mode = SBC_LIGHTS_GAME; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0x33 && o[17] == 0);
    p.lamp[0].level = SBC_FULL; c.pressed = 10; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0x3A);
    c.pressed = 0; sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0x30); /* inverted panel */
}

#define B(x) (1ULL << SBC_BTN_##x)
#define LV(x) (p.lamp[SBC_BTN_##x + 1 - SBC_LAMP_FIRST].level / 16)

static int lit(const SBC_PANEL *p)
{
    int i, n = 0;
    for (i = 0; i < SBC_LAMP_BUTTONS; i++) n += p->lamp[i].level == SBC_FULL;
    return n;
}

static void run(SBC_PANEL *p, const SBC_PROFILE *f, int frames)
{
    while (frames--) sbc_panel_frame(p, f, 0);
}

static void test_panel(void)
{
    static const uint8_t flare[] = { 4, 8, 12, 15, 15 };
    static const uint8_t pulse2[] = { 2, 4, 6, 8, 10, 12, 14, 15, 13, 11, 9, 7, 5, 3, 1, 0 };
    SBC_PANEL p; SBC_PROFILE f; SBC_STATE s; int i, n;

    sbc_profile_defaults(&f); CHECK(sbc_profile_valid(&f));

    /* Press: up in four frames. Release: fifteen frames of afterglow. */
    sbc_panel_init(&p, 0);
    for (i = 0; i < 5; i++) { sbc_panel_frame(&p, &f, B(COMM1)); CHECK(LV(COMM1) == flare[i]); }
    for (i = 14; i >= 0; i--) { run(&p, &f, 1); CHECK(LV(COMM1) == i); }
    CHECK(LV(COMM2) == 0);

    /* Toggles stay lit until pressed again; holding toggles only once. */
    for (i = 0; i < 40; i++) sbc_panel_frame(&p, &f, i < 10 ? B(NIGHT_SCOPE) : 0);
    CHECK(LV(NIGHT_SCOPE) == 15);
    for (i = 0; i < 40; i++) sbc_panel_frame(&p, &f, i < 10 ? B(NIGHT_SCOPE) : 0);
    CHECK(LV(NIGHT_SCOPE) == 0);

    /* Gears: exactly one ends up lit; none between gears. */
    for (i = -2; i <= 5; i++) {
        int k, on = -1;
        { SBC_STATE g = {0}; g.gear = (int8_t)i; for (k = 0; k < 5; k++) sbc_panel_frame(&p, &f, sbc_controls(&g)); }
        for (k = SBC_LAMP_GEAR_R, n = 0; k <= SBC_LAMP_LAST; k++) if (p.lamp[k - SBC_LAMP_FIRST].level) { n++; on = k; }
        CHECK(n == (i != 0));
        if (i) CHECK(on == (i < 0 ? 37 + i : 36 + i) && p.lamp[on - SBC_LAMP_FIRST].level == SBC_FULL);
    }

    /* Without start-up, Eject is an ordinary button. */
    sbc_panel_frame(&p, &f, B(EJECT)); CHECK(p.step == SBC_RUNNING);

    /* The game's start-up, pressed in order. Wrong buttons do not advance it. */
    sbc_panel_init(&p, 1);
    for (i = 0; i < 48; i++) { run(&p, &f, 1); CHECK(LV(COCKPIT_HATCH) == pulse2[i % 16]); }
    sbc_panel_frame(&p, &f, B(IGNITION) | B(START)); CHECK(p.step == 0);
    run(&p, &f, 1);
    sbc_panel_frame(&p, &f, B(COCKPIT_HATCH)); CHECK(p.step == 1);
    run(&p, &f, 40);
    CHECK(p.step == 2 && LV(COCKPIT_HATCH) == 0);
    sbc_panel_frame(&p, &f, B(IGNITION));
    for (n = 0; p.step != 4 && n < 100; n++) run(&p, &f, 1);
    CHECK(n == 30);
    run(&p, &f, 6);
    CHECK(LV(COMM1) == 15 && LV(COMM2) > 0 && LV(COMM3) == 0); /* the sweep starts at Comm 1 */
    for (n = 6; p.step == 4 && n < 500; n++) run(&p, &f, 1);
    CHECK(n == 100);                                           /* as long as the game's */
    run(&p, &f, 8); CHECK(p.step == 5 && lit(&p) == 30);        /* everything on */
    run(&p, &f, 30);
    CHECK(p.step == 6 && LV(COMM1) == 0 && LV(EJECT) == 0);
    sbc_panel_frame(&p, &f, B(START)); sbc_panel_frame(&p, &f, 0);
    CHECK(p.step == SBC_RUNNING && LV(EJECT) == 15 && LV(COMM5) == 15); /* the engine catches */
    for (i = 0; i < 40; i++) sbc_panel_frame(&p, &f, 0);
    CHECK(LV(EJECT) == 0 && LV(START) == 0 && p.jolt == 0);
    sbc_panel_frame(&p, &f, B(FSS)); sbc_panel_frame(&p, &f, 0); sbc_panel_frame(&p, &f, B(EJECT));
    CHECK(p.step == 0 && p.on == 0);

    /* 250 reports are 30 frames, and a 4 ms tap is not lost. */
    sbc_parse(REST, 26, &s); sbc_panel_init(&p, 0);
    s.buttons = B(COMM3); sbc_panel_feed(&p, &f, &s); s.buttons = 0;
    for (i = 0; i < 8; i++) sbc_panel_feed(&p, &f, &s);
    CHECK(LV(COMM3) == 4);
    sbc_panel_init(&p, 0);
    for (i = 0; i < 250; i++) sbc_panel_feed(&p, &f, &s);
    CHECK(p.ticks == 30);
}

static void test_profile(void)
{
    SBC_PANEL p; SBC_PROFILE f, g; SBC_SETTINGS c; SBC_STATE s; uint8_t o[22], b[SBC_HID_PROFILE_LEN], fl; int i, k, n;

    /* Behaviours. */
    sbc_profile_defaults(&f); sbc_settings_defaults(&c); sbc_parse(REST, 26, &s);
    f.light[SBC_BTN_F1 - 3].does = SBC_DO_STEADY; f.light[SBC_BTN_F2 - 3].does = SBC_DO_DARK;
    f.light[SBC_BTN_F3 - 3].does = SBC_DO_PULSE;  f.light[SBC_BTN_F1 - 3].bright = 5;
    sbc_panel_init(&p, 0); run(&p, &f, 24);
    CHECK(LV(F1) == 15 && LV(F2) == 0 && LV(F3) == 15);
    sbc_panel_frame(&p, &f, B(F2)); CHECK(LV(F2) == 0);
    sbc_out_auto(o, &s, &p, &f, &c); CHECK((o[(SBC_BTN_F1 + 1) / 2] >> 4 | (o[(SBC_BTN_F1 + 1) / 2] & 15)) >= 5 && (SBC_BTN_F1 + 1) % 2 && o[(SBC_BTN_F1 + 1) / 2] >> 4 == 5);

    /* Slow fades use the fractional levels. */
    sbc_profile_defaults(&f); f.release = 4; sbc_panel_init(&p, 0);
    for (i = 0; i < 4; i++) sbc_panel_frame(&p, &f, B(COMM1));
    run(&p, &f, 59); CHECK(p.lamp[SBC_BTN_COMM1 - 3].level == 4); run(&p, &f, 1); CHECK(p.lamp[SBC_BTN_COMM1 - 3].level == 0);

    /* A step can move on by itself, and every kind of step ends. */
    f.step_count = 0;
    f.step[f.step_count++] = (SBC_STEP){ SBC_STEP_PRESS, SBC_BTN_START, 2 };
    for (i = 0; i < SBC_SWEEP_COUNT; i++) f.step[f.step_count++] = (SBC_STEP){ SBC_STEP_SWEEP, (uint8_t)i, 1 };
    f.step[f.step_count++] = (SBC_STEP){ SBC_STEP_WAVE, 0, 20 };
    f.step[f.step_count++] = (SBC_STEP){ SBC_STEP_GLOW, 0, 0 };
    f.step[f.step_count++] = (SBC_STEP){ SBC_STEP_PAUSE, 0, 0 };
    f.step[f.step_count++] = (SBC_STEP){ SBC_STEP_FLASH, 0, 60 };
    CHECK(sbc_profile_valid(&f));
    sbc_panel_init(&p, 1);
    run(&p, &f, 60); CHECK(p.step == 0); run(&p, &f, 1); CHECK(p.step == 1);
    for (n = 0, k = 0; p.step != SBC_RUNNING && n < 1000; n++) { run(&p, &f, 1); if (p.step == 4) k |= lit(&p) > 0; }
    CHECK(p.step == SBC_RUNNING && k);
    for (n = 0; p.jolt && n < 1000; n++) run(&p, &f, 1);
    CHECK(n > 5 && n < 15); /* 60 was asked for, but it never lasts longer than in the game */
    /* In every sweep each button gets its turn. */
    for (i = 0; i < SBC_SWEEP_COUNT; i++) {
        uint32_t had = 0;
        f.step_count = 1; f.step[0] = (SBC_STEP){ SBC_STEP_SWEEP, (uint8_t)i, 4 };
        sbc_panel_init(&p, 1);
        while (p.step == 0) { run(&p, &f, 1); for (k = 0; k < 30; k++) if (p.lamp[k].level == SBC_FULL) had |= 1u << k; }
        CHECK(had == 0x3FFFFFFF);
    }
    /* Shrinking the profile mid-sequence, or an empty one, is harmless. */
    sbc_profile_defaults(&f); sbc_panel_init(&p, 1); p.step = 6; f.step_count = 2; run(&p, &f, 1); CHECK(p.step == SBC_RUNNING);
    f.step_count = 0; sbc_panel_init(&p, 1); run(&p, &f, 5); CHECK(p.step == SBC_RUNNING);
    sbc_panel_frame(&p, &f, B(EJECT)); CHECK(p.step == SBC_RUNNING);
    f.restart = 0; sbc_profile_defaults(&f); f.restart = 0; sbc_panel_init(&p, 1); p.step = SBC_RUNNING;
    sbc_panel_frame(&p, &f, B(EJECT)); CHECK(p.step == SBC_RUNNING);
    /* Restarting with a button the first step waits for must not skip it. */
    f.restart = SBC_BTN_COCKPIT_HATCH + 1; run(&p, &f, 1); sbc_panel_frame(&p, &f, B(COCKPIT_HATCH)); CHECK(p.step == 0);

    /* Idle: only after the full time, ended by any touch, not by axis noise. */
    sbc_profile_defaults(&f); f.idle_minutes = 1; f.idle_effect = SBC_IDLE_DARK; c.idle = 6;
    sbc_panel_init(&p, 0);
    for (i = 0; i < 250 * 59; i++) { s.axis[0] ^= 0x40; sbc_panel_feed(&p, &f, &s); }
    sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0x66);
    for (i = 0; i < 250 * 2; i++) sbc_panel_feed(&p, &f, &s);
    sbc_out_auto(o, &s, &p, &f, &c); for (i = 2, n = 0; i < 22; i++) n += o[i]; CHECK(n == 0);
    f.idle_effect = SBC_IDLE_WAVE;
    for (i = 0, k = 0; i < 300; i++) { sbc_panel_feed(&p, &f, &s); sbc_out_auto(o, &s, &p, &f, &c); k |= (o[2] & 15) == 15; CHECK(!(o[17] & 15)); }
    f.idle_effect = SBC_IDLE_BREATHE;
    for (i = 0; i < 2000; i++) { sbc_panel_feed(&p, &f, &s); sbc_out_auto(o, &s, &p, &f, &c); k |= (o[2] == 0xFF) << 1; }
    CHECK(k == 3);
    s.axis[3] += 0x1000; for (i = 0; i < 9; i++) sbc_panel_feed(&p, &f, &s);
    sbc_out_auto(o, &s, &p, &f, &c); CHECK(o[2] == 0x66);

    /* Report round trip and rejection. */
    sbc_profile_defaults(&f); f.idle_minutes = 9; f.light[29].does = SBC_DO_DARK; f.light[0].bright = 3; memset(&g, 0xAA, sizeof g); g.show = f.show;
    sbc_profile_encode(b, &f, 3);
    CHECK(sbc_profile_decode(b, sizeof b, &g, &fl) && fl == 3);
    { uint8_t again[SBC_HID_PROFILE_LEN]; sbc_profile_encode(again, &g, 3); CHECK(!memcmp(b, again, sizeof b) && g.idle_minutes == 9 && g.light[29].does == SBC_DO_DARK && g.light[0].bright == 3); }
    CHECK(!sbc_profile_decode(b, sizeof b - 1, &g, &fl));
    { static const struct { int at; uint8_t v; } bad[] = { {2,0},{2,241},{3,0},{4,0},{5,40},{7,9},{8,13},{9,6},{10,0},{10,33},{22,3},{23,0},{23,31},{32,1},{45,9},{46,16},{47,17},{48,241},{51,74} };
      for (i = 0; i < (int)(sizeof bad / sizeof *bad); i++) { uint8_t keep = b[bad[i].at]; b[bad[i].at] = bad[i].v; n = sbc_profile_decode(b, sizeof b, &g, &fl); if (n) printf("accepted bad byte %d\n", bad[i].at); CHECK(!n); b[bad[i].at] = keep; } }
}

#define LEVEL(x) (p.lamp[SBC_BTN_##x + 1 - SBC_LAMP_FIRST].level / 16)

static void test_links(void)
{
    SBC_PANEL p; SBC_PROFILE f; SBC_SETTINGS c; SBC_STATE s; uint8_t o[22], old[SBC_PROFILE_V03_LEN], fl; int i, n;
    const uint64_t filter = 1ULL << SBC_BTN_FILTER;
    sbc_settings_defaults(&c); sbc_parse(REST, 26, &s);

    /* A switch shows on a Comm lamp for as long as it is on; the lamp's own button still works. */
    sbc_profile_defaults(&f); f.light[SBC_BTN_COMM1 - 3].follows = SBC_BTN_FILTER + 1; CHECK(sbc_profile_valid(&f));
    sbc_panel_init(&p, 0);
    for (i = 0; i < 50; i++) sbc_panel_frame(&p, &f, filter);
    CHECK(LEVEL(COMM1) == 15 && LEVEL(COMM2) == 0);
    run(&p, &f, 20); CHECK(LEVEL(COMM1) == 0);
    for (i = 0; i < 5; i++) sbc_panel_frame(&p, &f, B(COMM1));
    CHECK(LEVEL(COMM1) == 15);
    /* Also while the start-up is waiting for a button, and for gears and the tuner. */
    f.light[SBC_BTN_COMM2 - 3].follows = SBC_CTL_GEAR_R + 1; f.light[SBC_BTN_COMM3 - 3].follows = SBC_CTL_TUNER_0 + 7 + 1;
    s.gear = SBC_GEAR_R; s.tuner = 7; sbc_panel_init(&p, 1);
    for (i = 0; i < 20; i++) sbc_panel_frame(&p, &f, filter | sbc_controls(&s));
    CHECK(p.step == 0 && LEVEL(COMM1) == 15 && LEVEL(COMM2) == 15 && LEVEL(COMM3) == 15 && LEVEL(COMM4) == 0);
    /* Toggles work there too: this was the bug in 0.3. */
    sbc_panel_frame(&p, &f, B(FSS)); run(&p, &f, 30); CHECK(p.step == 0 && LEVEL(FSS) == 15);
    /* ... but a switch left on does not spoil the sweep. */
    f.step_count = 1; f.step[0] = (SBC_STEP){ SBC_STEP_SWEEP, SBC_SWEEP_GAME, 4 }; sbc_panel_init(&p, 1);
    for (i = 0; i < 60; i++) sbc_panel_frame(&p, &f, filter);
    CHECK(p.step == 0 && LEVEL(COMM1) == 0);

    /* Which way the aiming lever points: nine places, and the dead zone is the middle. */
    { SBC_AXIS_CAL cal[SBC_AXIS_COUNT]; static const struct { int x, y, at; } to[] = { { 0, 0, 4 }, { 0x5FF, -0x5FF, 4 }, { -0x7000, -0x7000, 0 }, { 0, -0x7000, 1 }, { 0x7000, -0x7000, 2 },
          { -0x7000, 0, 3 }, { 0x7000, 0, 5 }, { -0x7000, 0x7000, 6 }, { 0, 0x7000, 7 }, { 0x7000, 0x7000, 8 }, { 0x7000, 0x1800, 5 }, { -0x1800, 0x7000, 7 }, { 0x7000, 0x4800, 8 }, { 0xE00, 0, 5 } };
      static const int grid[9] = { SBC_BTN_F1, SBC_BTN_TANK_DETACH, SBC_BTN_FSS, SBC_BTN_F2, SBC_BTN_OVERRIDE, SBC_BTN_MANIPULATOR, SBC_BTN_F3, SBC_BTN_NIGHT_SCOPE, SBC_BTN_LINE_COLOR };
      int k, m;
      sbc_cal_defaults(cal); sbc_profile_defaults(&f); sbc_parse(REST, 26, &s); CHECK(s.aim == 0);
      for (k = 0; k < 9; k++) f.light[grid[k] - 3].follows = (uint8_t)(SBC_CTL_AIM + k + 1);
      CHECK(sbc_profile_valid(&f)); f.light[0].follows = SBC_CTL_AIM + SBC_AIM_COUNT + 1; CHECK(!sbc_profile_valid(&f)); f.light[0].follows = 0;
      sbc_panel_init(&p, 0);
      for (m = 0; m < 3; m++) /* round and round: Override and the like must not toggle */
      for (k = 0; k < (int)(sizeof to / sizeof *to); k++) {
          s.axis[SBC_AXIS_AIM_X] = (uint16_t)(0x8000 + to[k].x); s.axis[SBC_AXIS_AIM_Y] = (uint16_t)(0x8000 + to[k].y);
          sbc_aim(&s, cal, 5, 0); CHECK(s.aim == to[k].at + 1 && (s.lean > 0) == (to[k].at != SBC_AIM_REST));
          for (i = 0; i < 1100; i++) sbc_panel_feed(&p, &f, &s); /* long enough for the one in the middle to go out */
          for (i = 0; i < 9; i++) CHECK((p.lamp[grid[i] + 1 - SBC_LAMP_FIRST].level > 0) == (i == to[k].at && i != SBC_AIM_REST));
          CHECK(!p.on);
      }
      /* The buttons themselves work as before, and an unknown direction lights nothing. */
      s.buttons = B(OVERRIDE); for (i = 0; i < 20; i++) sbc_panel_feed(&p, &f, &s); s.buttons = 0; CHECK(p.on == B(OVERRIDE)); p.on = 0;
      s.aim = 0; for (i = 0; i < 300; i++) sbc_panel_feed(&p, &f, &s); for (i = 0; i < 9; i++) CHECK(p.lamp[grid[i] + 1 - SBC_LAMP_FIRST].level == 0);
      /* It shows while the start-up waits for a button, and keeps out of a sweep. */
      s.aim = 1; s.lean = 0xFFFF; sbc_panel_init(&p, 1); for (i = 0; i < 200; i++) sbc_panel_feed(&p, &f, &s); CHECK(p.step == 0 && LEVEL(F1) == 15);
      f.step_count = 1; f.step[0] = (SBC_STEP){ SBC_STEP_SWEEP, SBC_SWEEP_GAME, 30 }; sbc_panel_init(&p, 1); for (i = 0; i < 100; i++) sbc_panel_feed(&p, &f, &s); CHECK(p.step == 0 && LEVEL(F1) == 0);

      /* The further it leans the brighter, from 2, never going back, all the way to 15. */
      { SBC_SETTINGS set; int last = 0, want, seen = 0, top, bends[] = { 50, 0, -100, 100 }, b;
        #define OUT(btn) ((o[((btn) + 1) / 2 + 0] >> (4 * (((btn) + 1) % 2))) & 15)
        sbc_profile_defaults(&f); sbc_settings_defaults(&set); for (k = 0; k < 9; k++) f.light[grid[k] - 3].follows = (uint8_t)(SBC_CTL_AIM + k + 1);
        CHECK(f.aim.start == 2 && f.aim.bend == 50 && f.aim.rest == 3 && f.aim.dead == 15 && set.aim.dead == 15 && set.aim.start == 2 && set.aim.rest == 3);
        for (b = 0; b < 4; b++) for (top = 15; top >= 3; top -= 6) {
          f.aim.bend = (int8_t)bends[b]; set.aim = f.aim; set.pressed = (uint8_t)top; sbc_panel_init(&p, 0); last = 0; seen = 0;
          for (k = 0x700; k <= 0x7F80; k += 0x40) {
              s.axis[SBC_AXIS_AIM_X] = (uint16_t)(0x8000 + k); s.axis[SBC_AXIS_AIM_Y] = 0x8000; sbc_aim(&s, cal, 5, 0);
              for (i = 0; i < 40; i++) sbc_panel_feed(&p, &f, &s);
              sbc_out_auto(o, &s, &p, &f, &set); want = OUT(SBC_BTN_MANIPULATOR);
              if (s.aim == 6) { CHECK(want >= 2 && want >= last && want <= top); if (!last) CHECK(want == 2 || bends[b] == -100); seen |= 1 << want; last = want; }
          }
          CHECK(last == top); if (top == 15 && b < 2) CHECK(seen == 0xFFFC); /* every level on the way */
        }
        /* Half way out it is still modest, unless the curve says otherwise. */
        s.axis[SBC_AXIS_AIM_X] = 0x8000 + 0x600 + 0x3D00; sbc_aim(&s, cal, 5, 0); set.pressed = 15;
        for (b = 0; b < 4; b++) { static const int lo[] = { 5, 8, 11, 3 }, hi[] = { 7, 9, 14, 4 }; f.aim.bend = (int8_t)bends[b]; sbc_panel_init(&p, 0); for (i = 0; i < 600; i++) sbc_panel_feed(&p, &f, &s); sbc_out_auto(o, &s, &p, &f, &set); want = OUT(SBC_BTN_MANIPULATOR); if (want < lo[b] || want > hi[b]) printf("bend %d gives %d\n", bends[b], want); CHECK(want >= lo[b] && want <= hi[b]); }
        /* Held still, its noise changes nothing. */
        f.aim.bend = 0; sbc_panel_init(&p, 0); for (k = 0; k < 40; k++) { int lvl = -1; for (i = 0; i < 700; i++) { s.axis[SBC_AXIS_AIM_X] = (uint16_t)(0x9000 + k * 0x111 + (i * 7 % 5 - 2) * 0x40); sbc_aim(&s, cal, 5, 0); sbc_panel_feed(&p, &f, &s); sbc_out_auto(o, &s, &p, &f, &set); if (i == 300) lvl = OUT(SBC_BTN_MANIPULATOR); if (i > 300 && OUT(SBC_BTN_MANIPULATOR) != lvl) { CHECK(!"steady"); break; } } }
        /* The middle comes on for three seconds, goes out, and does so again after the next move. */
        sbc_panel_init(&p, 0); for (top = 0; top < 2; top++) {
          s.axis[SBC_AXIS_AIM_X] = 0x8000; sbc_aim(&s, cal, 5, 0); for (i = 0; i < 250 * 2; i++) sbc_panel_feed(&p, &f, &s); CHECK(LEVEL(OVERRIDE) == 15);
          for (i = 0; i < 250 * 2; i++) sbc_panel_feed(&p, &f, &s); CHECK(LEVEL(OVERRIDE) == 0 && !p.on);
          s.axis[SBC_AXIS_AIM_X] = 0xC000; sbc_aim(&s, cal, 5, 0); for (i = 0; i < 100; i++) sbc_panel_feed(&p, &f, &s); CHECK(LEVEL(OVERRIDE) == 0 && LEVEL(MANIPULATOR) > 2); }
        s.axis[SBC_AXIS_AIM_X] = 0x8000; sbc_aim(&s, cal, 5, 0); f.aim.rest = SBC_AIM_STAYS; for (i = 0; i < 250 * 90; i++) sbc_panel_feed(&p, &f, &s); CHECK(LEVEL(OVERRIDE) == 15);
        /* A dead zone of its own, whatever games have, up to where there is no room left. */
        for (b = 0; b <= 50; b += 10) for (top = 0; top <= 0x2000; top += 0x2000) { int out = 0; cal[SBC_AXIS_AIM_X].deadzone = (uint16_t)top;
          for (k = 0; k < 0x7F00 && !out; k += 0x20) { s.axis[SBC_AXIS_AIM_X] = (uint16_t)(0x8000 - k); sbc_aim(&s, cal, b, SBC_AIM_REST + 1); if (s.aim != SBC_AIM_REST + 1) out = k * 100 / 32768; }
          if (out < b || out > b + 6) printf("dead zone %d begins at %d\n", b, out); CHECK(out >= b && out <= b + 6 && s.aim == 4); }
        { SBC_AXIS_CAL odd[SBC_AXIS_COUNT]; sbc_cal_defaults(odd); odd[0].center = 0xE000; s.axis[SBC_AXIS_AIM_X] = 0xFFC0; sbc_aim(&s, odd, 50, 0); CHECK(s.aim == 6 && s.lean == 0xFFFF); s.axis[SBC_AXIS_AIM_X] = 0xE000; sbc_aim(&s, odd, 50, 0); CHECK(s.aim == 5); }
        sbc_cal_defaults(cal);
        /* Standing right at its edge, with noise, it makes up its mind once. */
        for (k = 0; k < 0x1400; k += 0x20) { int was = SBC_AIM_REST + 1, turns = 0; for (i = 0; i < 60; i++) { s.axis[SBC_AXIS_AIM_X] = (uint16_t)(0x8000 + 0x1000 + k + (i * 7 % 5 - 2) * 0x40); sbc_aim(&s, cal, 15, was); turns += s.aim != was; was = s.aim; } CHECK(turns <= 1); }
        f.aim.rest = 0; s.axis[SBC_AXIS_AIM_X] = 0x8000; sbc_aim(&s, cal, 15, 0); for (i = 0; i < 300; i++) sbc_panel_feed(&p, &f, &s); CHECK(LEVEL(OVERRIDE) == 0); }
      sbc_parse(REST, 26, &s); }

    /* The new behaviours. */
    sbc_profile_defaults(&f); f.light[SBC_BTN_F1 - 3].does = SBC_DO_INVERT; f.light[SBC_BTN_F2 - 3].does = SBC_DO_TOGGLE_PULSE;
    f.light[SBC_BTN_F3 - 3].does = SBC_DO_PULSE_HELD; f.light[SBC_BTN_COMM1 - 3].does = f.light[SBC_BTN_COMM2 - 3].does = SBC_DO_BLINK;
    sbc_panel_init(&p, 0); run(&p, &f, 20); CHECK(LEVEL(F1) == 15 && LEVEL(F2) == 0 && LEVEL(F3) == 0);
    for (i = 0; i < 20; i++) sbc_panel_frame(&p, &f, B(F1)); CHECK(LEVEL(F1) == 0);
    sbc_panel_frame(&p, &f, B(F2)); for (i = 0, n = 0; i < 64; i++) { int w = LEVEL(F2); run(&p, &f, 1); n += (w < 8) != (LEVEL(F2) < 8); } CHECK(n >= 7 && n <= 9);
    for (i = 0, n = 0; i < 64; i++) { int w = LEVEL(F3); sbc_panel_frame(&p, &f, B(F3)); n += (w < 8) != (LEVEL(F3) < 8); } CHECK(n >= 7 && n <= 9);
    for (i = 0, n = 0; i < 60; i++) { int w = LEVEL(COMM1); run(&p, &f, 1); n += w != LEVEL(COMM1); CHECK(LEVEL(COMM1) == LEVEL(COMM2) && (LEVEL(COMM1) == 0 || LEVEL(COMM1) == 15)); } CHECK(n >= 7 && n <= 8);

    /* A lamp's own speeds and its own brightness when dark. */
    sbc_profile_defaults(&f); f.light[SBC_BTN_COMM1 - 3].release = 240; f.light[SBC_BTN_COMM1 - 3].dim = 4; c.idle = 0;
    sbc_panel_init(&p, 0); for (i = 0; i < 5; i++) sbc_panel_frame(&p, &f, B(COMM1) | B(COMM2));
    run(&p, &f, 1); CHECK(LEVEL(COMM1) == 0 && LEVEL(COMM2) == 14);
    sbc_out_auto(o, &s, &p, &f, &c); CHECK((o[(SBC_BTN_COMM1 + 1) / 2] >> (4 * ((SBC_BTN_COMM1 + 1) % 2)) & 15) == 4);

    /* Attract mode: the light show runs over all lamps until any button at all. */
    for (n = 0; n <= SBC_WAVE_ALARM; n++) {
        uint64_t seen = 0;
        f.step_count = 1; f.step[0] = (SBC_STEP){ SBC_STEP_WAVE, (uint8_t)n, 0 }; CHECK(sbc_profile_valid(&f));
        sbc_panel_init(&p, 1);
        for (i = 0; i < 3000; i++) { int k; run(&p, &f, 1); for (k = 0; k < SBC_PANEL_LAMPS; k++) if (p.lamp[k].level >= 225) seen |= 1ULL << k; }
        CHECK(p.step == 0 && seen == (1ULL << SBC_PANEL_LAMPS) - 1);
        sbc_panel_frame(&p, &f, 1ULL << SBC_CTL_TUNER_0); CHECK(p.step == 0);
        sbc_panel_frame(&p, &f, 1ULL << SBC_BTN_FIRE); CHECK(p.step == SBC_RUNNING);
    }
    /* The title screen show, exactly as the game computes its first frame. */
    f.step[0].arg = SBC_WAVE_ROLL; sbc_panel_init(&p, 1);
    { static const uint8_t lit[] = { 3, 11, 15, 14, 8, 0, 0, 0, 0, 0 }; /* int(15.99 * sin(.2 + .6 i)) */
      run(&p, &f, 1); for (i = 0; i < 10; i++) CHECK(p.lamp[i].level / 16 == lit[i]); }

    /* Idle lights on request, until touched. */
    sbc_profile_defaults(&f); f.idle_effect = SBC_IDLE_DARK; c.idle = 6; sbc_panel_init(&p, 0); s.buttons = 0;
    for (i = 0; i < 20; i++) sbc_panel_feed(&p, &f, &s);
    s.axis[0] += 0x07F0; for (i = 0; i < 20; i++) sbc_panel_feed(&p, &f, &s); /* came to rest just short of a touch */
    sbc_panel_init(&p, 0); sbc_panel_preview(&p, &s); for (i = 0; i < 20; i++) sbc_panel_feed(&p, &f, &s); CHECK(p.preview); /* right after a reset */
    sbc_panel_preview(&p, &s); for (i = 0; i < 300; i++) { s.axis[0] ^= 0x0200; sbc_panel_feed(&p, &f, &s); }
    sbc_out_auto(o, &s, &p, &f, &c); CHECK(p.preview && o[2] == 0);
    s.buttons = B(COMM1); for (i = 0; i < 9; i++) sbc_panel_feed(&p, &f, &s);
    sbc_out_auto(o, &s, &p, &f, &c); CHECK(!p.preview && o[2] == 0x66);

    /* What 0.3 saved is read, with the new fields at rest. */
    memset(old, 0, sizeof old); old[0] = 6; old[2] = 48; old[3] = 16; old[4] = 32; old[5] = 4; old[8] = 2;
    old[9] = SBC_STEP_SWEEP; old[11] = 4; old[12] = SBC_STEP_WAVE; for (i = 0; i < 30; i++) old[45 + i] = 0x1F;
    CHECK(sbc_profile_upgrade(old, sizeof old, &f) && f.attack == 48 && f.step_count == 2 && f.step[1].time == 1);
    CHECK(f.light[29].does == SBC_DO_TOGGLE && f.light[29].bright == 15 && f.light[29].dim == SBC_DIM_SHARED && !f.light[29].follows);
    CHECK(!sbc_profile_upgrade(old, 74, &f)); old[2] = 0; CHECK(!sbc_profile_upgrade(old, sizeof old, &f));
    (void)fl;
}

static int keyed(const SBC_REPORTS *r, int k) { return k >= 0xE0 ? r->keys[1] >> (k - 0xE0) & 1 : r->keys[2 + (k - 4) / 8] >> ((k - 4) % 8) & 1; }
static int keys_down(const SBC_REPORTS *r) { int i, n = 0; for (i = 8; i < 128; i++) n += r->keys[i / 8] >> (i % 8) & 1; return n; }
#define P16(o) (r.pad[o] | r.pad[(o) + 1] << 8)

static void test_map(void)
{
    SBC_STATE s; SBC_AXIS_CAL cal[SBC_AXIS_COUNT]; SBC_MAP m, m2; SBC_MAPPER w = {0}; SBC_REPORTS r; uint8_t b[SBC_HID_MAP_LEN], fl; int i, n;
    static const uint8_t dirs[4] = { SBC_PAD_UP, SBC_PAD_DOWN, SBC_PAD_LEFT, SBC_PAD_RIGHT };
    sbc_cal_defaults(cal); sbc_parse(REST, 26, &s); s.gear = 1; s.tuner = 3; s.buttons = 0;
    sbc_map_defaults(&m); CHECK(sbc_map_valid(&m) && map_devices(&m) == SBC_HAS_JOY);

    /* The gear lever and the tuner can be silenced; the rest keep their numbers. */
    for (i = SBC_CTL_GEAR_R; i < SBC_CTL_COUNT; i++) m.control[i].kind = SBC_SEND_NOTHING;
    s.buttons = B(COMM5); map_run(&w, &m, &s, cal, &r);
    for (i = 1, n = 0; i <= 64; i++) n += btn(r.joy, i);
    CHECK(n == 1 && btn(r.joy, SBC_BTN_COMM5 + 1));
    /* One button can act as another. */
    m.control[SBC_BTN_COMM5].code = SBC_BTN_FIRE + 1; map_run(&w, &m, &s, cal, &r); CHECK(btn(r.joy, 2) && !btn(r.joy, SBC_BTN_COMM5 + 1));

    /* Keys, modifiers, and two controls on one key. */
    sbc_map_defaults(&m); memset(&w, 0, sizeof w);
    m.control[SBC_BTN_FIRE] = (SBC_ACTION){ SBC_SEND_KEY, SBC_WHILE_ON, 0x2C };
    m.control[SBC_BTN_LOCK_ON] = (SBC_ACTION){ SBC_SEND_KEY, SBC_WHILE_ON, 0xE1 };
    m.control[SBC_BTN_COMM1] = (SBC_ACTION){ SBC_SEND_KEY, SBC_WHILE_ON, SBC_KEY_LAST };
    CHECK(sbc_map_valid(&m) && map_devices(&m) == (SBC_HAS_JOY | SBC_HAS_KEY));
    s.buttons = 0; map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0);
    s.buttons = 1ULL << SBC_BTN_FIRE | 1ULL << SBC_BTN_LOCK_ON | B(COMM1); map_run(&w, &m, &s, cal, &r);
    CHECK(keys_down(&r) == 3 && keyed(&r, 0x2C) && keyed(&r, 0xE1) && keyed(&r, SBC_KEY_LAST) && !btn(r.joy, 2));

    /* Taps: a gear lever that stays put must not hold a key down. */
    memset(&w, 0, sizeof w); s.buttons = 0; s.gear = 1;
    for (i = 0; i < 7; i++) m.control[SBC_CTL_GEAR_R + i] = (SBC_ACTION){ SBC_SEND_KEY, SBC_TAP_ON, (uint8_t)(0x1E + i) };
    map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0);       /* not on connecting */
    s.gear = 2; for (i = 0, n = 0; i < 100; i++) { map_run(&w, &m, &s, cal, &r); n += keyed(&r, 0x1E + 3); CHECK(keys_down(&r) <= 1); }
    CHECK(n == SBC_TAP_REPORTS);
    s.gear = 0; for (i = 0; i < 100; i++) { map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0); }
    m.control[SBC_BTN_FILTER] = (SBC_ACTION){ SBC_SEND_KEY, SBC_TAP_BOTH, 0x0F };
    s.buttons = 1ULL << SBC_BTN_FILTER; for (i = 0, n = 0; i < 100; i++) { map_run(&w, &m, &s, cal, &r); n += keyed(&r, 0x0F); }
    s.buttons = 0; for (i = 0; i < 100; i++) { map_run(&w, &m, &s, cal, &r); n += keyed(&r, 0x0F); }
    CHECK(n == 2 * SBC_TAP_REPORTS);

    /* Axes as keys, with slack at the edge. */
    sbc_map_defaults(&m); memset(&w, 0, sizeof w);
    m.axis[SBC_AXIS_ROTATION] = (SBC_AXIS_ACTION){ SBC_SEND_KEY, 0x04, 0x07, 50 };
    m.axis[SBC_AXIS_PEDAL_RIGHT] = (SBC_AXIS_ACTION){ SBC_SEND_KEY, 0, 0x1A, 50 };
    s.axis[SBC_AXIS_ROTATION] = 0; s.axis[SBC_AXIS_PEDAL_RIGHT] = 0xFFC0; map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 2 && keyed(&r, 0x04) && keyed(&r, 0x1A));
    s.axis[SBC_AXIS_ROTATION] = 0xFFC0; s.axis[SBC_AXIS_PEDAL_RIGHT] = 0; map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 1 && keyed(&r, 0x07));
    CHECK(ax(r.joy, 2) == 0x8000);
    s.axis[SBC_AXIS_ROTATION] = 0x8000; map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0);

    /* Gamepad. */
    sbc_map_defaults(&m); memset(&w, 0, sizeof w); m.flags = SBC_MAP_NO_JOYSTICK;
    m.axis[SBC_AXIS_AIM_X] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_RX, 0, 0 }; m.axis[SBC_AXIS_AIM_Y] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_RY, 1, 0 };
    m.axis[SBC_AXIS_PEDAL_RIGHT] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_AXIS_RT, 0, 0 }; m.axis[SBC_AXIS_PEDAL_LEFT] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_AXIS_LT, 1, 0 };
    for (i = 0; i < SBC_PAD_COUNT; i++) m.control[i] = (SBC_ACTION){ SBC_SEND_PAD, 0, (uint8_t)i };
    CHECK(sbc_map_valid(&m) && map_devices(&m) == SBC_HAS_PAD);
    s.axis[SBC_AXIS_AIM_X] = 0; s.axis[SBC_AXIS_AIM_Y] = 0; s.axis[SBC_AXIS_PEDAL_RIGHT] = 0xFFC0; s.axis[SBC_AXIS_PEDAL_LEFT] = 0;
    map_run(&w, &m, &s, cal, &r);
    CHECK(P16(1) == 0x8000 && P16(3) == 0x8000 && P16(5) == 0 && P16(7) == 0xFFFF && P16(9) == 1023 && P16(11) == 1023 && r.pad[13] == 0);
    s.axis[SBC_AXIS_PEDAL_RIGHT] = 0; s.axis[SBC_AXIS_PEDAL_LEFT] = 0xFFC0; map_run(&w, &m, &s, cal, &r); CHECK(P16(9) == 0 && P16(11) == 0);
    for (i = 0; i <= SBC_PAD_GUIDE; i++) { s.buttons = 1ULL << i; map_run(&w, &m, &s, cal, &r); CHECK((r.pad[14] | r.pad[15] << 8) == 1 << i); }
    s.buttons = 1ULL << SBC_PAD_LT; map_run(&w, &m, &s, cal, &r); CHECK(P16(9) == 1023);
    { static const uint8_t want[4][4] = { {1,0,8,2}, {0,5,6,4}, {8,6,7,0}, {2,4,0,3} }; int k;
      for (i = 0; i < 4; i++) for (k = 0; k < 4; k++) { s.buttons = 1ULL << dirs[i] | 1ULL << dirs[k]; map_run(&w, &m, &s, cal, &r); CHECK(r.pad[13] == want[i][k]); } }

    /* Report round trip, and every broken entry refused. */
    sbc_map_encode(b, &m, 1); memset(&m2, 0xAA, sizeof m2); CHECK(sbc_map_decode(b, sizeof b, &m2, &fl) && fl == 1 && !memcmp(&m, &m2, sizeof m));
    CHECK(!sbc_map_decode(b, sizeof b - 1, &m2, &fl));
    { static const struct { int at; uint8_t v; } bad[] = { {0,7},{2,2},{3,0x06},{3,0x33},{4,17},{126,63},{126,0},{127,4},{128,6},{129,2} };
      for (i = 0; i < (int)(sizeof bad / sizeof *bad); i++) { uint8_t keep = b[bad[i].at]; b[bad[i].at] = bad[i].v; n = sbc_map_decode(b, sizeof b, &m2, &fl); if (n) printf("accepted bad map byte %d\n", bad[i].at); CHECK(!n); b[bad[i].at] = keep; } }
    sbc_map_defaults(&m); m.control[0] = (SBC_ACTION){ SBC_SEND_KEY, 0, 0x74 }; CHECK(!sbc_map_valid(&m));
    m.control[0].code = 0; CHECK(!sbc_map_valid(&m)); m.control[0].code = 0xE8; CHECK(!sbc_map_valid(&m));
}

static void test_curves(void)
{
    SBC_CURVE c[SBC_AXIS_COUNT], d[SBC_AXIS_COUNT], k; uint8_t b[SBC_HID_CURVES_LEN], f; int axis, bend; uint32_t v;
    sbc_curve_defaults(c);
    for (v = 0; v < 65536; v += 97) CHECK(sbc_curve_apply((uint16_t)v, 0, &c[0]) == v);
    for (axis = 0; axis < SBC_AXIS_COUNT; axis += 7) for (bend = -100; bend <= 100; bend += 25) {
        uint16_t prev = 0; int ok = 1;
        k.curve = (int8_t)bend; k.start = 0; k.end = 100;
        for (v = 0; v < 65536; v++) { uint16_t o = sbc_curve_apply((uint16_t)v, axis, &k); ok &= o >= prev; prev = o; }
        CHECK(ok && prev == 65535 && sbc_curve_apply(0, axis, &k) == 0);
        if (axis < SBC_AXIS_PEDAL_LEFT) CHECK(sbc_curve_apply(0x8000, axis, &k) == 0x8000);
        if (bend > 0) CHECK(sbc_curve_apply(0xA000, axis, &k) < 0xA000);
        if (bend < 0) CHECK(sbc_curve_apply(0xA000, axis, &k) > 0xA000);
    }
    k.curve = 0; k.start = 20; k.end = 80;
    CHECK(sbc_curve_apply(0x8000, 0, &k) == 0x8000 && sbc_curve_apply(0x8001, 0, &k) > 0x8000 + 6500 && sbc_curve_apply(0x7FFF, 0, &k) < 0x8000 - 6500);
    CHECK(sbc_curve_apply(0xFFFF, 0, &k) == 0x8000 + 0x7FFF * 80 / 100 && sbc_curve_apply(0, 0, &k) == 0x8000 - 0x8000 * 80 / 100);
    c[2].curve = -30; c[7].start = 10; sbc_curves_encode(b, c, 1); CHECK(sbc_curves_decode(b, sizeof b, d, &f) && f == 1 && !memcmp(c, d, sizeof c));
    b[2] = 101; CHECK(!sbc_curves_decode(b, sizeof b, d, &f)); b[2] = 0; b[3] = 51; CHECK(!sbc_curves_decode(b, sizeof b, d, &f)); b[3] = 0; b[4] = 49; CHECK(!sbc_curves_decode(b, sizeof b, d, &f));
}

static SBC_CONTROLS C; static SBC_MAPPER W; static SBC_STATE S; static SBC_REPORTS R; static SBC_AXIS_CAL CAL[SBC_AXIS_COUNT];
static void fresh(void)
{
    sbc_controls_defaults(&C); memset(&W, 0, sizeof W); sbc_cal_defaults(CAL); sbc_parse(REST, 26, &S); S.gear = 1; S.tuner = 3;
    for (int i = 0; i < 5; i++) S.axis[i] = 0x8000;
    for (int i = 5; i < 8; i++) S.axis[i] = 0;
}
static void go(void) { sbc_map_run(&W, &C, &S, CAL, &R); }
#define ACT(k, c) ((SBC_ACTION){ k, SBC_WHILE_ON, c })

static void test_layer(void)
{
    uint8_t b[SBC_HID_LAYER_LEN], f; SBC_LAYER l; int i, way;
    fresh(); CHECK(sbc_layer_valid(&C.layer) && sbc_macros_valid(&C.macros));
    for (way = 0; way < 2; way++) {
        fresh();
        C.layer.shift = SBC_BTN_LOCK_ON + 1; C.layer.shift_way = (uint8_t)way;
        C.map.control[SBC_BTN_FIRE] = ACT(SBC_SEND_KEY, 0x04); C.layer.control[SBC_BTN_FIRE] = ACT(SBC_SEND_KEY, 0x05);
        C.layer.axis[SBC_AXIS_ROTATION] = (SBC_AXIS_ACTION){ SBC_SEND_KEY, 0x06, 0x07, 50 };
        CHECK(sbc_layer_valid(&C.layer) && sbc_map_devices(&C) == (SBC_HAS_JOY | SBC_HAS_KEY));
        S.axis[SBC_AXIS_ROTATION] = 0xFFFF;
        S.buttons = B(FIRE); go(); CHECK(keyed(&R, 0x04) && keys_down(&R) == 1 && !W.modes == 0);
        /* Held through the change it stays what it was. */
        S.buttons = B(FIRE) | B(LOCK_ON); go(); CHECK(keyed(&R, 0x04) && keyed(&R, 0x07) && !keyed(&R, 0x05) && !btn(R.joy, SBC_BTN_LOCK_ON + 1) && ax(R.joy, 2) == 0x8000);
        if (way) S.buttons = 0; else S.buttons = B(LOCK_ON);
        go(); CHECK(!keyed(&R, 0x04) && W.modes & SBC_MODE_SHIFTED);
        S.buttons |= B(FIRE) | B(COMM1); go(); CHECK(keyed(&R, 0x05) && !keyed(&R, 0x04) && btn(R.joy, SBC_BTN_COMM1 + 1)); /* the rest as usual */
        /* Shift let go first. */
        if (way) { S.buttons |= B(LOCK_ON); go(); }
        S.buttons = B(FIRE); go(); CHECK(keyed(&R, 0x05) && !keyed(&R, 0x04) && !(W.modes & SBC_MODE_SHIFTED));
        S.buttons = 0; go(); S.buttons = B(FIRE); go(); CHECK(keyed(&R, 0x04) && !keyed(&R, 0x05));
    }
    /* A lamp can show it. */
    S.modes = 1; CHECK(sbc_controls(&S) >> SBC_CTL_SHIFTED & 1); S.modes = 2; CHECK(sbc_controls(&S) >> SBC_CTL_MOUSE & 1 && !(sbc_controls(&S) >> SBC_CTL_SHIFTED & 1)); S.modes = 0;
    /* Without a shift control the second set does not count. */
    C.layer.shift = 0; C.map.control[SBC_BTN_FIRE] = ACT(SBC_SEND_JOY, 2); CHECK(sbc_map_devices(&C) == SBC_HAS_JOY);
    C.layer.mouse = 39; C.layer.dial[1][1] = (SBC_DIAL){ SBC_DIAL_MOVES, ACT(SBC_SEND_KEY, 4), ACT(SBC_SEND_MACRO, 3) };
    sbc_layer_encode(b, &C.layer, 1); memset(&l, 0xAA, sizeof l); CHECK(sbc_layer_decode(b, sizeof b, &l, &f) && f == 1 && !memcmp(&l, &C.layer, sizeof l));
    { static const struct { int at; uint8_t v; } bad[] = { {2,63},{3,2},{4,63},{5,2},{6,2},{16,3},{7,6},{26,7},{26,0x35},{150,5} };
      for (i = 0; i < (int)(sizeof bad / sizeof *bad); i++) { uint8_t keep = b[bad[i].at]; b[bad[i].at] = bad[i].v; if (sbc_layer_decode(b, sizeof b, &l, &f)) { printf("accepted bad layer byte %d\n", bad[i].at); CHECK(0); } else CHECK(1); b[bad[i].at] = keep; } }
}

static void test_dials(void)
{
    int i, up, down, was = 0;
    fresh();
    C.layer.dial[0][SBC_DIAL_TUNER] = (SBC_DIAL){ SBC_DIAL_MOVES, ACT(SBC_SEND_KEY, 0x04), ACT(SBC_SEND_KEY, 0x05) };
    C.layer.dial[0][SBC_DIAL_GEAR] = (SBC_DIAL){ SBC_DIAL_MOVES, ACT(SBC_SEND_JOY, 1), ACT(SBC_SEND_JOY, 2) };
    go(); for (i = 0; i < 50; i++) { go(); CHECK(!keys_down(&R) && !btn(R.joy, 1) && !btn(R.joy, 50)); } /* nothing at the start, nor for the place */
    S.tuner = 5; for (i = up = down = was = 0; i < 200; i++) { go(); up += keyed(&R, 0x04) && !was; was = keyed(&R, 0x04); down += keyed(&R, 0x05); } CHECK(up == 2 && !down);
    S.tuner = 15; for (i = up = down = was = 0; i < 400; i++) { go(); down += keyed(&R, 0x05) && !was; was = keyed(&R, 0x05); up += keyed(&R, 0x04); } CHECK(down == 6 && !up); /* the short way round */
    S.tuner = 1; for (i = up = was = 0; i < 200; i++) { go(); up += keyed(&R, 0x04) && !was; was = keyed(&R, 0x04); } CHECK(up == 2);
    /* Gears: from 1 to 2 by way of nothing is one step; N to R one down. */
    S.gear = 0; go(); S.gear = 2; for (i = up = down = was = 0; i < 200; i++) { go(); up += btn(R.joy, 1) && !was; was = btn(R.joy, 1); down += btn(R.joy, 2); } CHECK(up == 1 && !down);
    S.gear = SBC_GEAR_N; for (i = up = down = was = 0; i < 200; i++) { go(); down += btn(R.joy, 2) && !was; was = btn(R.joy, 2); up += btn(R.joy, 1); } CHECK(down == 2 && !up);
    S.gear = SBC_GEAR_R; for (i = down = was = 0; i < 200; i++) { go(); down += btn(R.joy, 2) && !was; was = btn(R.joy, 2); } CHECK(down == 1);
}

static void test_macros(void)
{
    uint8_t b[SBC_HID_MACROS_LEN], f; SBC_MACROS m; int i, n, was, first, last;
    fresh();
    /* 0: Ctrl+C. 1: A, A, repeating. 2: keeps Shift and F down. */
    C.macros.macro[0].steps = 2; C.macros.macro[1].steps = 2; C.macros.macro[1].end = SBC_MACRO_REPEAT; C.macros.macro[2].steps = 2; C.macros.macro[2].end = SBC_MACRO_HOLD;
    C.macros.step[0] = (SBC_MACRO_STEP){ SBC_SEND_KEY, 1, 0xE0, 2 }; C.macros.step[1] = (SBC_MACRO_STEP){ SBC_SEND_KEY, 0, 0x06, 4 };
    C.macros.step[2] = C.macros.step[3] = (SBC_MACRO_STEP){ SBC_SEND_KEY, 0, 0x04, 4 };
    C.macros.step[4] = (SBC_MACRO_STEP){ SBC_SEND_KEY, 1, 0xE1, 2 }; C.macros.step[5] = (SBC_MACRO_STEP){ SBC_SEND_KEY, 1, 0x09, 2 };
    for (i = 0; i < 3; i++) C.map.control[SBC_BTN_F1 + i] = ACT(SBC_SEND_MACRO, (uint8_t)i);
    CHECK(sbc_macros_valid(&C.macros) && sbc_map_valid(&C.map) && sbc_map_devices(&C) == (SBC_HAS_JOY | SBC_HAS_KEY));
    go(); S.buttons = B(F1);
    for (i = n = 0, first = last = -1; i < 300; i++) {
        go(); if (i == 2) S.buttons = 0; /* let go of early: it still finishes */
        if (keyed(&R, 0x06)) { CHECK(keyed(&R, 0xE0)); n++; if (first < 0) first = i; last = i; }
        if (i > 40) CHECK(!keys_down(&R));
    }
    CHECK(n == 10 && first == 5 && last == 14);
    S.buttons = B(F1); for (i = n = was = 0; i < 500; i++) { go(); n += keyed(&R, 0x06) && !was; was = keyed(&R, 0x06); } CHECK(n == 1); /* once, however long it is held */
    S.buttons = 0; go(); S.buttons = B(F1); for (i = n = was = 0; i < 100; i++) { go(); n += keyed(&R, 0x06) && !was; was = keyed(&R, 0x06); } CHECK(n == 1);
    S.buttons = B(F2); for (i = n = was = 0; i < 150; i++) { go(); n += keyed(&R, 0x04) && !was; was = keyed(&R, 0x04); } CHECK(n == 10); /* two presses each time, 15 reports apart */
    S.buttons = 0; for (i = 0; i < 40; i++) go(); CHECK(!keys_down(&R));
    S.buttons = B(F3); for (i = 0; i < 300; i++) go(); CHECK(keyed(&R, 0xE1) && keyed(&R, 0x09) && keys_down(&R) == 2);
    S.buttons = 0; go(); go(); CHECK(!keys_down(&R));
    sbc_macros_encode(b, &C.macros, 1); memset(&m, 0xAA, sizeof m); CHECK(sbc_macros_decode(b, sizeof b, &m, &f) && !memcmp(&m, &C.macros, sizeof m));
    b[2] = 73; CHECK(!sbc_macros_decode(b, sizeof b, &m, &f)); b[2] = 2; b[3] = 3; CHECK(!sbc_macros_decode(b, sizeof b, &m, &f)); b[3] = 0;
    b[34] = SBC_SEND_MACRO; CHECK(!sbc_macros_decode(b, sizeof b, &m, &f)); b[34] = 0x22; CHECK(!sbc_macros_decode(b, sizeof b, &m, &f)); b[34] = 0x02; CHECK(sbc_macros_decode(b, sizeof b, &m, &f));
    C.map.control[0] = ACT(SBC_SEND_MACRO, 16); CHECK(!sbc_map_valid(&C.map));
}

static void add(SBC_MOUSE *t) { go(); t->x += R.mouse.x; t->y += R.mouse.y; t->wheel += R.mouse.wheel; t->pan += R.mouse.pan; t->buttons |= R.mouse.buttons; }
static void test_mouse(void)
{
    SBC_MOUSE t; uint8_t b[SBC_HID_MOUSE_LEN]; int i, n;
    fresh();
    C.map.axis[SBC_AXIS_SIGHT_X] = (SBC_AXIS_ACTION){ SBC_SEND_MOUSE, SBC_MOUSE_X, 0, 50 };
    C.map.axis[SBC_AXIS_SIGHT_Y] = (SBC_AXIS_ACTION){ SBC_SEND_MOUSE, SBC_MOUSE_Y, 1, 50 };
    C.map.axis[SBC_AXIS_PEDAL_LEFT] = (SBC_AXIS_ACTION){ SBC_SEND_MOUSE, SBC_MOUSE_WHEEL, 0, 20 };
    C.map.control[SBC_BTN_FIRE] = ACT(SBC_SEND_MOUSE, SBC_MOUSE_LEFT);
    CHECK(sbc_map_valid(&C.map) && sbc_map_devices(&C) == (SBC_HAS_JOY | SBC_HAS_MOUSE));
    memset(&t, 0, sizeof t); for (i = 0; i < 1000; i++) add(&t); CHECK(!t.x && !t.y && !t.wheel && !t.buttons); /* at rest it stays put */
    S.axis[SBC_AXIS_SIGHT_X] = S.axis[SBC_AXIS_SIGHT_Y] = S.axis[SBC_AXIS_PEDAL_LEFT] = 0xFFFF; S.buttons = B(FIRE);
    memset(&t, 0, sizeof t); for (i = 0; i < 250; i++) add(&t);
    CHECK(t.x > 1980 && t.x <= 2000 && t.y < -1980 && t.y >= -2000 && t.wheel >= 9 && t.wheel <= 10 && t.buttons == 1);
    /* The switch: nothing gets through until it is on, and what was held is let go. */
    C.layer.mouse = SBC_BTN_VT_LOCATION + 1; go(); memset(&t, 0, sizeof t); for (i = 0; i < 250; i++) add(&t); CHECK(!t.x && !t.y && !t.wheel && !t.buttons && !(W.modes & SBC_MODE_MOUSE));
    S.buttons |= B(VT_LOCATION); memset(&t, 0, sizeof t); for (i = 0; i < 250; i++) add(&t); CHECK(t.x > 1900 && t.buttons == 1 && W.modes & SBC_MODE_MOUSE && !btn(R.joy, SBC_BTN_VT_LOCATION + 1));
    /* A press each time, on a button. */
    C.layer.mouse = SBC_BTN_COMM5 + 1; C.layer.mouse_way = SBC_ON_PRESS; S.buttons = 0; go(); CHECK(!(W.modes & SBC_MODE_MOUSE));
    S.buttons = B(COMM5); go(); S.buttons = 0; go(); go(); CHECK(W.modes & SBC_MODE_MOUSE); S.buttons = B(COMM5); go(); CHECK(!(W.modes & SBC_MODE_MOUSE)); S.buttons = 0; go(); CHECK(!(W.modes & SBC_MODE_MOUSE));

    /* Following the lever: there and back is where it began; its noise does nothing. */
    fresh(); C.map.axis[SBC_AXIS_AIM_X] = (SBC_AXIS_ACTION){ SBC_SEND_MOUSE, SBC_MOUSE_X, SBC_MOUSE_FOLLOW << 1, 100 }; S.axis[0] = 0x3000; go(); CHECK(!R.mouse.x);
    memset(&t, 0, sizeof t); for (i = 0; i < 500; i++) { S.axis[0] = (uint16_t)(0x3000 + (i % 3) * 64); add(&t); } CHECK(!t.x);
    memset(&t, 0, sizeof t); for (i = 0; i < 0x8000; i += 64) { S.axis[0] = (uint16_t)(0x3000 + i); add(&t); } CHECK(t.x > 1880 && t.x < 1925); /* 1903, for the dead zone on the way */
    n = t.x; for (; i >= 0; i -= 64) { S.axis[0] = (uint16_t)(0x3000 + i); add(&t); } CHECK(n > 0 && t.x > -25 && t.x < 25);
    /* Lifted off, as it were, while the mouse is off. */
    C.layer.mouse = SBC_BTN_VT_LOCATION + 1; go(); S.axis[0] = 0xF000; go(); S.buttons = B(VT_LOCATION); go(); CHECK(!R.mouse.x);

    /* A place on the screen. */
    fresh(); C.map.axis[SBC_AXIS_AIM_X] = (SBC_AXIS_ACTION){ SBC_SEND_MOUSE, SBC_MOUSE_X, SBC_MOUSE_PLACE << 1, 100 }; C.map.axis[SBC_AXIS_AIM_Y] = (SBC_AXIS_ACTION){ SBC_SEND_MOUSE, SBC_MOUSE_Y, SBC_MOUSE_PLACE << 1, 50 };
    CHECK(sbc_map_valid(&C.map) && sbc_map_devices(&C) == (SBC_HAS_JOY | SBC_HAS_POINTER));
#define PT(i) (R.pointer[2 + 2 * (i)] | R.pointer[3 + 2 * (i)] << 8)
    go(); CHECK(R.pointed && PT(0) == 16384 && PT(1) == 16384); go(); CHECK(!R.pointed);
    S.axis[0] = S.axis[1] = 0; go(); CHECK(R.pointed && PT(0) == 0 && PT(1) == 8192); go(); CHECK(!R.pointed && PT(0) == 0);
    S.axis[0] = S.axis[1] = 0xFFFF; go(); CHECK(R.pointed && PT(0) == 32767 && PT(1) > 24500 && PT(1) < 24577);
    C.map.axis[SBC_AXIS_AIM_X].a = SBC_MOUSE_WHEEL; CHECK(!sbc_map_valid(&C.map));
    /* The wheel by a button: at once, then ten a second. */
    fresh(); C.map.control[SBC_BTN_F1] = ACT(SBC_SEND_MOUSE, SBC_MOUSE_WHEEL_DOWN); C.map.control[SBC_BTN_F2] = (SBC_ACTION){ SBC_SEND_MOUSE, SBC_TAP_ON, SBC_MOUSE_WHEEL_RIGHT };
    go(); S.buttons = B(F1) | B(F2); go(); CHECK(R.mouse.wheel == -1 && R.mouse.pan == 1); memset(&t, 0, sizeof t); for (i = 0; i < 249; i++) add(&t); CHECK(t.wheel == -9 && t.pan == 0);
    /* Report: large movements in pieces. */
    memset(&t, 0, sizeof t); t.x = -40000; t.wheel = 200; t.buttons = 5; sbc_mouse_take(&t, b); CHECK(b[0] == SBC_HID_ID_MOUSE && b[1] == 5 && (int16_t)(b[2] | b[3] << 8) == -32767 && b[6] == 127 && t.x == -7233 && t.wheel == 73);
}

static int lamp(const uint8_t *o, int l) { return o[l / 2] >> (l % 2 * 4) & 15; }
static void test_shows(void)
{
    SBC_PROFILE f; SBC_PANEL p; SBC_SHOW s, t; uint8_t b[SBC_HID_SHOW_LEN], fl; int i, n, most, wave;
    sbc_profile_defaults(&f);
    memset(&s, 0, sizeof s); s.count = 2;
    s.frame[0] = (SBC_FRAME){ 1, 15, 0, 10 }; s.frame[1] = (SBC_FRAME){ 2, 8, 1, 8 };
    CHECK(sbc_show_valid(&s)); sbc_show_encode(b, &s, 1); memset(&t, 0xAA, sizeof t); CHECK(sbc_show_decode(b, sizeof b, &t, &fl) && fl == 1 && t.count == 2 && t.frame[0].lamps == 1 && t.frame[0].level == 15 && !t.frame[0].fade && t.frame[0].time == 10 && t.frame[1].lamps == 2 && t.frame[1].level == 8 && t.frame[1].fade && t.frame[1].time == 8);
    b[9] = 0; CHECK(!sbc_show_decode(b, sizeof b, &t, &fl)); b[9] = 1; b[8] = 0x2F; CHECK(!sbc_show_decode(b, sizeof b, &t, &fl)); b[8] = 0; b[7] = 0x40; CHECK(!sbc_show_decode(b, sizeof b, &t, &fl)); b[7] = 0; b[2] = 37; CHECK(!sbc_show_decode(b, sizeof b, &t, &fl));
    f.show = s; f.step_count = 1; 
    for (wave = 0; wave < SBC_WAVE_COUNT; wave++) {
        f.step[0] = (SBC_STEP){ SBC_STEP_WAVE, (uint8_t)wave, 0 }; CHECK(sbc_profile_valid(&f));
        sbc_panel_init(&p, 1); for (i = most = 0; i < 100; i++) { sbc_panel_frame(&p, &f, 0); for (n = 0; n < SBC_PANEL_LAMPS; n++) if (p.lamp[n].level > most) most = p.lamp[n].level; if (wave == SBC_WAVE_AMMO) CHECK(!p.lamp[0].level && !p.lamp[37].level); }
        CHECK(most >= 15 * 16 - 8 && p.step == 0);
    }
    /* Our two pictures: a cut to the first, a change over to the second. */
    sbc_panel_init(&p, 1); sbc_panel_frame(&p, &f, 0); CHECK(p.lamp[0].level == 240 && p.lamp[1].level == 0);
    for (i = 0; i < 13; i++) sbc_panel_frame(&p, &f, 0); CHECK(p.lamp[0].level == 120 && p.lamp[1].level == 64);
    for (i = 0; i < 4; i++) sbc_panel_frame(&p, &f, 0); CHECK(p.lamp[0].level == 0 && p.lamp[1].level == 128);
    sbc_panel_frame(&p, &f, 0); CHECK(p.lamp[0].level == 240);
    f.show.count = 0; for (i = 0; i < 5; i++) sbc_panel_frame(&p, &f, 0); CHECK(p.lamp[0].level == 0); /* none made yet */
    /* The light profile's own report leaves it alone. */
    { uint8_t pr[SBC_HID_PROFILE_LEN]; f.show = s; sbc_profile_encode(pr, &f, 0); CHECK(sbc_profile_decode(pr, sizeof pr, &f, &fl) && f.show.count == 2); }
}

static void test_guest(void)
{
    SBC_GUEST g = {0}; SBC_PROFILE f; uint8_t o[SBC_USB_OUT_LEN]; int i, on, most;
    uint8_t in[SBC_HID_LIGHT_LEN] = { SBC_HID_ID_LIGHT, 2, 0x0C, 0x01, 0, 0, 0, 0x20 }, play[SBC_HID_PLAY_LEN] = { SBC_HID_ID_PLAY, 10, SBC_WAVE_AMMO };
    sbc_profile_defaults(&f); sbc_out_init(o); sbc_out_set_lamp(o, 10, 7);
    sbc_guest_lamps(&g, &f, o); CHECK(lamp(o, 10) == 7 && lamp(o, 4) == 0);
    CHECK(sbc_guest_light(&g, in, sizeof in)); sbc_guest_lamps(&g, &f, o); CHECK(lamp(o, 4) == 12 && lamp(o, 41) == 12 && lamp(o, 10) == 7);
    for (i = 0; i < 49; i++) sbc_guest_tick(&g); sbc_out_init(o); sbc_guest_lamps(&g, &f, o); CHECK(lamp(o, 4) == 12);
    sbc_guest_tick(&g); sbc_out_init(o); sbc_guest_lamps(&g, &f, o); CHECK(lamp(o, 4) == 0);
    in[1] = SBC_HOLD_FOREVER; in[2] = 0x1F; sbc_guest_light(&g, in, sizeof in);
    for (i = on = 0; i < 2500; i++) { sbc_guest_tick(&g); sbc_out_init(o); sbc_guest_lamps(&g, &f, o); on += lamp(o, 4) == 15; } CHECK(on > 1200 && on < 1300);
    in[2] = 0x2F; sbc_guest_light(&g, in, sizeof in); for (i = most = 0; i < 250; i++) { sbc_guest_tick(&g); sbc_out_init(o); sbc_guest_lamps(&g, &f, o); if (lamp(o, 4) > most) most = lamp(o, 4); } CHECK(most == 15);
    in[1] = SBC_HOLD_RELEASE; sbc_guest_light(&g, in, sizeof in); sbc_out_init(o); sbc_guest_lamps(&g, &f, o); CHECK(lamp(o, 4) == 0);
    in[2] = 0x3F; CHECK(!sbc_guest_light(&g, in, sizeof in)); CHECK(!sbc_guest_light(&g, in, 7));
    /* A show: the lamps it does not use stay as they are; it ends by itself. */
    CHECK(sbc_guest_play(&g, play, sizeof play)); sbc_out_init(o); sbc_out_set_lamp(o, 10, 7); sbc_guest_lamps(&g, &f, o); CHECK(lamp(o, 10) == 7 && lamp(o, SBC_BTN_WEAPON_MAIN + 1) == 15);
    for (i = 0; i < 250; i++) sbc_guest_tick(&g); CHECK(g.show == 0);
    play[1] = SBC_HOLD_FOREVER; sbc_guest_play(&g, play, sizeof play); for (i = 0; i < 70000; i++) sbc_guest_tick(&g); CHECK(g.show); play[1] = 0; sbc_guest_play(&g, play, sizeof play); CHECK(!g.show);
    play[2] = SBC_WAVE_COUNT; CHECK(!sbc_guest_play(&g, play, sizeof play));
}

static int shown(const uint8_t *o) { int l, n = 0; for (l = SBC_LAMP_FIRST; l <= SBC_LAMP_LAST; l++) n += lamp(o, l) != 0; return n; }

/* The most on any one chip. Written out here as on the board, not as in sbc.c. */
static int on_chip(const uint8_t *o)
{
    static const int from[] = { 4, 6, 14, 18, 26, 35, 42 }; int c, l, n, most = 0;
    for (c = 0; c < 6; c++) { for (l = from[c], n = 0; l < from[c + 1]; l++) n += lamp(o, l) != 0; if (n > most) most = n; }
    return most;
}

/* One report through the guard. Checks what has to hold for every single one. */
static int guard_bad, full_run, full_most;
static void through(SBC_GUARD *g, uint8_t *o, uint64_t first, int kind)
{
    static uint8_t was[SBC_USB_OUT_LEN]; int l, n;
    for (l = SBC_LAMP_FIRST; l <= SBC_LAMP_LAST; l++) sbc_out_set_lamp(was, l, g->level[l]);
    sbc_out_guard(g, o, first, kind);
    for (l = SBC_LAMP_FIRST; l <= SBC_LAMP_LAST; l++) { n = lamp(o, l) - lamp(was, l); guard_bad |= n < -1 || n > (kind == SBC_KIND_FLASH ? 4 : 1); }
    n = shown(o);
    if (kind != SBC_KIND_FLASH) /* more than usual may only be what is still fading out */
        guard_bad |= (n > (kind == SBC_KIND_SHOW ? 21 : 18) && n > shown(was)) || (on_chip(o) > 6 && on_chip(o) > on_chip(was));
    full_run = n > 21 ? full_run + 1 : 0;
    if (full_run > full_most) full_most = full_run;
    guard_bad |= full_run > 200 || lamp(o, 34) || o[0] || o[1] != 0x16;
}
static void want_all(uint8_t *o, int v) { int l; sbc_out_init(o); for (l = SBC_LAMP_FIRST; l <= SBC_LAMP_LAST; l++) sbc_out_set_lamp(o, l, (uint8_t)v); }

/* Too many lamps at once can burn out the controller. */
static void test_guard(void)
{
    SBC_GUARD g = {0}; uint8_t o[SBC_USB_OUT_LEN], was[SBC_USB_OUT_LEN]; int i, k, l, v;
    CHECK(SBC_LAMP_AT_ONCE == 18 && SBC_LAMP_CHIP_AT_ONCE == 6);

    /* One lamp fades in, in 30 reports of 4 ms, stays, and fades out in 30. */
    for (i = 1; i <= 40; i++) { sbc_out_init(o); sbc_out_set_lamp(o, 4, 15); through(&g, o, 0, 0); CHECK(lamp(o, 4) == (i < 30 ? (i + 1) / 2 : 15) && shown(o) == 1); }
    for (i = 1; i <= 40; i++) { sbc_out_init(o); through(&g, o, 0, 0); CHECK(lamp(o, 4) == (i < 30 ? 15 - (i + 1) / 2 : 0)); }

    /* The whole panel, at any level: half the lamps, always the same ones, on every part of it. */
    for (v = 1; v <= 15; v++) {
        int parts = 0;
        memset(&g, 0, sizeof g);
        for (i = 0; i < 200; i++) { want_all(o, v); through(&g, o, 0, 0); if (i == 100) memcpy(was, o, sizeof o); }
        CHECK(shown(o) == 18 && !memcmp(o, was, sizeof o));
        for (l = SBC_LAMP_FIRST; l <= SBC_LAMP_LAST; l++) if (lamp(o, l)) { CHECK(lamp(o, l) == v); parts |= 1 << (l - 4) / 8; }
        CHECK(parts == 31);
    }

    /* On a panel that wants to be lit, any button held gets its light, and soon. */
    for (k = 4; k < 34; k++) {
        for (i = 0; i < 60; i++) { want_all(o, 15); through(&g, o, 1ULL << (k - 4), 0); }
        CHECK(lamp(o, k) >= 12);
    }

    /* Of eight on one chip, however dim, six are lit. All of Comm 1-5 and a weapon button fit, and
     * another one held on top of them takes the place of one. */
    for (v = 2; v <= 15; v += 13) {
        memset(&g, 0, sizeof g);
        for (i = 0; i < 100; i++) { sbc_out_init(o); for (l = 26; l < 34; l++) sbc_out_set_lamp(o, l, (uint8_t)v); through(&g, o, 0, 0); }
        CHECK(shown(o) == 6);
    }
    memset(&g, 0, sizeof g);
    for (i = 0; i < 100; i++) { sbc_out_init(o); for (l = 28; l < 34; l++) sbc_out_set_lamp(o, l, 15); through(&g, o, 0, 0); }
    CHECK(shown(o) == 6 && lamp(o, 28) == 15 && lamp(o, 33) == 15);
    for (i = 0; i < 100; i++) { sbc_out_init(o); for (l = 28; l < 34; l++) sbc_out_set_lamp(o, l, 15); sbc_out_set_lamp(o, 26, 15); through(&g, o, 1ULL << 22, 0); }
    CHECK(shown(o) == 6 && lamp(o, 26) == 15);

    /* Anything, changing at any time; and it always gets to where it should be. */
    srand(7);
    for (i = 0; i < 4000; i++) {
        uint64_t first = rand() % 3 ? 0 : 1ULL << rand() % 38; int most = 1 + rand() % 15, few = 1 + rand() % 40, wanted;
        sbc_out_init(o); for (l = SBC_LAMP_FIRST; l <= SBC_LAMP_LAST; l++) if (l != 34 && !(rand() % few)) sbc_out_set_lamp(o, l, (uint8_t)(rand() % (most + 1)));
        memcpy(was, o, sizeof o); wanted = shown(was);
        for (k = rand() % 4 ? rand() % 20 : 120; k >= 0; k--) { memcpy(o, was, sizeof o); through(&g, o, first, 0); if (!k && wanted <= 18 && on_chip(was) <= 6 && i % 7 == 0) { int n; for (n = 0; n < 100; n++) { memcpy(o, was, sizeof o); through(&g, o, first, 0); } CHECK(!memcmp(o, was, sizeof o)); } }
    }

    /* Every effect and start-up there is, with buttons pressed at random. */
    for (k = 0; k < SBC_IDLE_COUNT + 3; k++) {
        static SBC_PROFILE f; SBC_PANEL p; SBC_SETTINGS c; SBC_STATE s; int most = 0; uint64_t bright = 0;
        memset(&g, 0, sizeof g); memset(&s, 0, sizeof s); sbc_profile_defaults(&f); sbc_settings_defaults(&c); s.gear = 1;
        for (i = 0; i < SBC_AXIS_COUNT; i++) s.axis[i] = 0x8000;
        f.show.count = 2; f.show.frame[0].lamps = 0x3FBFFFFFFFULL; f.show.frame[0].level = 15; f.show.frame[0].time = 1; f.show.frame[1].time = 1;
        if (k > SBC_IDLE_COUNT) c.idle = 15;
        if (k > SBC_IDLE_COUNT + 1) c.mode = SBC_LIGHTS_SIMPLE;
        sbc_panel_init(&p, k >= SBC_IDLE_COUNT);
        if (k < SBC_IDLE_COUNT) { f.idle_effect = (uint8_t)k; sbc_panel_preview(&p, &s); }
        for (i = 0; i < 6000; i++) {
            if (k >= SBC_IDLE_COUNT && i % 60 == 0) s.buttons = rand() % 3 ? 1ULL << rand() % 33 : 0;
            sbc_panel_feed(&p, &f, &s); sbc_out_auto(o, &s, &p, &f, &c); { int kind = sbc_out_kind(&p, &f, &c, NULL); through(&g, o, s.buttons >> SBC_BTN_EJECT, kind); if (kind == SBC_KIND_USUAL && !g.rest) guard_bad |= g.run > 200; if (shown(o) > most && (kind == SBC_KIND_USUAL ? g.rest > 60 : kind == SBC_KIND_SHOW)) most = shown(o); }
            for (l = 4; l < 42; l++) if (lamp(o, l) >= 8) bright |= 1ULL << (l - 4);
        }
        CHECK(most <= (k == SBC_IDLE_WAVE || k == SBC_IDLE_FLICKER ? 21 : 18) && (most > 0 || k == SBC_IDLE_DARK));
        if (k == SBC_IDLE_WAVE) CHECK(most == 21);
        if (k == SBC_IDLE_RADAR) CHECK(most <= 16);
        if (k == SBC_IDLE_RADAR || k == SBC_IDLE_WAVE || k == SBC_IDLE_FLICKER) CHECK(bright == (((1ULL << 38) - 1) & ~(1ULL << 30))); /* no lamp looks broken */
    }
    CHECK(!guard_bad);

    /* Steel Battalion's own start-up: both flashes light everything, for as long as in the game. */
    for (v = 0; v < 2; v++) {
        static SBC_PROFILE f; SBC_PANEL p; SBC_SETTINGS c; SBC_STATE s; int full = 0, wanted = 0, all = 0;
        memset(&g, 0, sizeof g); memset(&s, 0, sizeof s); sbc_profile_defaults(&f); sbc_settings_defaults(&c); s.gear = 1;
        for (i = 0; i < SBC_AXIS_COUNT; i++) s.axis[i] = 0x8000;
        if (v) f.step[7].time = 60, f.step[5].time = 255; /* and no longer if somebody asks for it */
        sbc_panel_init(&p, 1);
        for (i = 0; i < 4000; i++) {
            s.buttons = i % 500 > 400 ? 1ULL << SBC_BTN_COCKPIT_HATCH | 1ULL << SBC_BTN_IGNITION | 1ULL << SBC_BTN_START : 0;
            sbc_panel_feed(&p, &f, &s); sbc_out_auto(o, &s, &p, &f, &c); wanted += shown(o) > 21;
            through(&g, o, s.buttons >> SBC_BTN_EJECT, sbc_out_kind(&p, &f, &c, NULL)); full += shown(o) > 21; if (shown(o) == 37) all++;
        }
        CHECK(!guard_bad && p.step == SBC_RUNNING && all > 40 && full >= wanted - 20 && full <= 300);
    }

    /* Whoever wants the full panel all the time gets one flash, the rest of another, and then
     * nothing for 30 seconds. */
    {
        static uint8_t was_full[40000]; int in = 0, worst = 0, total = 0;
        memset(&g, 0, sizeof g); full_run = full_most = 0;
        for (i = 0; i < 40000; i++) {
            want_all(o, 15); through(&g, o, 0, i / 250 % 2 ? SBC_KIND_USUAL : SBC_KIND_FLASH);
            was_full[i] = shown(o) > 21; in += was_full[i]; total += was_full[i];
            if (i >= 7500) in -= was_full[i - 7500];
            if (in > worst) worst = in;
        }
        CHECK(!guard_bad && full_most > 150 && full_most <= 200 && worst <= 300 && total > 600);
        memset(&g, 0, sizeof g); full_run = 0;
        for (i = 0; i < 5000; i++) { want_all(o, 15); through(&g, o, 0, SBC_KIND_FLASH); }
        CHECK(!guard_bad && shown(o) == 18);
        /* Out of a show, which has more than 18 lit already: there too, no flash begins that
         * cannot be finished, and one that can is not refused. Seen on a real controller. */
        for (v = 0; v < 2; v++) {
            int spent = v ? 200 : 232, full = 0;
            memset(&g, 0, sizeof g); full_run = 0;
            for (i = 0; i < 400; i++) { sbc_out_init(o); for (l = 4; l < 42; l++) if (l % 9 < 5) sbc_out_set_lamp(o, l, 15); through(&g, o, 0, SBC_KIND_SHOW); }
            CHECK(shown(o) > 18 && shown(o) <= 21 && !g.run);
            g.spent = (uint16_t)spent; g.rest = 0;
            for (i = 0; i < 300; i++) { want_all(o, 15); through(&g, o, 0, SBC_KIND_FLASH); full += shown(o) > 21; }
            CHECK(!guard_bad && (v ? full > 60 && full <= 100 : full == 0));
        }
        /* A flash of a few less than that is still a flash. */
        memset(&g, 0, sizeof g); full_run = 0;
        for (i = 0, k = 0; i < 5000; i++) { sbc_out_init(o); for (l = 4; l < 25; l++) sbc_out_set_lamp(o, l, 15); through(&g, o, 0, SBC_KIND_FLASH); k += shown(o) > 18 || on_chip(o) > 6; }
        CHECK(!guard_bad && k > 100 && k <= 200);
        memset(&g, 0, sizeof g);
        for (i = 0; i < 100; i++) { want_all(o, 15); through(&g, o, 0, SBC_KIND_USUAL); }
        { uint64_t which = 0; for (l = 4; l < 42; l++) if (lamp(o, l)) which |= 1ULL << (l - 4); CHECK(which == 0x362CD93264ULL); } /* the panel shows these too, see PanelTests.cs */
    }
    guard_bad = 0; memset(&g, 0, sizeof g);

    /* Who may go further: the two shows and the flash that the games have, and only by themselves. */
    {
        static SBC_PROFILE f; SBC_PANEL p; SBC_SETTINGS c; SBC_GUEST u; int n;
        sbc_profile_defaults(&f); sbc_settings_defaults(&c); sbc_panel_init(&p, 0); memset(&u, 0, sizeof u);
        CHECK(sbc_out_kind(&p, &f, &c, NULL) == SBC_KIND_USUAL && sbc_out_kind(&p, &f, &c, &u) == SBC_KIND_USUAL);
        p.flash = 1; CHECK(sbc_out_kind(&p, &f, &c, &u) == SBC_KIND_FLASH);
        u.lamp[3].left = 9; u.lamp[3].level = 15; CHECK(sbc_out_kind(&p, &f, &c, &u) == SBC_KIND_USUAL); u.lamp[3].left = 0;
        c.mode = SBC_LIGHTS_SIMPLE; CHECK(sbc_out_kind(&p, &f, &c, &u) == SBC_KIND_USUAL); c.mode = SBC_LIGHTS_GAME;
        for (n = 0; n <= SBC_WAVE_OWN; n++) {
            int may = n == SBC_WAVE_ROLL || n == SBC_WAVE_FLICKER ? SBC_KIND_SHOW : SBC_KIND_USUAL;
            p.show = (uint8_t)(n + 1); CHECK(sbc_out_kind(&p, &f, &c, &u) == may); p.show = 0;
            u.show = (uint8_t)(n + 1); CHECK(sbc_out_kind(&p, &f, &c, &u) == may);
            u.lamp[3].left = 9; CHECK(sbc_out_kind(&p, &f, &c, &u) == SBC_KIND_USUAL); u.lamp[3].left = 0; u.show = 0;
        }
    }
}

static void test_features(void)
{
    SBC_SETTINGS s, t; SBC_AXIS_CAL c[SBC_AXIS_COUNT], d[SBC_AXIS_COUNT];
    uint8_t a[SBC_HID_SETTINGS_LEN], b[SBC_HID_CAL_LEN], f;
    sbc_settings_defaults(&s); s.idle = 7;
    sbc_settings_encode(a, &s, 1);
    CHECK(sbc_settings_decode(a, sizeof a, &t, &f) && f == 1 && !memcmp(&s, &t, sizeof s));
    a[3] = 16; CHECK(!sbc_settings_decode(a, sizeof a, &t, &f));
    CHECK(!sbc_settings_decode(a, 3, &t, &f));
    { /* The combo */
        SBC_COMBO_WATCH w = {0}; uint8_t o[SBC_USB_OUT_LEN]; int i, k_, n, fired; const uint64_t four = SBC_COMBO, own = 1ULL << SBC_BTN_F1 | 1ULL << SBC_BTN_F2;
        sbc_settings_defaults(&s); CHECK(s.combo == four && !s.nocombo && sbc_settings_valid(&s));
        s.combo = own; sbc_settings_encode(a, &s, 0); CHECK(sbc_settings_decode(a, sizeof a, &t, &f) && t.combo == own);
        CHECK(sbc_settings_decode(a, 8, &t, &f) && t.combo == four); /* as saved before there was a choice */
        CHECK(sbc_settings_decode(a, 13, &t, &f) && t.combo == own && t.aim.start == 2 && t.aim.bend == 50 && t.aim.rest == 3); /* by 0.6 */
        CHECK(sbc_settings_decode(a, 16, &t, &f) && t.aim.dead == 15); a[16] = 31; CHECK(sbc_settings_decode(a, sizeof a, &t, &f) && t.aim.dead == 30); a[16] = 52; CHECK(!sbc_settings_decode(a, sizeof a, &t, &f)); a[16] = 1; CHECK(sbc_settings_decode(a, sizeof a, &t, &f) && t.aim.dead == 0); a[16] = 0;
        a[13] = 0; a[14] = a[15] = 0; CHECK(sbc_settings_decode(a, sizeof a, &t, &f) && t.aim.start == 2 && t.aim.rest == 3 && t.aim.dead == 15); /* a program that knows nothing of it */
        a[13] = 7; a[14] = (uint8_t)-30; a[15] = 0; CHECK(sbc_settings_decode(a, sizeof a, &t, &f) && t.aim.start == 7 && t.aim.bend == -30 && t.aim.rest == 0);
        a[13] = 16; CHECK(!sbc_settings_decode(a, sizeof a, &t, &f)); a[13] = 7; a[14] = 101; CHECK(!sbc_settings_decode(a, sizeof a, &t, &f)); a[14] = 0; a[15] = 61; CHECK(!sbc_settings_decode(a, sizeof a, &t, &f)); a[15] = 255; CHECK(sbc_settings_decode(a, sizeof a, &t, &f));
        memset(a + 8, 0, 5); CHECK(sbc_settings_decode(a, sizeof a, &t, &f) && t.combo == four);
        s.combo = 1ULL << SBC_BTN_F1; CHECK(!sbc_settings_valid(&s)); s.combo = own | 1ULL << SBC_BTN_FILTER; CHECK(!sbc_settings_valid(&s));
        for (i = fired = 0; i < 2000; i++) fired += sbc_combo_feed(&w, four, four); CHECK(fired == 0); /* held since before the start */
        sbc_combo_feed(&w, four, 0); for (i = fired = 0; i < SBC_COMBO_MS / 4 - 1; i++) fired += sbc_combo_feed(&w, four, four); CHECK(fired == 0);
        CHECK(sbc_combo_feed(&w, four, four | 1)); for (i = fired = 0; i < 2000; i++) fired += sbc_combo_feed(&w, four, four); CHECK(fired == 0); /* holding on does not switch back */
        sbc_combo_feed(&w, four, four & (four - 1)); for (i = fired = 0; i < 2000; i++) fired += sbc_combo_feed(&w, four, four); CHECK(fired == 0); /* nor does letting go of one */
        sbc_combo_feed(&w, four, 0); for (i = fired = 0; i < SBC_COMBO_MS / 4 + 20; i++) fired += sbc_combo_feed(&w, four, i / 20 == 5 ? four & (four - 1) : four); CHECK(fired == 1); /* a slip */
        sbc_combo_feed(&w, four, 0); for (i = fired = 0; i < 2000; i++) fired += sbc_combo_feed(&w, four, i % 300 < 60 ? four & (four - 1) : four); CHECK(fired == 0);
        memset(&w, 0, sizeof w); sbc_combo_feed(&w, own, 0); sbc_out_init(o); for (i = 0; i < 20; i++) sbc_combo_feed(&w, own, own); sbc_combo_lamps(&w, own, o); for (i = 2, n = 0; i < SBC_USB_OUT_LEN; i++) n += o[i]; CHECK(n == 0);
        for (i = fired = 0; i < 200; i++) { sbc_combo_feed(&w, own, own); sbc_out_init(o); sbc_combo_lamps(&w, own, o); for (k_ = 2, n = 0; k_ < SBC_USB_OUT_LEN; k_++) n += (o[k_] & 15) + (o[k_] >> 4); CHECK(n == 0 || n == 30); fired += n == 30; } CHECK(fired > 80 && fired < 130);
    }
    sbc_cal_defaults(c); c[3].min = 0x1234; memset(d, 0, sizeof d);
    sbc_cal_encode(b, c, 0);
    CHECK(sbc_cal_decode(b, sizeof b, d, &f) && f == 0 && !memcmp(c, d, sizeof c));
    memset(b + 2, 0, 8); CHECK(!sbc_cal_decode(b, sizeof b, d, &f));
}

/* Minimal descriptor walk: every declared report must match our buffers, for
 * every combination of devices. */
static void test_descriptor(void)
{
    uint8_t d[SBC_HID_DESCRIPTOR_MAX]; int has;
    for (has = 0; has < 32; has++) {
        int want[3][19] = { {0}, {0, 0, SBC_HID_LAMPS_LEN}, {0, 0, 0, SBC_HID_SETTINGS_LEN, SBC_HID_CAL_LEN, SBC_HID_STATUS_LEN, SBC_HID_PROFILE_LEN, 0, SBC_HID_MAP_LEN} };
        int bits[3][19] = {{0}}, id = 0, size = 0, count = 0, depth = 0, k, i; size_t p = 0, len = sbc_hid_descriptor(d, (uint8_t)has);
        if (has & SBC_HAS_JOY) want[0][SBC_HID_ID_INPUT] = SBC_HID_INPUT_LEN;
        if (has & SBC_HAS_PAD) { want[0][SBC_HID_ID_PAD] = SBC_HID_PAD_LEN; want[1][SBC_HID_ID_RUMBLE] = SBC_HID_RUMBLE_LEN; }
        if (has & SBC_HAS_KEY) want[0][SBC_HID_ID_KEYS] = SBC_HID_KEYS_LEN;
        if (has & SBC_HAS_MOUSE) want[0][SBC_HID_ID_MOUSE] = SBC_HID_MOUSE_LEN;
        if (has & SBC_HAS_POINTER) want[0][SBC_HID_ID_POINTER] = SBC_HID_POINTER_LEN;
        want[1][SBC_HID_ID_LIGHT] = SBC_HID_LIGHT_LEN; want[1][SBC_HID_ID_PLAY] = SBC_HID_PLAY_LEN;
        want[2][SBC_HID_ID_LAYER] = SBC_HID_LAYER_LEN; want[2][SBC_HID_ID_MACROS] = SBC_HID_MACROS_LEN;
        want[2][SBC_HID_ID_CURVES] = SBC_HID_CURVES_LEN; want[2][SBC_HID_ID_SHOW] = SBC_HID_SHOW_LEN;
        while (p < len) {
            uint8_t h = d[p]; int n = (h & 3) == 3 ? 4 : h & 3; uint32_t v = 0;
            for (i = 0; i < n; i++) v |= (uint32_t)d[p + 1 + i] << (8 * i);
            p += 1 + n;
            switch (h & 0xFC) {
            case 0x84: id = v; break;    case 0x74: size = v; break;  case 0x94: count = v; break;
            case 0xA0: depth++; break;   case 0xC0: depth--; break;
            case 0x80: bits[0][id] += size * count; break;
            case 0x90: bits[1][id] += size * count; break;
            case 0xB0: bits[2][id] += size * count; break;
            }
        }
        CHECK(p == len && depth == 0);
        for (k = 0; k < 3; k++) for (i = 0; i < 19; i++) CHECK(bits[k][i] == (want[k][i] ? 8 * (want[k][i] - 1) : 0));
    }
    CHECK(SBC_HID_LAYER_LEN <= SBC_HID_FEATURE_MAX && SBC_HID_MACROS_LEN <= SBC_HID_FEATURE_MAX && SBC_HID_SHOW_LEN <= SBC_HID_FEATURE_MAX);
    CHECK(SBC_HID_LIGHT_LEN < SBC_HID_LAMPS_LEN); /* old programs write reports of the longest length */
    CHECK(SBC_HID_MAP_LEN <= SBC_HID_FEATURE_MAX && SBC_HID_STATUS_LEN <= SBC_HID_FEATURE_MAX);
}

int main(void)
{
    test_parse(); test_cal(); test_track(); test_hid_input(); test_lights(); test_panel(); test_profile(); test_links(); test_map(); test_curves(); test_layer(); test_dials(); test_macros(); test_mouse(); test_shows(); test_guest(); test_guard(); test_features(); test_descriptor();
    printf("%d checks, %d failed\n", checks, fails);
    return fails != 0;
}
