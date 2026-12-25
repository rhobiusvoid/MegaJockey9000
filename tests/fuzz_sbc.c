/*
 * Throws random and half-right reports at everything in src/core that takes data from
 * outside, and runs the result. All data ends right where a forbidden page begins, so
 * that reading or writing one byte too far is a crash. Argument: seconds to run.
 */
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "../src/core/sbc.h"

static unsigned long long seed = 9000;
static unsigned rnd(unsigned below) { seed = seed * 6364136223846793005ULL + 1442695040888963407ULL; return (unsigned)(seed >> 33) % below; }

/* n bytes that end at a page nobody may touch */
static void *edge(size_t n)
{
    size_t room = (n + 4095) / 4096 * 4096;
    uint8_t *at = VirtualAlloc(NULL, room + 4096, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
    DWORD old;
    if (!at || !VirtualProtect(at + room, 4096, PAGE_NOACCESS, &old)) exit(3);
    return at + room - n;
}
#define EDGE(T, n) T *n = edge(sizeof(T))

int main(int argc, char **argv)
{
    time_t end = time(NULL) + (argc > 1 ? atoi(argv[1]) : 10);
    unsigned long long tried = 0, taken = 0;
    EDGE(SBC_SETTINGS, set); EDGE(SBC_PROFILE, f); EDGE(SBC_CONTROLS, c); EDGE(SBC_PANEL, p); EDGE(SBC_MAPPER, w); EDGE(SBC_GUEST, g);
    EDGE(SBC_COMBO_WATCH, combo); EDGE(SBC_STATE, s); EDGE(SBC_REPORTS, r); SBC_AXIS_CAL *cal = edge(sizeof(SBC_AXIS_CAL) * SBC_AXIS_COUNT);
    uint8_t *raw = edge(SBC_USB_IN_LEN), *out = edge(SBC_USB_OUT_LEN), *d = edge(SBC_HID_DESCRIPTOR_MAX), *full = edge(SBC_HID_FEATURE_MAX), *last = (uint8_t *)edge(SBC_HID_FEATURE_MAX) + SBC_HID_FEATURE_MAX;
    sbc_settings_defaults(set); sbc_profile_defaults(f); sbc_controls_defaults(c); sbc_cal_defaults(cal); sbc_panel_init(p, 1);
    while (time(NULL) < end) {
        int round;
        for (round = 0; round < 2000; round++) {
            unsigned kind = rnd(10), i, ok = 0;
            uint8_t flags;
            size_t len = rnd(4) ? SBC_HID_FEATURE_MAX : rnd(SBC_HID_FEATURE_MAX + 1);
            uint8_t *in = last - len;
            memset(full, 0, SBC_HID_FEATURE_MAX);
            /* Start from what is there now, or it would hardly ever be accepted. */
            switch (kind) {
            case 0: sbc_settings_encode(full, set, 0); break;
            case 1: sbc_profile_encode(full, f, 0); break;
            case 2: sbc_map_encode(full, &c->map, 0); break;
            case 3: sbc_layer_encode(full, &c->layer, 0); break;
            case 4: sbc_macros_encode(full, &c->macros, 0); break;
            case 5: sbc_curves_encode(full, c->curve, 0); break;
            case 6: sbc_show_encode(full, &f->show, 0); break;
            case 7: sbc_cal_encode(full, cal, 0); break;
            default: for (i = 0; i < 64; i++) full[i] = (uint8_t)rnd(256); full[0] = kind == 8 ? SBC_HID_ID_LIGHT : SBC_HID_ID_PLAY;
            }
            for (i = rnd(6); i; i--) full[1 + rnd(rnd(2) ? 24 : SBC_HID_FEATURE_MAX - 1)] = (uint8_t)(rnd(2) ? rnd(256) : rnd(20));
            memcpy(in, full, len);
            switch (kind) {
            case 0: ok = sbc_settings_decode(in, len, set, &flags); f->aim = set->aim; break;
            case 1: ok = sbc_profile_upgrade(in, len, f) || sbc_profile_decode(in, len, f, &flags); break;
            case 2: ok = sbc_map_decode(in, len, &c->map, &flags); break;
            case 3: ok = sbc_layer_decode(in, len, &c->layer, &flags); break;
            case 4: ok = sbc_macros_decode(in, len, &c->macros, &flags); break;
            case 5: ok = sbc_curves_decode(in, len, c->curve, &flags); break;
            case 6: ok = sbc_show_decode(in, len, &f->show, &flags); break;
            case 7: ok = sbc_cal_decode(in, len, cal, &flags); break;
            case 8: ok = sbc_guest_light(g, in, len); break;
            case 9: ok = sbc_guest_play(g, in, len); break;
            }
            tried++; taken += ok != 0;
            if (ok && kind >= 2 && kind <= 4) memset(w, 0, sizeof(*w)); /* as the driver does */
            if (ok && !rnd(20)) sbc_panel_init(p, set->startup);
            for (i = 0; i < 12; i++) {
                static SBC_GUARD guard;
                static int crowded;
                unsigned k;
                size_t n = rnd(50) ? SBC_USB_IN_LEN : rnd(SBC_USB_IN_LEN);
                for (k = 0; k < SBC_USB_IN_LEN; k++) raw[k] = (uint8_t)rnd(256);
                raw[0] = 0; raw[1] = 0x1A;
                if (!sbc_parse(raw, n, s)) continue;
                sbc_map_run(w, c, s, cal, r);
                s->modes = w->modes;
                sbc_aim(s, cal, set->aim.dead, p->aim);
                sbc_panel_feed(p, f, s);
                if (!rnd(200)) sbc_panel_preview(p, s);
                sbc_guest_tick(g);
                sbc_out_init(out); sbc_out_auto(out, s, p, f, set); sbc_guest_lamps(g, f, out);
                sbc_combo_feed(combo, set->combo, s->buttons); sbc_combo_lamps(combo, set->combo, out);
                sbc_out_guard(&guard, out, sbc_guest_holds(g) | s->buttons >> SBC_BTN_EJECT, sbc_out_kind(p, f, set, g));
                for (k = SBC_LAMP_FIRST, n = 0; k <= SBC_LAMP_LAST; k++) n += (out[k / 2] >> (4 * (k % 2)) & 15) != 0;
                crowded = n > SBC_LAMP_SHOW ? crowded + 1 : 0;
                if (crowded > SBC_FLASH_LONGEST) { printf("too many lamps at once\n"); return 1; }
                if (sbc_hid_descriptor(d, sbc_map_devices(c)) > SBC_HID_DESCRIPTOR_MAX) { printf("the descriptor is too long\n"); return 1; }
            }
        }
    }
    printf("%llu reports tried, %llu taken, nothing read or written where it should not be\n", tried, taken);
    return taken < tried / 20; /* or it tested nothing */
}
