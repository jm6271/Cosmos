// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

    .text
    .p2align 2
    .global _test_userland_fixtures
_test_userland_fixtures:
#if defined(__x86_64__)
    lea .Lfixtures(%rip), %rax
#else
    adrp x0, .Lfixtures
    add x0, x0, :lo12:.Lfixtures
#endif
    ret

    .section .rodata
    .p2align 3
.Lfixtures:
    .quad .Lhello, .Lhello_end - .Lhello
    .quad .Lfault, .Lfault_end - .Lfault
#ifdef COSMOS_TEST_NEWLIB
    .quad .Lnewlib, .Lnewlib_end - .Lnewlib
#endif
.Lhello:
    .incbin "hello.elf"
.Lhello_end:
.Lfault:
    .incbin "fault.elf"
.Lfault_end:
#ifdef COSMOS_TEST_NEWLIB
.Lnewlib:
    .incbin "newlib.elf"
.Lnewlib_end:
#endif
