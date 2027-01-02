# syntax=docker/dockerfile:1
#
# The MCP server. Build from the repository root, because the project references its siblings:
#
#   docker build -f src/Mcp/Lembos.Mcp.Server/Dockerfile -t ghcr.io/lembosproj/platform/mcp:dev .
#
# The runtime is Microsoft's chiseled Ubuntu image: distroless, no shell, no package manager, and a non-root
# user (app, 1654) by default. The same base as the Portal's, so a node that runs both keeps it once.
# Both bases follow the 10.0 tag rather than a digest: a rebuild picks up the current patch of the runtime and
# the SDK, which is the point of rebuilding, and the provenance attestation each published image carries
# records the digests it was actually built from. Dependabot moves the tags a major at a time.
# Another hardened base — Docker Hardened Images, Chainguard — is a change to the two FROM lines.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
ARG TARGETARCH
# The release's version, which the build then says it is, to an AI tool too. A build that was given none
# says 0.0.0-dev, so it never passes for a release.
ARG VERSION=0.0.0-dev
WORKDIR /repo

COPY global.json nuget.config Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY src/ src/

# Locked, because the amd64 and arm64 stages restore in parallel into this one cache, and two restores
# extracting the same package collide on its temporary file.
RUN --mount=type=cache,id=lembos-nuget,target=/root/.nuget/packages,sharing=locked \
    dotnet publish src/Mcp/Lembos.Mcp.Server/Lembos.Mcp.Server.csproj \
        --configuration Release --arch "$TARGETARCH" --output /app -p:Version="$VERSION"

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app ./
# The licence and the notices of the software the image includes travel with it.
COPY LICENSE NOTICE THIRD-PARTY-NOTICES.txt ./

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

USER $APP_UID
ENTRYPOINT ["./Lembos.Mcp.Server"]
