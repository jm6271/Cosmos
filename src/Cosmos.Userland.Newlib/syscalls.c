// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <signal.h>
#include <stdarg.h>
#include <stdint.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <unistd.h>

#include "cosmos_syscalls.h"

// Newlib's default _r hooks copy the platform errno into the caller's
// reentrancy state on failure. Its public errno macro reads that state.
#undef errno
extern int errno;

static int fail_syscall(int64_t result)
{
    switch (result) {
        case -2: errno = ENOENT; break;
        case -5: errno = EIO; break;
        case -9: errno = EBADF; break;
        case -11: errno = EAGAIN; break;
        case -12: errno = ENOMEM; break;
        case -14: errno = EFAULT; break;
        case -17: errno = EEXIST; break;
        case -21: errno = EISDIR; break;
        case -22: errno = EINVAL; break;
        case -24: errno = EMFILE; break;
        case -29: errno = ESPIPE; break;
        case -30: errno = EROFS; break;
        case -36: errno = ENAMETOOLONG; break;
        case -38: errno = ENOSYS; break;
        case -75: errno = EOVERFLOW; break;
        default: errno = EIO; break;
    }
    return -1;
}

_Noreturn void _exit(int status)
{
    cosmos_exit(status);
    __builtin_trap();
}

_READ_WRITE_RETURN_TYPE _write(int fd, const void *buffer, size_t count)
{
    if (count > INT_MAX)
        count = INT_MAX;
    int64_t result = cosmos_write(fd, buffer, count);
    return result < 0 ? fail_syscall(result) : result;
}

_READ_WRITE_RETURN_TYPE _read(int fd, void *buffer, size_t count)
{
    if (count > INT_MAX)
        count = INT_MAX;
    int64_t result = cosmos_read(fd, buffer, count);
    return result < 0 ? fail_syscall(result) : result;
}

int _close(int fd)
{
    int64_t result = cosmos_close(fd);
    return result < 0 ? fail_syscall(result) : 0;
}

_off_t _lseek(int fd, _off_t offset, int origin)
{
    int64_t result = cosmos_seek(fd, offset, origin);
    return result < 0 ? fail_syscall(result) : result;
}

int _gettimeofday(struct timeval *time, void *timezone)
{
    (void)timezone;
    if (time == NULL) {
        errno = EFAULT;
        return -1;
    }

    int64_t microseconds = cosmos_get_wall_clock();
    if (microseconds < 0)
        return fail_syscall(microseconds);

    enum { MicrosecondsPerSecond = 1000000 };
    time->tv_sec = microseconds / MicrosecondsPerSecond;
    time->tv_usec = microseconds % MicrosecondsPerSecond;
    return 0;
}

void *_sbrk(ptrdiff_t increment)
{
    // Cosmos commits the pages when it maps the arena. Keep it bounded and
    // allocate it lazily, so a program without a heap does not pay for it.
    enum { HeapSize = 1024 * 1024, ReadWrite = 3 };
    static unsigned char *heap;
    static ptrdiff_t used;

    if (increment < -used || increment > HeapSize - used) {
        errno = ENOMEM;
        return (void *)-1;
    }
    if (heap == NULL) {
        int64_t result = cosmos_mmap(HeapSize, ReadWrite);
        if (result < 0) {
            fail_syscall(result);
            return (void *)-1;
        }
        heap = (unsigned char *)(uintptr_t)result;
    }

    void *previous = heap + used;
    used += increment;
    return previous;
}

int _open(const char *path, int flags, ...)
{
    enum {
        MaxPathBytes = 4096,
        CosmosWriteOnly = 1,
        CosmosReadWrite = 2,
        CosmosCreate = 0x40,
        CosmosExclusive = 0x80,
        CosmosTruncate = 0x200,
        CosmosAppend = 0x400,
        CosmosPermissionMask = 0777,
    };
    if (path == NULL) {
        errno = EFAULT;
        return -1;
    }
#ifdef O_BINARY
    // Some Newlib targets add this flag for "b" modes. Cosmos always uses bytes.
    flags &= ~O_BINARY;
#endif
    if ((flags & ~(O_ACCMODE | O_CREAT | O_EXCL | O_TRUNC | O_APPEND)) != 0) {
        errno = ENOTSUP;
        return -1;
    }

    uint64_t cosmos_flags;
    switch (flags & O_ACCMODE) {
        case O_RDONLY: cosmos_flags = 0; break;
        case O_WRONLY: cosmos_flags = CosmosWriteOnly; break;
        case O_RDWR: cosmos_flags = CosmosReadWrite; break;
        default: errno = EINVAL; return -1;
    }

    uint64_t mode = 0;
    if (flags & O_CREAT) {
        va_list args;
        va_start(args, flags);
        mode = va_arg(args, int) & CosmosPermissionMask;
        va_end(args);
        cosmos_flags |= CosmosCreate;
    }
    if (flags & O_EXCL)
        cosmos_flags |= CosmosExclusive;
    if (flags & O_TRUNC)
        cosmos_flags |= CosmosTruncate;
    if (flags & O_APPEND)
        cosmos_flags |= CosmosAppend;

    size_t length = strnlen(path, MaxPathBytes + 1);
    int64_t result = cosmos_open(path, length, cosmos_flags, mode);
    return result < 0 ? fail_syscall(result) : (int)result;
}

// Newlib can buffer streams without descriptor metadata.
int _fstat(int fd, struct stat *status)
{
    (void)fd;
    (void)status;
    errno = ENOSYS;
    return -1;
}

int _isatty(int fd)
{
    (void)fd;
    errno = ENOSYS;
    return 0;
}

pid_t _getpid(void)
{
    errno = ENOSYS;
    return -1;
}

int _kill(pid_t pid, int signal)
{
    (void)pid;
    (void)signal;
    errno = ENOSYS;
    return -1;
}
