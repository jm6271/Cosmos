.intel_syntax noprefix
.text

.global _test_user_access_labels
_test_user_access_labels:
    lea rax, [rip + _test_user_access_read]
    mov [rdi], rax
    lea rax, [rip + .Lfault]
    mov [rsi], rax
    ret

.global _test_user_access_read
_test_user_access_read:
    movzx eax, byte ptr [rdi]
    ret
.Lfault:
    mov eax, -1
    ret
