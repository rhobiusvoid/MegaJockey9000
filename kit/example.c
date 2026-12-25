/* Builds with: cl example.c */
#include <stdio.h>
#include "megajockey.h"

int main(void)
{
    HANDLE panel = mj_open();
    int n;
    if (panel == INVALID_HANDLE_VALUE) { printf("No Mega Jockey 9000 with driver 0.5 or later was found.\n"); return 1; }
    for (n = 1; n <= 5; n++) { mj_light(panel, MJ_COMM(n), 15, MJ_STEADY, 15); Sleep(300); }
    mj_light(panel, MJ_MAIN_WEAPON_CONTROL | MJ_SUB_WEAPON_CONTROL, 15, MJ_BLINK, 20);
    n = mj_play(panel, MJ_AMMO, 20);
    mj_close(panel);
    return n ? 0 : 1;
}
