.text

.global _test_user_access_labels
_test_user_access_labels:
    adr x2, _test_user_access_read
    str x2, [x0]
    adr x2, .Lfault
    str x2, [x1]
    ret

.global _test_user_access_read
_test_user_access_read:
    ldrb w0, [x0]
    ret
.Lfault:
    mov w0, #-1
    ret
