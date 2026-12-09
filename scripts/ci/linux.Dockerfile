# Linux CI image for scripts/ci-local.sh (job `linux`): GTK 4, X11/AT-SPI test
# tools, the .NET SDK pinned by global.json (+ .NET 9 runtime) and the Rust
# toolchain pinned by rust-toolchain.toml. Built for the host architecture, so
# it runs natively on Apple Silicon (linux/arm64) and on x86_64 hosts.
FROM ubuntu:24.04
ARG DOTNET_SDK_VERSION
ARG RUST_VERSION
ENV DEBIAN_FRONTEND=noninteractive \
    DOTNET_ROOT=/usr/share/dotnet \
    DOTNET_NOLOGO=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=true \
    RUSTUP_HOME=/usr/local/rustup \
    CARGO_HOME=/usr/local/cargo \
    PATH=/usr/share/dotnet:/usr/local/cargo/bin:$PATH
RUN apt-get update && apt-get install -y --no-install-recommends \
      ca-certificates curl git rsync build-essential pkg-config python3 \
      libgtk-4-dev xvfb xauth dbus-x11 at-spi2-core python3-pyatspi python3-pil \
      xdotool imagemagick libicu74 \
    && rm -rf /var/lib/apt/lists/*
RUN curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh \
    && bash /tmp/dotnet-install.sh --version "$DOTNET_SDK_VERSION" --install-dir "$DOTNET_ROOT" \
    && bash /tmp/dotnet-install.sh --channel 9.0 --runtime dotnet --install-dir "$DOTNET_ROOT" \
    && rm /tmp/dotnet-install.sh
RUN curl -fsSL https://sh.rustup.rs | sh -s -- -y --profile minimal --default-toolchain "$RUST_VERSION" --no-modify-path \
    && chmod -R a+w "$RUSTUP_HOME" "$CARGO_HOME"
WORKDIR /work
