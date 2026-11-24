# The proxy image: Caddy (pinned) with the standard modules and the two modules of this project (ARCHITECTURE.md, section 5).
# Build from the root of the repository: docker build -f caddy/Dockerfile .
FROM golang:1.25-alpine AS build
WORKDIR /src
COPY caddy/go.mod caddy/go.sum ./
RUN go mod download
COPY caddy/ ./
RUN CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /caddy .

FROM alpine:3.22
# fixed, non-root: caddy 1900, shared group caddyshare 1900 (ARCHITECTURE.md, section 3)
RUN apk add --no-cache ca-certificates && addgroup -g 1900 caddy && adduser -D -u 1900 -G caddy -H caddy
COPY --from=build /caddy /usr/bin/caddy
ENV XDG_CONFIG_HOME=/config XDG_DATA_HOME=/data
USER 1900:1900
EXPOSE 80 443
ENTRYPOINT ["/usr/bin/caddy"]
CMD ["run", "--resume"]
