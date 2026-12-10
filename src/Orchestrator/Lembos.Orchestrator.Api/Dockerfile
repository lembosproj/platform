# syntax=docker/dockerfile:1
#
# The Orchestrator API. Build from the repository root, because the project references its siblings:
#
#   docker build -f src/Orchestrator/Lembos.Orchestrator.Api/Dockerfile -t ghcr.io/lembosproj/platform/orchestrator:dev .
#
# The runtime is Microsoft's chiseled Ubuntu image: distroless, no shell, no package manager, and a non-root
# user (app, 1654) by default. -extra for ICU and tzdata, so culture-sensitive formatting behaves as it does
# under the app host.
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
    dotnet publish src/Orchestrator/Lembos.Orchestrator.Api/Lembos.Orchestrator.Api.csproj \
        --configuration Release --arch "$TARGETARCH" --output /app -p:Version="$VERSION"

# Where run transcripts are kept on disk (ADR013), made here because the runtime image has no shell to make it
# with, and owned by the app user so a volume mounted over it in a cluster starts out writable.
RUN mkdir -p /state/transcripts

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app ./
# The licence and the notices of the software the image includes travel with it.
COPY LICENSE NOTICE THIRD-PARTY-NOTICES.txt ./
COPY --from=build --chown=$APP_UID:$APP_UID /state /var/lib/lembos

ENV ASPNETCORE_HTTP_PORTS=8080 \
    Transcripts__Directory=/var/lib/lembos/transcripts
EXPOSE 8080 8431

USER $APP_UID
ENTRYPOINT ["./Lembos.Orchestrator.Api"]
