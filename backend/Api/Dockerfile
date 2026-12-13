# syntax=docker/dockerfile:1
#
# ASP.NET Core API image.
# Build context = REPO ROOT (the API references shared/Contracts), e.g.:
#   docker build -f backend/Api/Dockerfile -t zgz-api .
# infra/docker-compose.yml does the same (context: .., dockerfile: backend/Api/Dockerfile).
# What is sent to the daemon is limited by the repo-root .dockerignore.

ARG DOTNET_VERSION=10.0

# ---------------------------------------------------------------- build
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src

# Restore first (only project/props files), so the NuGet layer is cached until a dependency changes.
COPY shared/Contracts/Contracts.csproj shared/Contracts/Directory.Build.props shared/Contracts/
COPY backend/Directory.Build.props backend/Directory.Packages.props backend/
COPY backend/Api/Api.csproj backend/Api/
RUN dotnet restore backend/Api/Api.csproj

COPY shared/Contracts/ shared/Contracts/
COPY backend/Api/ backend/Api/
RUN dotnet publish backend/Api/Api.csproj \
      --configuration Release \
      --no-restore \
      --output /app/publish \
      -p:UseAppHost=false

# ---------------------------------------------------------------- runtime
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=1 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

COPY --from=build --chown=root:root /app/publish .

# The official .NET images ship a non-root "app" user; APP_UID is its numeric id (1654).
USER $APP_UID
EXPOSE 8080

ENTRYPOINT ["dotnet", "Api.dll"]
