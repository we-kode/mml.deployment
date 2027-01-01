# Build from the root of the repository: docker build -f installer/Dockerfile -t w3kod3/wekode.mml.installer .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY installer/Installer/Installer.csproj .
RUN dotnet restore
COPY installer/Installer .
RUN dotnet publish -c Release -o /publish --no-restore

FROM docker:29-cli AS docker

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates diffutils && rm -rf /var/lib/apt/lists/*
COPY --from=docker /usr/local/bin/docker /usr/local/bin/docker
COPY --from=docker /usr/local/libexec/docker/cli-plugins/docker-compose /usr/local/libexec/docker/cli-plugins/docker-compose
# the port is set by the installer itself
ENV ASPNETCORE_HTTP_PORTS=
WORKDIR /app
COPY --from=build /publish .
COPY installer/data data
COPY installer/licenses licenses
COPY .env docker-compose.yml templates/
COPY db templates/db
COPY cache templates/cache
COPY mbus templates/mbus
COPY media templates/media
COPY mediamtx templates/mediamtx
COPY reverse-proxy templates/reverse-proxy
# root is needed to set the owners of the files of the services
ENTRYPOINT ["dotnet", "/app/Installer.dll"]
