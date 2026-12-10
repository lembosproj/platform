# syntax=docker/dockerfile:1
#
# The chart's setup job. Build from the repository root, like the services:
#
#   docker build -f src/Setup/Lembos.Setup/Dockerfile -t ghcr.io/lembosproj/platform/setup:dev .
#
# The runtime is Microsoft's chiseled Ubuntu .NET runtime image — no ASP.NET Core, no shell, no package
# manager, non-root user 1654. The tool talks to the API server and nothing else, and needs no ICU: it formats
# nothing for people.
# Both bases follow the 10.0 tag rather than a digest: a rebuild picks up the current patch of the runtime and
# the SDK, which is the point of rebuilding, and the provenance attestation each published image carries
# records the digests it was actually built from. Dependabot moves the tags a major at a time.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
ARG TARGETARCH
# The release's version, which the build then says it is: the Portal's version badge reads it. A build that was given
# none says 0.0.0-dev, so it never passes for a release.
ARG VERSION=0.0.0-dev
WORKDIR /repo

COPY global.json nuget.config Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY src/Setup/Lembos.Setup/ src/Setup/Lembos.Setup/

# Locked, because the amd64 and arm64 stages restore in parallel into this one cache, and two restores
# extracting the same package collide on its temporary file.
RUN --mount=type=cache,id=lembos-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish src/Setup/Lembos.Setup/Lembos.Setup.csproj \
        --configuration Release --arch "$TARGETARCH" --output /app -p:Version="$VERSION"

FROM mcr.microsoft.com/dotnet/runtime:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app ./
# The licence and the notices of the software the image includes travel with it.
COPY LICENSE NOTICE THIRD-PARTY-NOTICES.txt ./

USER $APP_UID
ENTRYPOINT ["./Lembos.Setup"]
