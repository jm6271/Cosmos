.text
.balign 4

.global _test_syscall_code
_test_syscall_code:
    adr x3, .Lprogram
    str x3, [x0]
    adr x4, .Lend
    sub x4, x4, x3
    str x4, [x1]
    adr x4, .Lchild
    sub x4, x4, x3
    str x4, [x2]
    ret

// X0 points at the call count, followed by 64-byte syscall records.
.Lprogram:
    ldr x20, [x0]
    add x19, x0, #8
.Lcall:
    ldp x8, x0, [x19]
    ldp x1, x2, [x19, #16]
    ldp x3, x4, [x19, #32]
    ldr x5, [x19, #48]
    mov x21, #0xa0000000
    fmov d0, x21
    msr nzcv, x21
    svc #0
    mrs x9, nzcv
    cmp x9, x21
    b.ne .Lbad
    fmov x9, d0
    cmp x9, x21
    b.ne .Lbad
    ldr x9, [x19]
    cmp x9, x8
    b.ne .Lbad
    ldp x9, x10, [x19, #16]
    cmp x9, x1
    b.ne .Lbad
    cmp x10, x2
    b.ne .Lbad
    ldp x9, x10, [x19, #32]
    cmp x9, x3
    b.ne .Lbad
    cmp x10, x4
    b.ne .Lbad
    ldr x9, [x19, #48]
    cmp x9, x5
    b.ne .Lbad
    str x0, [x19, #56]
    add x19, x19, #64
    subs x20, x20, #1
    b.ne .Lcall
.Lbad:
    udf #0

.Lchild:
    mov x8, #9                // sleep
    ldr x0, [x0, #8]
    svc #0
    mov x8, #11               // thread_exit
    mov x0, #23
    svc #0
    udf #0
.Lend:
