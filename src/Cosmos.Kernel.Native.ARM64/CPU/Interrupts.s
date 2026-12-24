// ARM64 Exception Vector Table
// Follows same pattern as x64 Interrupts.s

.global _native_arm64_exception_vectors
.global _native_arm64_init_exception_vectors

.extern __managed__irq

// Boot CPU's EL1t exception stack. Scheduled EL1h and EL0 threads take their
// exceptions on their own kernel stacks.
.section .bss
.balign 16
boot_exception_stack:
    .space 65536
boot_exception_stack_top:

// ============================================================================
// Exception Vector Table - must be 2KB aligned for VBAR_EL1
// Each entry is 0x80 (128) bytes
// ============================================================================
.section .text
.balign 0x800
_native_arm64_exception_vectors:

// Current EL with SP0 (4 vectors)
// Each vector saves x0 first, then sets interrupt type
.balign 0x80
    stp     x0, x1, [sp, #-16]! // Save x0, x1 to stack (we'll restore x1 in common)
    mov     x0, #0              // interrupt = SYNC (0)
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #1              // interrupt = IRQ (1)
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #2              // interrupt = FIQ (2)
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #3              // interrupt = SERROR (3)
    b       __exception_common

// Current EL with SPx (kernel mode - this is what we use)
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #0
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #1
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #2
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #3
    b       __exception_common

// Lower EL using AArch64
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #0
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #1
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #2
    b       __exception_common
.balign 0x80
    stp     x0, x1, [sp, #-16]!
    mov     x0, #3
    b       __exception_common

// Lower EL using AArch32 (not supported)
.balign 0x80
    b       .
.balign 0x80
    b       .
.balign 0x80
    b       .
.balign 0x80
    b       .

// ============================================================================
// Common exception handler
// On entry: x0 = interrupt type (0-3)
// Must build IRQContext struct matching C# layout:
//   x0-x30, sp, elr, spsr, interrupt, cpu_flags, far
//   Total: 37 fields × 8 = 296 bytes
// ============================================================================
__exception_common:
    // On entry: x0 = interrupt type, original x0/x1 saved at [sp] by vector entry
    
    // Allocate stack for NEON registers Q0-Q31 (32 * 16 = 512 bytes)
    // Plus IRQContext (296 bytes) and TPIDR_EL0/FPCR/FPSR (24 bytes).
    sub     sp, sp, #832

    // Save caller-saved registers that we need to use/clobber IMMEDIATELY
    // We use SP offsets because x10 is not set up yet
    str     x9, [sp, #584]      // x9 at offset 512 + 72
    str     x10, [sp, #592]     // x10 at offset 512 + 80
    str     x11, [sp, #600]     // x11 at offset 512 + 88
    str     x12, [sp, #608]     // x12 at offset 512 + 96

    // Now we can use x9, x10, x11, x12 safely

    // Save interrupt type in x9 (callee-saved)
    mov     x9, x0

    // Load original x0, x1 from where vector entry saved them
    // They are at sp + 832
    // ldp has a limited range (-512 to 504), so use two ldr instead
    ldr     x11, [sp, #832]          // x11 = original x0
    ldr     x12, [sp, #840]          // x12 = original x1

    // Save NEON/SIMD registers Q0-Q31 at bottom of stack (offsets 0-511)
    stp     q0, q1, [sp, #0]
    stp     q2, q3, [sp, #32]
    stp     q4, q5, [sp, #64]
    stp     q6, q7, [sp, #96]
    stp     q8, q9, [sp, #128]
    stp     q10, q11, [sp, #160]
    stp     q12, q13, [sp, #192]
    stp     q14, q15, [sp, #224]
    stp     q16, q17, [sp, #256]
    stp     q18, q19, [sp, #288]
    stp     q20, q21, [sp, #320]
    stp     q22, q23, [sp, #352]
    stp     q24, q25, [sp, #384]
    stp     q26, q27, [sp, #416]
    stp     q28, q29, [sp, #448]
    stp     q30, q31, [sp, #480]

    // IRQContext starts at offset 512
    // Use x10 as base pointer for GPR save area (ldp/stp limit is -512 to 504)
    add     x10, sp, #512

    // Save x0-x30 using x10 as base (offsets 0-240 relative to x10)
    // x11 has original x0, x12 has original x1
    str     x11, [x10, #0]          // x0 (original) at offset 0
    str     x12, [x10, #8]          // x1 (original) at offset 8
    stp     x2, x3, [x10, #16]      // x2,x3 at offset 16,24
    stp     x4, x5, [x10, #32]      // x4,x5 at offset 32,40
    stp     x6, x7, [x10, #48]      // x6,x7 at offset 48,56
    
    // Save x8. x9 is already saved (original) so don't overwrite it!
    str     x8, [x10, #64]          // x8 at offset 64
    
    // x10, x11, x12 are already saved (original). Do NOT overwrite them with xzr!
    
    stp     x13, x14, [x10, #104]   // x13,x14 at offset 104,112
    stp     x15, x16, [x10, #120]   // x15,x16 at offset 120,128
    stp     x17, x18, [x10, #136]   // x17,x18 at offset 136,144
    stp     x19, x20, [x10, #152]   // x19,x20 at offset 152,160
    stp     x21, x22, [x10, #168]   // x21,x22 at offset 168,176
    stp     x23, x24, [x10, #184]   // x23,x24 at offset 184,192
    stp     x25, x26, [x10, #200]   // x25,x26 at offset 200,208
    stp     x27, x28, [x10, #216]   // x27,x28 at offset 216,224
    stp     x29, x30, [x10, #232]   // x29,x30 at offset 232,240

    // Save sp (original sp before we modified it)
    // The frame and the vector's scratch pair together occupy 848 bytes.
    // EL1t (boot) and EL0t both ran on SP_EL0. Their frames sit on SP_EL1.
    mrs     x0, spsr_el1
    tst     x0, #1
    add     x0, sp, #848
    b.ne    1f
    mrs     x0, sp_el0
1:
    str     x0, [x10, #248]         // sp at offset 248

    // Save elr_el1 (exception return address)
    mrs     x0, elr_el1
    str     x0, [x10, #256]         // elr at offset 256

    // Save spsr_el1
    mrs     x0, spsr_el1
    str     x0, [x10, #264]         // spsr at offset 264

    // Save interrupt type
    str     x9, [x10, #272]         // interrupt at offset 272

    // Save esr_el1 as cpu_flags
    mrs     x0, esr_el1
    str     x0, [x10, #280]         // cpu_flags at offset 280

    // Save far_el1 (fault address register)
    mrs     x0, far_el1
    str     x0, [x10, #288]         // far at offset 288

    mrs     x0, tpidr_el0
    str     x0, [sp, #808]
    mrs     x0, fpcr
    str     x0, [sp, #816]
    mrs     x0, fpsr
    str     x0, [sp, #824]
    msr     tpidr_el0, xzr
    msr     fpcr, xzr
    msr     fpsr, xzr

    // Call managed handler: __managed__irq(IRQContext* ctx)
    mov     x0, x10
    bl      __managed__irq

    // =====================================================
    // CHECK FOR CONTEXT SWITCH
    // =====================================================
    adrp    x11, _context_switch_target_sp
    add     x11, x11, :lo12:_context_switch_target_sp
    ldr     x12, [x11]
    cbz     x12, __restore_context    // No context switch requested

    // Context switch requested - clear the flag
    str     xzr, [x11]

    // Save the is_new_thread flag (we need it after stack switch)
    adrp    x11, _context_switch_is_new_thread
    add     x11, x11, :lo12:_context_switch_is_new_thread
    ldr     x13, [x11]
    str     xzr, [x11]               // Clear the flag

    // Save is_new_thread to temp location
    adrp    x11, _temp_is_new_thread
    add     x11, x11, :lo12:_temp_is_new_thread
    str     x13, [x11]

    // Switch to new context's stack
    // x12 = new SP (points to start of saved context)
    mov     sp, x12

__restore_context:
    // Restore using sp as base (context is at sp)
    // NEON registers are at [sp+0..511]
    // IRQContext is at [sp+512..807]

    // Calculate base pointer for IRQContext
    add     x10, sp, #512

    // Load is_new_thread flag to check exit path
    adrp    x11, _temp_is_new_thread
    add     x11, x11, :lo12:_temp_is_new_thread
    ldr     x13, [x11]

    // Check if this is a new thread
    cbnz    x13, __new_thread_start

    // =====================================================
    // RETURN TO AN INTERRUPTED THREAD OR ENTER EL0 FOR THE FIRST TIME
    // =====================================================
    // Restore elr_el1 and spsr_el1
    ldr     x0, [x10, #256]
    msr     elr_el1, x0
    ldr     x0, [x10, #264]
    msr     spsr_el1, x0
    tbnz    x0, #0, 2f
    ldr     x0, [x10, #248]
    msr     sp_el0, x0
2:
    ldr     x0, [sp, #808]
    msr     tpidr_el0, x0
    ldr     x0, [sp, #816]
    msr     fpcr, x0
    ldr     x0, [sp, #824]
    msr     fpsr, x0

    // Restore x1-x30 (skip x0 and x10, we'll restore x0 last, x10 is scratch)
    ldr     x1, [x10, #8]
    ldp     x2, x3, [x10, #16]
    ldp     x4, x5, [x10, #32]
    ldp     x6, x7, [x10, #48]
    ldp     x8, x9, [x10, #64]
    // Skip x10 restore (it's our base pointer) - we restore it LAST
    ldp     x11, x12, [x10, #88]
    ldp     x13, x14, [x10, #104]
    ldp     x15, x16, [x10, #120]
    ldp     x17, x18, [x10, #136]
    ldp     x19, x20, [x10, #152]
    ldp     x21, x22, [x10, #168]
    ldp     x23, x24, [x10, #184]
    ldp     x25, x26, [x10, #200]
    ldp     x27, x28, [x10, #216]
    ldp     x29, x30, [x10, #232]

    // Restore x0 last
    ldr     x0, [x10, #0]

    // Restore NEON/SIMD registers Q0-Q31
    ldp     q0, q1, [sp, #0]
    ldp     q2, q3, [sp, #32]
    ldp     q4, q5, [sp, #64]
    ldp     q6, q7, [sp, #96]
    ldp     q8, q9, [sp, #128]
    ldp     q10, q11, [sp, #160]
    ldp     q12, q13, [sp, #192]
    ldp     q14, q15, [sp, #224]
    ldp     q16, q17, [sp, #256]
    ldp     q18, q19, [sp, #288]
    ldp     q20, q21, [sp, #320]
    ldp     q22, q23, [sp, #352]
    ldp     q24, q25, [sp, #384]
    ldp     q26, q27, [sp, #416]
    ldp     q28, q29, [sp, #448]
    ldp     q30, q31, [sp, #480]

    // Restore x10 (which was used as base pointer)
    ldr     x10, [sp, #592]

    // For EL0 this leaves SP_EL1 at the incoming thread's kernel stack top.
    add     sp, sp, #848

    eret

__new_thread_start:
    // =====================================================
    // NEW THREAD - load SP from context and branch to entry
    // =====================================================
    // Clear the temp flag
    adrp    x11, _temp_is_new_thread
    add     x11, x11, :lo12:_temp_is_new_thread
    str     xzr, [x11]

    // ThreadContext layout (at sp+512):
    //   x0 at offset 0
    //   ...
    //   x30 at offset 240
    //   sp at offset 248 (this is the thread's stack pointer)
    //   elr at offset 256 (this is the entry point)
    //   spsr at offset 264

    // Load the entry point (ELR)
    ldr     x11, [x10, #256]

    // Load the thread's stack pointer
    ldr     x12, [x10, #248]

    // Load SPSR for the new thread
    ldr     x13, [x10, #264]
    msr     spsr_el1, x13

    // Load x0 (first argument for the thread function)
    ldr     x0, [x10, #0]

    // Restore NEON/SIMD registers for the new thread
    ldp     q0, q1, [sp, #0]
    ldp     q2, q3, [sp, #32]
    ldp     q4, q5, [sp, #64]
    ldp     q6, q7, [sp, #96]
    ldp     q8, q9, [sp, #128]
    ldp     q10, q11, [sp, #160]
    ldp     q12, q13, [sp, #192]
    ldp     q14, q15, [sp, #224]
    ldp     q16, q17, [sp, #256]
    ldp     q18, q19, [sp, #288]
    ldp     q20, q21, [sp, #320]
    ldp     q22, q23, [sp, #352]
    ldp     q24, q25, [sp, #384]
    ldp     q26, q27, [sp, #416]
    ldp     q28, q29, [sp, #448]
    ldp     q30, q31, [sp, #480]

    // Set up the new thread's stack pointer
    mov     sp, x12

    // Clear frame pointer for new thread
    mov     x29, #0
    mov     x30, #0

    // Enable interrupts (clear DAIF.I and DAIF.F)
    msr     daifclr, #3

    // Branch to the entry point
    br      x11

// ============================================================================
// Initialize exception vectors - set VBAR_EL1
// void _native_arm64_init_exception_vectors(void)
// ============================================================================
.balign 4
_native_arm64_init_exception_vectors:
    // Limine enters in EL1t with a high SP_EL0 and may leave SP_EL1 low.
    // Install a kernel-owned SP_EL1 without disturbing the active stack.
    mrs     x1, spsel
    cbnz    x1, 1f
    adrp    x0, boot_exception_stack_top
    add     x0, x0, :lo12:boot_exception_stack_top
    msr     spsel, #1
    mov     sp, x0
    msr     spsel, #0
1:
    adrp    x0, _native_arm64_exception_vectors
    add     x0, x0, :lo12:_native_arm64_exception_vectors
    msr     vbar_el1, x0
    msr     tpidrro_el0, xzr
    // Implementations with PAN automatically protect EL0 mappings on
    // exception entry. The checked copies below use unprivileged accesses.
    mrs     x0, id_aa64mmfr1_el1
    ubfx    x0, x0, #20, #4
    cbz     x0, 2f
    mrs     x0, sctlr_el1
    bic     x0, x0, #(1 << 23) // SPAN
    msr     sctlr_el1, x0
    .arch_extension pan
    msr     pan, #1
2:
    isb
    ret

.global _native_user_copy_labels
_native_user_copy_labels:
    adr     x3, .Lread_user_byte
    str     x3, [x0]
    adr     x3, .Lwrite_user_byte
    str     x3, [x1]
    adr     x3, .Lcopy_user_fault
    str     x3, [x2]
    ret

// x0 = user address, x1 = kernel buffer, x2 = length, w3 = write to user
.global _native_copy_user
_native_copy_user:
    cbnz    w3, .Lcopy_to_user
.Lread_user_byte:
    ldtrb   w4, [x0]
    strb    w4, [x1], #1
    add     x0, x0, #1
    subs    x2, x2, #1
    b.ne    .Lread_user_byte
    mov     w0, #0
    ret
.Lcopy_to_user:
    ldrb    w4, [x1], #1
.Lwrite_user_byte:
    sttrb   w4, [x0]
    add     x0, x0, #1
    subs    x2, x2, #1
    b.ne    .Lcopy_to_user
    mov     w0, #0
    ret
.Lcopy_user_fault:
    mov     w0, #1
    ret

// ============================================================================
// Test interrupt trigger - triggers SVC to test exception handling
// void _native_arm64_test_svc(void)
// ============================================================================
.global _native_arm64_test_svc
.balign 4
_native_arm64_test_svc:
    svc     #0
    ret
