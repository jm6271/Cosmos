.intel_syntax noprefix
.text

.global _test_elf_entry_code
_test_elf_entry_code:
    lea rax, [rip + .Lentry]
    mov [rdi], rax
    lea rcx, [rip + .Lend]
    sub rcx, rax
    mov [rsi], rcx
    ret

.Lentry:
    mov [0x401080], rsp         // Publish the initial stack pointer for the test.
    mov eax, 0x10002            // pause
    syscall
    mov edi, 37
    xor eax, eax                // exit
    syscall
    ud2
.Lend:
