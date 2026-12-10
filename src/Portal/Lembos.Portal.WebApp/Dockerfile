# syntax=docker/dockerfile:1
#
# The Portal. Build from the repository root, because the project references its siblings:
#
#   docker build -f src/Portal/Lembos.Portal.WebApp/Dockerfile -t ghcr.io/lembosproj/platform/portal:dev .
#
# The runtime is Microsoft's chiseled Ubuntu image: distroless, no shell, no package manager, and a non-root
# user (app, 1654) by default. -extra for ICU and tzdata, which the pages format dates and numbers with.
# Both bases follow the 10.0 tag rather than a digest: a rebuild picks up the current patch of the runtime and
# the SDK, which is the point of rebuilding, and the provenance attestation each published image carries
# records the digests it was actually built from. Dependabot moves the tags a major at a time.
# Another hardened base — Docker Hardened Images, Chainguard — is a change to the two FROM lines.
#
# The JavaScript bundles under Lembos.Portal.Components are committed already built, so this needs no Node
# stage.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
ARG TARGETARCH
# The release's version, which the build then says it is: the Portal's version badge reads it. A build that was given
# none says 0.0.0-dev, so it never passes for a release.
ARG VERSION=0.0.0-dev
WORKDIR /repo

COPY global.json nuget.config Directory.Build.props Directory.Build.targets Directory.Packages.props ./
# The Teams app's manifest and icons, which the Portal embeds to build its package from.
COPY integrations/teams/ integrations/teams/
# The published API contract, which the Portal embeds for its API reference page.
COPY contracts/orchestrator.schema.graphql contracts/
COPY src/ src/

# Locked, because the amd64 and arm64 stages restore in parallel into this one cache, and two restores
# extracting the same package collide on its temporary file.
RUN --mount=type=cache,id=lembos-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish src/Portal/Lembos.Portal.WebApp/Lembos.Portal.WebApp.csproj \
        --configuration Release --arch "$TARGETARCH" --output /app -p:Version="$VERSION"

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app ./
# The licence and the notices of the software the image includes travel with it.
COPY LICENSE NOTICE THIRD-PARTY-NOTICES.txt ./

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

USER $APP_UID
ENTRYPOINT ["./Lembos.Portal.WebApp"]
