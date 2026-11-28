# The image of the app: one container (OPS-01). Built from the root of the repository (the Compose file does that):
#   docker build .
# APP_DIR is the folder of the app, BASE_DIR the folder that holds the base (src/, ui/, VERSION).
ARG APP_DIR=src/Caddy
ARG BASE_DIR=base

# The SDK always runs on the platform of the builder, also when the image is built for arm64: the output is plain .NET.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP_DIR
ARG BASE_DIR
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY ${BASE_DIR}/VERSION ${BASE_DIR}/VERSION
COPY ${BASE_DIR}/src ${BASE_DIR}/src
COPY ${BASE_DIR}/ui ${BASE_DIR}/ui
COPY ${APP_DIR} ${APP_DIR}
# The commit comes from the caller (CI); it only shows in "About". The version stands in Directory.Build.props.
ARG COMMIT=
RUN dotnet publish ${APP_DIR}/Caddy.csproj -c Release -o /app -p:SourceRevisionId=${COMMIT} \
 && rm -rf /app/runtimes/win-* /app/runtimes/osx*   # DuckDB's package carries its native library for every system; the image needs the two Linux ones

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# BASE_DATA: the folder for the server's own key file; a volume in the Compose file, so it survives an update (AUTH-04)
ENV ASPNETCORE_HTTP_PORTS=8080 BASE_DATA=/data
# Frugal memory (measured in docs/STATE.md): workstation GC, not concurrent, conserve memory, heap limit 192 MB (0xC000000), a 4 MB first generation, no dynamic PGO
ENV DOTNET_gcServer=0 DOTNET_gcConcurrent=0 DOTNET_GCConserveMemory=7 DOTNET_GCHeapHardLimit=0xC000000 DOTNET_GCgen0size=0x400000 DOTNET_TieredPGO=0
# What the Compose file does not say lives here (OPS-02): the user, the owner of the folders, the health check, the start command.
# /run/caddy is shared with the proxy (admin socket, secret files, access log, the guard's files): the proxy's image makes it the same way (fixed owner 1900),
# and the app's user joins the group 1900.
RUN mkdir /data /run/caddy /run/caddy/admin /run/caddy/secrets /run/caddy/logs /run/caddy/guard \
 && groupadd -g 1900 caddyshare && usermod -aG caddyshare app \
 && chown $APP_UID /data && chown -R 1900:1900 /run/caddy && chmod 2770 /run/caddy /run/caddy/admin /run/caddy/secrets /run/caddy/logs /run/caddy/guard
USER $APP_UID
EXPOSE 8080
# the server asks itself (the runtime image has no curl): healthy means the server answers and the database too
# healthy means /api/health answers 200 (needs the database too, OPS-04). The runtime image has no curl, so bash asks over /dev/tcp (base 0.4.7): a few ms of CPU instead of a whole runtime every 30 s.
HEALTHCHECK --interval=30s --timeout=10s --start-period=40s --retries=3 CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /api/health HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && read -r -t 5 _ status _ <&3 && [ \"$status\" = 200 ]"]
ENTRYPOINT ["dotnet", "Caddy.dll"]
