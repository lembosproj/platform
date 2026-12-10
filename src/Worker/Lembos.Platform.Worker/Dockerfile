# syntax=docker/dockerfile:1
#
# The platform Worker. Build from the repository root, because the project references its siblings:
#
#   docker build -f src/Worker/Lembos.Platform.Worker/Dockerfile -t ghcr.io/lembosproj/platform/worker:dev .
#
# The runtime is Microsoft's chiseled Ubuntu image: distroless, no shell, no package manager, and a non-root
# user (app, 1654) by default. That suits a worker better than it first looks. Terraform and Helm are not
# baked in: the Worker downloads the version each blueprint pins and runs it, and both are static binaries
# that need nothing from the image but libc and CA certificates. Sending SIGINT to a cancelled tool goes
# through libc rather than /bin/kill, which this image does not have.
#
# Both bases follow the 10.0 tag rather than a digest: a rebuild picks up the current patch of the runtime and
# the SDK, which is the point of rebuilding, and the provenance attestation each published image carries
# records the digests it was actually built from. Dependabot moves the tags a major at a time.
# Another hardened base — Docker Hardened Images, Chainguard — is a change to the two FROM lines.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
ARG TARGETARCH
# The release's version, which the build then says it is: the Portal's version badge reads it. A build that was given
# none says 0.0.0-dev, so it never passes for a release.
ARG VERSION=0.0.0-dev
WORKDIR /repo

COPY global.json nuget.config Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY src/ src/

# Locked, because the amd64 and arm64 stages restore in parallel into this one cache, and two restores
# extracting the same package collide on its temporary file.
RUN --mount=type=cache,id=lembos-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish src/Worker/Lembos.Platform.Worker/Lembos.Platform.Worker.csproj \
        --configuration Release --arch "$TARGETARCH" --output /app -p:Version="$VERSION"

# The workspace root, created here because the runtime image has no shell to create it with. Owned by the
# image's non-root user so it is writable without a volume; a deployment mounts one over it to keep the
# toolchain and provider caches across restarts.
RUN mkdir -p /workspace/work /workspace/toolchain /workspace/providers /workspace/home

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app ./
# The licence and the notices of the software the image includes travel with it.
COPY LICENSE NOTICE THIRD-PARTY-NOTICES.txt ./
COPY --from=build --chown=$APP_UID:$APP_UID /workspace /var/lib/lembos

# Three directories the worker validates as separate and absolute — the work directory is deleted at the
# start of every attempt, so sharing it would erase the others. HOME is where Helm keeps its cache and
# repository config, and the image's own home is not writable under a read-only root filesystem.
ENV ASPNETCORE_HTTP_PORTS=8080 \
    HOME=/var/lib/lembos/home \
    Tools__Workspace__WorkDirectory=/var/lib/lembos/work \
    Tools__Workspace__ToolchainDirectory=/var/lib/lembos/toolchain \
    Tools__Workspace__PluginCacheDirectory=/var/lib/lembos/providers
EXPOSE 8080

USER $APP_UID
ENTRYPOINT ["./Lembos.Platform.Worker"]
