// Linux capture lifetime guard. Never start a device after losing the recorder.
#include <signal.h>
#include <stdio.h>
#include <string.h>
#include <sys/prctl.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    if (argc < 3 || argv[2][0] != '/') return 125;
    if (prctl(PR_SET_PDEATHSIG, SIGKILL, 0L, 0L, 0L) != 0) return 125;

    // Also cover a parent that exited between fork and prctl.
    char parent[32];
    snprintf(parent, sizeof parent, "%ld", (long)getppid());
    if (strcmp(parent, argv[1]) != 0) return 125;
    execv(argv[2], argv + 2);
    perror("FlyPin capture");
    return 126;
}
