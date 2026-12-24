# Use the base image for .NET development
FROM mcr.microsoft.com/devcontainers/dotnet:11.0-resolute

# Install clang, xorriso, and lld
RUN apt-get update && apt-get install -y \
            ca-certificates \
            coreutils \
            curl \
            clang \
            make \
            patch \
            xz-utils \
            xorriso \
            lld \
            llvm \
            gdb \
            gdb-multiarch \
            qemu-system-x86 \
            qemu-system-arm \
            qemu-utils \
            && apt-get clean

# For HTTPS-inspecting proxies, put the trusted PEM CA in .devcontainer/local-ca.crt.
RUN --mount=type=bind,target=/run/build-context set -eu; \
    if [ -s /run/build-context/local-ca.crt ]; then \
        install -m 0644 /run/build-context/local-ca.crt /usr/local/share/ca-certificates/cosmos-local-ca.crt; \
        update-ca-certificates; \
    fi

# Include the system trust store in Node.js, which runs the VS Code server.
ENV NODE_EXTRA_CA_CERTS=/etc/ssl/certs/ca-certificates.crt

# Ubuntu's compiler-rt package lacks the bare-metal AArch64 builtins Newlib needs.
# Extract only the target library and its license. The library is the same
# for either container host architecture, and no tools from the archive are run.
RUN set -eu; \
    release=ATfE-21.1.1-Linux-x86_64; \
    tmp="$(mktemp -d)"; \
    trap 'rm -rf "$tmp"' EXIT; \
    curl --fail --location --retry 3 \
        "https://github.com/arm/arm-toolchain/releases/download/release-21.1.1-ATfE/$release.tar.xz" \
        -o "$tmp/toolchain.tar.xz"; \
    printf '%s  %s\n' fd7fcc2eb4c88c53b71c45f9c6aa83317d45da5c1b51b0720c66f1ac70151e6e \
        "$tmp/toolchain.tar.xz" | sha256sum -c -; \
    builtins="$release/lib/clang-runtimes/aarch64-none-elf/aarch64a/lib/libclang_rt.builtins.a"; \
    license="$release/third-party-licenses/COMPILER-RT-LICENSE.txt"; \
    tar -xJf "$tmp/toolchain.tar.xz" -C "$tmp" "$builtins" "$license"; \
    clang_builtins="$(clang --target=aarch64-none-elf --rtlib=compiler-rt -print-libgcc-file-name)"; \
    llvm_root="$(dirname "$(dirname "$(dirname "$(clang --print-resource-dir)")")")"; \
    install -D -m 0644 "$tmp/$builtins" "$clang_builtins"; \
    install -D -m 0644 "$tmp/$license" "$llvm_root/share/doc/clang/LICENSE.TXT"
