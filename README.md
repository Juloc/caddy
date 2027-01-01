<p align="center"><img src="docs/pictures/head.webp" alt="Caddy: a real web address for everything on your server"></p>

<p align="center">
  <a href="https://github.com/Juloc/caddy/releases"><img src="https://img.shields.io/github/v/release/Juloc/caddy?include_prereleases&display_name=release&label=release&color=2f8fc0" alt="Newest release"></a>
  <img src="https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/PostgreSQL-18-4169e1?logo=postgresql&logoColor=white" alt="PostgreSQL 18">
  <img src="https://img.shields.io/badge/Docker-ready-2496ed?logo=docker&logoColor=white" alt="Runs in Docker">
  <a href="https://github.com/Juloc/JulOS"><img src="https://img.shields.io/badge/part_of-JulOS-8b6fe0" alt="Part of JulOS"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-MIT-2ea44f" alt="MIT licence"></a>
</p>

<p align="center">
  <a href="#install-it">Install</a> ·
  <a href="https://github.com/Juloc/caddy/releases">What is new</a> ·
  <a href="https://github.com/Juloc/JulOS">JulOS</a> ·
  <a href="https://github.com/Juloc/caddy/issues">Something is wrong?</a>
</p>

## photos.example.com in a minute

Type the name, choose the app, done. The lock in the browser comes by itself and never runs out. Caddy is a friendly face for the [Caddy](https://caddyserver.com) web server.

![The addresses of the home with their targets and state](docs/pictures/routes.webp)

## See it before it happens

Every change is shown in plain words first. If something breaks, the old state is back at once.

![A new address, shown before it goes live](docs/pictures/review.webp)

## Keep the strangers out

Put a sign-in in front of any address, or open it only at home. Scanners and whole countries can stay outside.

![Refused requests and blocked addresses](docs/pictures/protection.webp)

## Who is knocking?

Visitors, errors and traffic, live and over time.

<img src="docs/pictures/stats-phone.webp" width="49%" alt="Statistics on a phone"> <img src="docs/pictures/stats-phone-dark.webp" width="49%" alt="Statistics on a phone in the dark">

## At home in JulOS

<a href="https://github.com/Juloc/JulOS"><img src="docs/pictures/julos.webp" alt="Part of JulOS: your own desk in the browser, one sign-in for all your apps"></a>

Caddy opens in a window on your JulOS desk, next to your mail, your files and everything else. You sign in once. It also runs fine on its own.

## Install it

Open the store in [JulOS](https://github.com/Juloc/JulOS), choose Caddy and press Install.

Without JulOS, all you need is Docker and one file:

```bash
curl -O https://raw.githubusercontent.com/Juloc/caddy/main/docker-compose.yml
docker compose up -d
docker compose logs caddy-app
```

Open `http://localhost:8080` and type in the setup code from the last command.

To update, run `docker compose pull` and then `docker compose up -d` again.

DNS providers, ports, backups and more: [docs/INSTALL.md](docs/INSTALL.md).
