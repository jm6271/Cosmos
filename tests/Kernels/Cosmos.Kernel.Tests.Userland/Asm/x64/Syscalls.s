.intel_syntax noprefix
.text

.global _test_syscall_code
_test_syscall_code:
    lea rax, [rip + .Lprogram]
    mov [rdi], rax
    lea rcx, [rip + .Lend]
    sub rcx, rax
    mov [rsi], rcx
    lea rcx, [rip + .Lchild]
    sub rcx, rax
    mov [rdx], rcx
    ret

// Data starts with the call count, followed by 64-byte records containing
// a number, six arguments and one result. RDI points at the count.
.Lprogram:
    mov r13, [rdi]
    lea r12, [rdi + 8]
.Lcall:
    mov rax, [r12]
    mov rdi, [r12 + 8]
    mov rsi, [r12 + 16]
    mov rdx, [r12 + 24]
    mov r10, [r12 + 32]
    mov r8,  [r12 + 40]
    mov r9,  [r12 + 48]
    mov r14, 0x123456789abcdef0
    movq xmm0, r14
    std
    syscall
.Lreturn:
    pushfq
    pop r15
    cld
    test r15d, (1 << 10)
    jz .Lbad
    movq rbx, xmm0
    cmp rbx, r14
    jne .Lbad
    lea rbx, [rip + .Lreturn]
    cmp rcx, rbx
    jne .Lbad
    cmp rdi, [r12 + 8]
    jne .Lbad
    cmp rsi, [r12 + 16]
    jne .Lbad
    cmp rdx, [r12 + 24]
    jne .Lbad
    cmp r10, [r12 + 32]
    jne .Lbad
    cmp r8, [r12 + 40]
    jne .Lbad
    cmp r9, [r12 + 48]
    jne .Lbad
    mov [r12 + 56], rax
    add r12, 64
    dec r13
    jnz .Lcall
.Lbad:
    ud2

.Lchild:
    mov rax, 9                 // sleep
    mov rdi, [rdi + 8]
    syscall
    mov rax, 11                // thread_exit
    mov rdi, 23
    syscall
    ud2
.Lend:
