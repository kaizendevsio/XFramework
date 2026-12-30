# OPAQUE server primitives are built separately; no Rust toolchain enters runtime images.
FROM rust:1.88.0-bookworm@sha256:4727898c104ecd2e22d780925832502faee9fe4e70581b8572af081370b315a0 AS opaque-native
WORKDIR /opaque
COPY src/Libraries/XFramework.Opaque.Native/Cargo.toml src/Libraries/XFramework.Opaque.Native/Cargo.lock ./
COPY src/Libraries/XFramework.Opaque.Native/src/ src/
RUN cargo build --release --locked

# The call relay's WebRTC data-channel sidecar (Pion, see src/Libraries/Bolt/Bolt.Rtc/sidecar). Only Yap
# ships it; no Go toolchain enters runtime images.
FROM golang:1.25.14-bookworm@sha256:c268a04d59aea0b180ed9946a658cfab9e7b3391dc90eed6e4969ccff98c851f AS bolt-rtc
WORKDIR /bolt-rtc/sidecar
# go.mod replaces pion/sctp with the patched copy in ../third_party (see its PATCHES.md).
COPY src/Libraries/Bolt/Bolt.Rtc/third_party/ ../third_party/
COPY src/Libraries/Bolt/Bolt.Rtc/sidecar/go.mod src/Libraries/Bolt/Bolt.Rtc/sidecar/go.sum ./
RUN go mod download && go mod verify
COPY src/Libraries/Bolt/Bolt.Rtc/sidecar/*.go ./
RUN CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/bolt-rtc .

# linux/amd64 manifests are pinned so deployment provenance includes immutable
# compiler and runtime roots. Update both digests together during SDK upgrades.
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:7913685c883a29dd8ba79da96172f5c6b29ed9be706ebe95935e3ef45f19c9c1 AS restore-inputs
WORKDIR /inputs
COPY src/ src/
# Razor file discovery enables the ASP.NET browser asset pack during restore.
# Keep those inputs alongside project/import files; C# edits still reuse restore.
RUN find src -type f ! -name '*.csproj' ! -name '*.props' ! -name '*.targets' \
    ! -name '*.config' ! -name 'packages.lock.json' ! -name 'global.json' ! -name '*.razor' -delete

FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:7913685c883a29dd8ba79da96172f5c6b29ed9be706ebe95935e3ef45f19c9c1 AS build
ARG PROJECT_PATH
WORKDIR /src

# Yap links native SQLite into WASM; keep its toolchain cached across source edits.
RUN case "${PROJECT_PATH}" in *XFramework.Yap*) \
    apt-get update && apt-get install -y --no-install-recommends python3 python-is-python3 \
    && rm -rf /var/lib/apt/lists/* && dotnet workload install wasm-tools ;; esac

# Copy solution and Directory.* files first for layer caching
COPY global.json Directory.Packages.props Directory.Build.props Version.props ./
COPY XFramework.slnx ./

# Copy dependency metadata before application sources.
COPY --from=restore-inputs /inputs/src/ src/

# Restore the specific project (and its dependencies)
RUN dotnet restore "${PROJECT_PATH}"

COPY src/ src/

COPY --from=opaque-native /opaque/target/release/libxframework_opaque.so /opt/opaque/libxframework_opaque.so

# Build + publish
RUN dotnet publish "${PROJECT_PATH}" \
    -c Release \
    -o /app/publish \
    --no-restore -p:SkipOpaqueNativeBuild=true -p:OpaqueNativePath=/opt/opaque/libxframework_opaque.so

# Yap's call relay runs the WebRTC sidecar next to itself; without it calls stay on WebSockets.
COPY --from=bolt-rtc /out/bolt-rtc /opt/bolt-rtc/bolt-rtc
RUN case "${PROJECT_PATH}" in *XFramework.Yap.csproj) \
    install -m 0755 /opt/bolt-rtc/bolt-rtc /app/publish/bolt-rtc ;; esac

# A server-only health check cannot detect a missing Blazor browser runtime.
RUN case "${PROJECT_PATH}" in *XFramework.Portal.csproj) \
    test -s /app/publish/wwwroot/_framework/blazor.web.js ;; esac

# Write the entry-point DLL name so the runtime stage can use it
RUN basename "${PROJECT_PATH}" .csproj > /app/publish/.entrypoint

# -- Runtime ---------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:4b8a4aa9ede33b3a99dfe48c6155ccdad29fe3e840adc15b8b8ad7866a5d7153 AS runtime
WORKDIR /app

# Install curl for health checks and CA tooling for the mounted Bolt Hub trust root.
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["sh", "-c", "set -eu; exec dotnet \"$(cat .entrypoint).dll\""]
