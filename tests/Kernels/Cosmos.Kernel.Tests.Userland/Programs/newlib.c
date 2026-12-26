// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/time.h>
#include <time.h>
#include <unistd.h>

static int initialized;
static int exiting;

__attribute__((constructor))
static void check_startup(void)
{
    const char *value = getenv("COSMOS_NEWLIB_TEST");
    initialized = value != NULL && strcmp(value, "ready") == 0;
}

static void mark_exit(void)
{
    exiting = 1;
}

static int check_read(const char *path)
{
    static const char expected[] = "Cosmos file\n";
    char buffer[sizeof(expected)];
    int fd = open(path, O_RDONLY);
    if (fd < 0 || close(fd) != 0)
        return 20;

    FILE *file = fopen(path, "rb");
    if (file == NULL)
        return 21;
    if (fread(buffer, 1, sizeof(buffer), file) != sizeof(expected) - 1 ||
        !feof(file) || ferror(file) || memcmp(buffer, expected, sizeof(expected) - 1) != 0)
        return 22;
    if (fseek(file, -1, SEEK_END) != 0 || feof(file) ||
        ftell(file) != (long)sizeof(expected) - 2 || fgetc(file) != '\n' || fclose(file) != 0)
        return 23;

    if (fopen(path, "r+") != NULL || errno != EROFS)
        return 24;
    if (fopen("/programs/missing.txt", "rb") != NULL || errno != ENOENT)
        return 25;
    if (fopen(path, "ab") != NULL || errno != EROFS)
        return 26;
    return 0;
}

static int check_write(const char *path)
{
    static const char original[] = "original";
    FILE *file = fopen(path, "w+x");
    if (file == NULL)
        return 30;
    if (open(path, O_WRONLY | O_CREAT | O_EXCL, 0600) != -1 || errno != EEXIST)
        return 31;
    if (fwrite(original, 1, sizeof(original) - 1, file) != sizeof(original) - 1 ||
        fclose(file) != 0)
        return 32;

    file = fopen(path, "w+");
    if (file == NULL || fputs("new", file) == EOF || fseek(file, 0, SEEK_SET) != 0)
        return 33;
    char buffer[sizeof(original)];
    if (fread(buffer, 1, sizeof(buffer), file) != 3 || !feof(file) || ferror(file) ||
        memcmp(buffer, "new", 3) != 0 || fclose(file) != 0)
        return 34;

    int first = open(path, O_WRONLY | O_TRUNC | O_APPEND);
    int second = open(path, O_WRONLY | O_APPEND);
    if (first < 0 || second < 0 || write(first, "a", 1) != 1 ||
        write(second, "b", 1) != 1 || lseek(first, 0, SEEK_SET) != 0 ||
        write(first, "c", 1) != 1 || close(second) != 0 || close(first) != 0)
        return 35;
    file = fopen(path, "rb");
    if (file == NULL || fread(buffer, 1, sizeof(buffer), file) != 3 ||
        memcmp(buffer, "abc", 3) != 0 || fclose(file) != 0)
        return 36;
    return 0;
}

// Observe Newlib's normal stdout write hook during exit. Newlib's stream
// walker skips descriptor-less streams, so a cookie stream cannot test this.
static _READ_WRITE_RETURN_TYPE check_flush(struct _reent *reent, void *cookie,
    const char *data, _READ_WRITE_BUFSIZE_TYPE length)
{
    (void)reent;
    (void)cookie;
    static const char expected[] = "Newlib fixture: console\n";
    if (!exiting || length != sizeof(expected) - 1 || memcmp(data, expected, length) != 0)
        _Exit(11);
    _Exit(write(STDOUT_FILENO, data, length) == length ? 37 : 12);
}

int main(int argc, char **argv)
{
    if (!initialized || argc != 3 || argv[3] != NULL)
        return 1;
    if (strcmp(argv[1], "write") == 0)
        return check_write(argv[2]);
    if (strcmp(argv[1], "console") != 0)
        return 1;

    errno = 0;
    if (write(-1, "?", 1) != -1 || errno != EBADF)
        return 2;
    int file_status = check_read(argv[2]);
    if (file_status != 0)
        return file_status;

    struct timeval wall_clock;
    if (gettimeofday(&wall_clock, NULL) != 0 ||
        wall_clock.tv_sec < 1700000000 ||
        wall_clock.tv_usec < 0 || wall_clock.tv_usec >= 1000000 ||
        time(NULL) < wall_clock.tv_sec)
        return 3;

    char *text = malloc(32);
    if (text == NULL)
        return 4;
    static char buffer[128];
    if (setvbuf(stdout, buffer, _IOFBF, sizeof(buffer)) != 0)
        return 8;
    stdout->_write = check_flush;
    strcpy(text, argv[1]);
    int printed = printf("Newlib fixture: %s\n", text);
    free(text);
    if (printed < 0)
        return 5;

    errno = 0;
    // Call the real allocator even though the returned storage is unused.
    void *(*volatile allocate)(size_t) = malloc;
    void *oversized = allocate(2 * 1024 * 1024);
    if (oversized != NULL || errno != ENOMEM)
        return 6;
    unsigned char *zeroed = calloc(8, 1);
    const volatile unsigned char *bytes = zeroed;
    if (zeroed == NULL || bytes[0] != 0 || bytes[7] != 0)
        return 7;
    free(zeroed);

    if (atexit(mark_exit) != 0)
        return 9;
    return 10;
}
