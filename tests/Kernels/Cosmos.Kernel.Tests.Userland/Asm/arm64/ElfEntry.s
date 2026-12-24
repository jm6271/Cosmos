.text
.balign 4

.global _test_elf_entry_code
_test_elf_entry_code:
    adr x2, .Lentry
    str x2, [x0]
    adr x3, .Lend
    sub x3, x3, x2
    str x3, [x1]
    ret

.Lentry:
    movz x9, #0x1080
    movk x9, #0x40, lsl #16
    mov x10, sp
    str x10, [x9]              // Publish the initial stack pointer for the test.
    movz x8, #1, lsl #16
    movk x8, #2                // pause
    svc #0
    mov x0, #37
    mov x8, #0                 // exit
    svc #0
    udf #0
.Lend:
