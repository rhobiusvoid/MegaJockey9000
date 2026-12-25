/* Unit tests for the protocol core. No framework: exit code is the result. */
#include "../src/core/sbc.h"
#include <stdio.h>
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
    CHECK(sbc_track_done(&t[a], a) && sbc_track_result(&t[a], a, &c) && c.deadzone == 0 && c.center == 32736);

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
static void sbc_hid_input(uint8_t *r, const SBC_STATE *s, const SBC_AXIS_CAL *cal)
{
    SBC_MAPPER w = {0}; SBC_MAP m; SBC_REPORTS all;
    sbc_map_defaults(&m); sbc_map_run(&w, &m, s, cal, &all); memcpy(r, all.joy, SBC_HID_INPUT_LEN);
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
    CHECK(n > 30 && n < 300);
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
    sbc_profile_defaults(&f); f.idle_minutes = 9; f.light[29].does = SBC_DO_DARK; f.light[0].bright = 3; memset(&g, 0xAA, sizeof g);
    sbc_profile_encode(b, &f, 3);
    CHECK(sbc_profile_decode(b, sizeof b, &g, &fl) && fl == 3 && !memcmp(&f, &g, sizeof f));
    CHECK(!sbc_profile_decode(b, sizeof b - 1, &g, &fl));
    { static const struct { int at; uint8_t v; } bad[] = { {2,0},{2,241},{3,0},{4,0},{5,40},{7,5},{8,13},{9,6},{10,0},{10,33},{22,3},{23,0},{23,31},{32,1},{45,9},{46,16},{47,17},{48,241},{51,63} };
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
    for (n = 0; n < SBC_WAVE_COUNT; n++) {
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
    sbc_map_defaults(&m); CHECK(sbc_map_valid(&m) && sbc_map_devices(&m) == SBC_HAS_JOY);

    /* The gear lever and the tuner can be silenced; the rest keep their numbers. */
    for (i = SBC_CTL_GEAR_R; i < SBC_CTL_COUNT; i++) m.control[i].kind = SBC_SEND_NOTHING;
    s.buttons = B(COMM5); sbc_map_run(&w, &m, &s, cal, &r);
    for (i = 1, n = 0; i <= 64; i++) n += btn(r.joy, i);
    CHECK(n == 1 && btn(r.joy, SBC_BTN_COMM5 + 1));
    /* One button can act as another. */
    m.control[SBC_BTN_COMM5].code = SBC_BTN_FIRE + 1; sbc_map_run(&w, &m, &s, cal, &r); CHECK(btn(r.joy, 2) && !btn(r.joy, SBC_BTN_COMM5 + 1));

    /* Keys, modifiers, and two controls on one key. */
    sbc_map_defaults(&m); memset(&w, 0, sizeof w);
    m.control[SBC_BTN_FIRE] = (SBC_ACTION){ SBC_SEND_KEY, SBC_WHILE_ON, 0x2C };
    m.control[SBC_BTN_LOCK_ON] = (SBC_ACTION){ SBC_SEND_KEY, SBC_WHILE_ON, 0xE1 };
    m.control[SBC_BTN_COMM1] = (SBC_ACTION){ SBC_SEND_KEY, SBC_WHILE_ON, SBC_KEY_LAST };
    CHECK(sbc_map_valid(&m) && sbc_map_devices(&m) == (SBC_HAS_JOY | SBC_HAS_KEY));
    s.buttons = 0; sbc_map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0);
    s.buttons = 1ULL << SBC_BTN_FIRE | 1ULL << SBC_BTN_LOCK_ON | B(COMM1); sbc_map_run(&w, &m, &s, cal, &r);
    CHECK(keys_down(&r) == 3 && keyed(&r, 0x2C) && keyed(&r, 0xE1) && keyed(&r, SBC_KEY_LAST) && !btn(r.joy, 2));

    /* Taps: a gear lever that stays put must not hold a key down. */
    memset(&w, 0, sizeof w); s.buttons = 0; s.gear = 1;
    for (i = 0; i < 7; i++) m.control[SBC_CTL_GEAR_R + i] = (SBC_ACTION){ SBC_SEND_KEY, SBC_TAP_ON, (uint8_t)(0x1E + i) };
    sbc_map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0);       /* not on connecting */
    s.gear = 2; for (i = 0, n = 0; i < 100; i++) { sbc_map_run(&w, &m, &s, cal, &r); n += keyed(&r, 0x1E + 3); CHECK(keys_down(&r) <= 1); }
    CHECK(n == SBC_TAP_REPORTS);
    s.gear = 0; for (i = 0; i < 100; i++) { sbc_map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0); }
    m.control[SBC_BTN_FILTER] = (SBC_ACTION){ SBC_SEND_KEY, SBC_TAP_BOTH, 0x0F };
    s.buttons = 1ULL << SBC_BTN_FILTER; for (i = 0, n = 0; i < 100; i++) { sbc_map_run(&w, &m, &s, cal, &r); n += keyed(&r, 0x0F); }
    s.buttons = 0; for (i = 0; i < 100; i++) { sbc_map_run(&w, &m, &s, cal, &r); n += keyed(&r, 0x0F); }
    CHECK(n == 2 * SBC_TAP_REPORTS);

    /* Axes as keys, with slack at the edge. */
    sbc_map_defaults(&m); memset(&w, 0, sizeof w);
    m.axis[SBC_AXIS_ROTATION] = (SBC_AXIS_ACTION){ SBC_SEND_KEY, 0x04, 0x07, 50 };
    m.axis[SBC_AXIS_PEDAL_RIGHT] = (SBC_AXIS_ACTION){ SBC_SEND_KEY, 0, 0x1A, 50 };
    s.axis[SBC_AXIS_ROTATION] = 0; s.axis[SBC_AXIS_PEDAL_RIGHT] = 0xFFC0; sbc_map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 2 && keyed(&r, 0x04) && keyed(&r, 0x1A));
    s.axis[SBC_AXIS_ROTATION] = 0xFFC0; s.axis[SBC_AXIS_PEDAL_RIGHT] = 0; sbc_map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 1 && keyed(&r, 0x07));
    CHECK(ax(r.joy, 2) == 0x8000);
    s.axis[SBC_AXIS_ROTATION] = 0x8000; sbc_map_run(&w, &m, &s, cal, &r); CHECK(keys_down(&r) == 0);

    /* Gamepad. */
    sbc_map_defaults(&m); memset(&w, 0, sizeof w); m.flags = SBC_MAP_NO_JOYSTICK;
    m.axis[SBC_AXIS_AIM_X] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_RX, 0, 0 }; m.axis[SBC_AXIS_AIM_Y] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_RY, 1, 0 };
    m.axis[SBC_AXIS_PEDAL_RIGHT] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_AXIS_RT, 0, 0 }; m.axis[SBC_AXIS_PEDAL_LEFT] = (SBC_AXIS_ACTION){ SBC_SEND_PAD, SBC_PAD_AXIS_LT, 1, 0 };
    for (i = 0; i < SBC_PAD_COUNT; i++) m.control[i] = (SBC_ACTION){ SBC_SEND_PAD, 0, (uint8_t)i };
    CHECK(sbc_map_valid(&m) && sbc_map_devices(&m) == SBC_HAS_PAD);
    s.axis[SBC_AXIS_AIM_X] = 0; s.axis[SBC_AXIS_AIM_Y] = 0; s.axis[SBC_AXIS_PEDAL_RIGHT] = 0xFFC0; s.axis[SBC_AXIS_PEDAL_LEFT] = 0;
    sbc_map_run(&w, &m, &s, cal, &r);
    CHECK(P16(1) == 0x8000 && P16(3) == 0x8000 && P16(5) == 0 && P16(7) == 0xFFFF && P16(9) == 1023 && P16(11) == 1023 && r.pad[13] == 0);
    s.axis[SBC_AXIS_PEDAL_RIGHT] = 0; s.axis[SBC_AXIS_PEDAL_LEFT] = 0xFFC0; sbc_map_run(&w, &m, &s, cal, &r); CHECK(P16(9) == 0 && P16(11) == 0);
    for (i = 0; i <= SBC_PAD_GUIDE; i++) { s.buttons = 1ULL << i; sbc_map_run(&w, &m, &s, cal, &r); CHECK((r.pad[14] | r.pad[15] << 8) == 1 << i); }
    s.buttons = 1ULL << SBC_PAD_LT; sbc_map_run(&w, &m, &s, cal, &r); CHECK(P16(9) == 1023);
    { static const uint8_t want[4][4] = { {1,0,8,2}, {0,5,6,4}, {8,6,7,0}, {2,4,0,3} }; int k;
      for (i = 0; i < 4; i++) for (k = 0; k < 4; k++) { s.buttons = 1ULL << dirs[i] | 1ULL << dirs[k]; sbc_map_run(&w, &m, &s, cal, &r); CHECK(r.pad[13] == want[i][k]); } }

    /* Report round trip, and every broken entry refused. */
    sbc_map_encode(b, &m, 1); memset(&m2, 0xAA, sizeof m2); CHECK(sbc_map_decode(b, sizeof b, &m2, &fl) && fl == 1 && !memcmp(&m, &m2, sizeof m));
    CHECK(!sbc_map_decode(b, sizeof b - 1, &m2, &fl));
    { static const struct { int at; uint8_t v; } bad[] = { {0,7},{2,2},{3,0x04},{3,0x33},{4,17},{126,63},{126,0},{127,4},{128,6},{129,2} };
      for (i = 0; i < (int)(sizeof bad / sizeof *bad); i++) { uint8_t keep = b[bad[i].at]; b[bad[i].at] = bad[i].v; n = sbc_map_decode(b, sizeof b, &m2, &fl); if (n) printf("accepted bad map byte %d\n", bad[i].at); CHECK(!n); b[bad[i].at] = keep; } }
    sbc_map_defaults(&m); m.control[0] = (SBC_ACTION){ SBC_SEND_KEY, 0, 0x74 }; CHECK(!sbc_map_valid(&m));
    m.control[0].code = 0; CHECK(!sbc_map_valid(&m)); m.control[0].code = 0xE8; CHECK(!sbc_map_valid(&m));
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
    for (has = 0; has < 8; has++) {
        int want[3][11] = { {0}, {0, 0, SBC_HID_LAMPS_LEN}, {0, 0, 0, SBC_HID_SETTINGS_LEN, SBC_HID_CAL_LEN, SBC_HID_STATUS_LEN, SBC_HID_PROFILE_LEN, 0, SBC_HID_MAP_LEN} };
        int bits[3][11] = {{0}}, id = 0, size = 0, count = 0, depth = 0, k, i; size_t p = 0, len = sbc_hid_descriptor(d, (uint8_t)has);
        if (has & SBC_HAS_JOY) want[0][SBC_HID_ID_INPUT] = SBC_HID_INPUT_LEN;
        if (has & SBC_HAS_PAD) { want[0][SBC_HID_ID_PAD] = SBC_HID_PAD_LEN; want[1][SBC_HID_ID_RUMBLE] = SBC_HID_RUMBLE_LEN; }
        if (has & SBC_HAS_KEY) want[0][SBC_HID_ID_KEYS] = SBC_HID_KEYS_LEN;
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
        for (k = 0; k < 3; k++) for (i = 0; i < 11; i++) CHECK(bits[k][i] == (want[k][i] ? 8 * (want[k][i] - 1) : 0));
    }
    CHECK(SBC_HID_MAP_LEN <= SBC_HID_FEATURE_MAX && SBC_HID_STATUS_LEN <= SBC_HID_FEATURE_MAX);
}

int main(void)
{
    test_parse(); test_cal(); test_track(); test_hid_input(); test_lights(); test_panel(); test_profile(); test_links(); test_map(); test_features(); test_descriptor();
    printf("%d checks, %d failed\n", checks, fails);
    return fails != 0;
}
