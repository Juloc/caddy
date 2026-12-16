# The proxy image: Caddy (pinned) with the standard modules and the three modules of this project (ARCHITECTURE.md, section 5).
# Build from the root of the repository: docker build -f caddy/Dockerfile .
FROM golang:1.27-alpine AS build
WORKDIR /src
COPY caddy/go.mod caddy/go.sum ./
RUN go mod download
COPY caddy/ ./
RUN CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /caddy .

FROM alpine:3.24
# What the Compose file does not say lives here (OPS-02). Fixed numbers: user caddy 1900, shared group 1900 (ARCHITECTURE.md, section 3).
# The binary may bind 80 and 443 without root (no sysctl in Compose). /run/caddy is the folder the app shares: the app's image makes it the same way,
# so a new volume takes the same owner from either image (admin socket, secret files, access log, the guard's files).
RUN apk add --no-cache ca-certificates libcap-setcap && addgroup -g 1900 caddy && adduser -D -u 1900 -G caddy -H caddy \
 && mkdir -p /data /run/caddy/admin /run/caddy/secrets /run/caddy/logs /run/caddy/guard \
 && chown -R 1900:1900 /data /run/caddy && chmod 2770 /run/caddy /run/caddy/admin /run/caddy/secrets /run/caddy/logs /run/caddy/guard
COPY --from=build /caddy /usr/bin/caddy
RUN setcap cap_net_bind_service=+ep /usr/bin/caddy
# the volume "caddy" holds the certificates (XDG_DATA_HOME) and the autosave of the running configuration (XDG_CONFIG_HOME, for --resume)
# a Caddy without any config listens on the admin socket, so the app can make its first load
ENV XDG_DATA_HOME=/data XDG_CONFIG_HOME=/data/config CADDY_ADMIN="unix//run/caddy/admin/admin.sock|0660"
USER 1900:1900
EXPOSE 80 443
# the admin socket exists (Caddy listens on it from the start; the runtime image has no tool that speaks to a unix socket)
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 CMD ["test", "-S", "/run/caddy/admin/admin.sock"]
ENTRYPOINT ["/usr/bin/caddy"]
CMD ["run", "--resume"]
