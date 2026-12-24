// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

#include <stdint.h>
#include <stdlib.h>

extern char **environ;
extern int main(int argc, char **argv, char **envp);
extern void __libc_init_array(void);
extern void __libc_fini_array(void);

// Newlib's ELF array routines can also call these legacy entry points.
void _init(void) {}
void _fini(void) {}

_Noreturn void cosmos_start(uintptr_t *stack)
{
    int argc = (int)stack[0];
    char **argv = (char **)(stack + 1);
    char **envp = argv + argc + 1;
    environ = envp;

    if (atexit(__libc_fini_array) != 0)
        _Exit(EXIT_FAILURE);
    __libc_init_array();
    exit(main(argc, argv, envp));
}
