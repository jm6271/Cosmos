// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

    .text
    .p2align 2
    .global _start
    .type _start, %function
_start:
#if defined(__x86_64__)
    xor %ebp, %ebp
    mov %rsp, %rdi
    call cosmos_start
    ud2
#elif defined(__aarch64__)
    mov x0, sp
    bl cosmos_start
    brk #0
#else
#error Unsupported Cosmos userland target
#endif
    .size _start, . - _start
    .section .note.GNU-stack,"",%progbits
