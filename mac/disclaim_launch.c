// 게임을 "스스로 책임지는 프로세스"로 띄우는 런처.
// macOS 권한(손쉬운 사용·입력 모니터링)은 보통 게임을 띄운 앱(Steam, 터미널 등)에게 묻는다.
// 책임을 내려놓고(disclaim) 띄우면 게임 앱 자신의 권한이 적용된다.
//
// 사용: disclaim_launch <arch> <DYLD_LIBRARY_PATH> <DYLD_INSERT_LIBRARIES> <실행 파일> [인자...]
//   arch: x86_64 또는 arm64
// DYLD_* 값은 인자로 받아 자식에게만 넘긴다(이 런처 자신에는 주입되지 않게).
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <signal.h>
#include <sys/wait.h>
#include <mach/machine.h>

extern char **environ;
// libsystem에 있는 비공개 함수(Chromium·iTerm2 등이 같은 방식으로 씀)
int responsibility_spawnattrs_setdisclaim(posix_spawnattr_t *attrs, int disclaim);

static pid_t child = 0;
static void forward(int sig) { if (child > 0) kill(child, sig); }

int main(int argc, char **argv) {
    if (argc < 5) {
        fprintf(stderr, "usage: %s <x86_64|arm64> <DYLD_LIBRARY_PATH> <DYLD_INSERT_LIBRARIES> <exe> [args...]\n", argv[0]);
        return 2;
    }
    setenv("DYLD_LIBRARY_PATH", argv[2], 1);
    setenv("DYLD_INSERT_LIBRARIES", argv[3], 1);

    posix_spawnattr_t attr;
    posix_spawnattr_init(&attr);
    responsibility_spawnattrs_setdisclaim(&attr, 1);
    cpu_type_t cpu = strcmp(argv[1], "arm64") == 0 ? CPU_TYPE_ARM64 : CPU_TYPE_X86_64;
    size_t done = 0;
    posix_spawnattr_setbinpref_np(&attr, 1, &cpu, &done);

    int err = posix_spawn(&child, argv[4], NULL, &attr, argv + 4, environ);
    posix_spawnattr_destroy(&attr);
    if (err != 0) { fprintf(stderr, "posix_spawn failed: %s\n", strerror(err)); return 1; }

    // Steam이 게임 종료를 알 수 있게 끝날 때까지 기다리고, 종료 신호는 게임에 넘긴다
    signal(SIGTERM, forward); signal(SIGINT, forward); signal(SIGHUP, forward);
    int status = 0;
    while (waitpid(child, &status, 0) < 0) { }
    return WIFEXITED(status) ? WEXITSTATUS(status) : 1;
}
