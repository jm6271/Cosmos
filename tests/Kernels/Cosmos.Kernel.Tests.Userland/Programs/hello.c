// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

#include "cosmos_syscalls.h"

#if defined(__x86_64__)
// The ELF entry stack is 16-byte aligned and has no C caller's return address.
__attribute__((force_align_arg_pointer))
#endif
_Noreturn void _start(void)
{
    static const char message[] = "Hello from userland!\n";
    int64_t written = cosmos_write(1, message, sizeof(message) - 1);
    cosmos_exit(written == (int64_t)(sizeof(message) - 1) ? 0 : 1);
    __builtin_trap();
}
