---
title: Introduction
description: "What Baseport is and what a running instance provides"
---

# Introduction

Baseport is a single executable with an embedded SQLite database. It requires no database server. Tables are defined in the admin console. A published table has a REST API, live updates over Server-Sent Events and optional public forms.

::: warning
Baseport is pre-alpha. The API can change between releases. Read [Compatibility](/docs/compatibility) before you store production data.
:::

## Install and start

On Linux, Baseport needs the ICU library: `apt install libicu-dev` on Debian or Ubuntu, `dnf install libicu` on Fedora or RHEL. The installer tells you if it is missing. The Docker image includes it.

::: code-group

```sh [Linux]
curl -sSL https://raw.githubusercontent.com/melosso/baseport/main/Scripts/install.sh | bash
```

```powershell [Windows]
iwr https://raw.githubusercontent.com/melosso/baseport/main/Scripts/install.ps1 | iex
```

```yaml [Docker]
services:
  baseport:
    image: ghcr.io/melosso/baseport:latest
    container_name: baseport
    restart: unless-stopped
    ports:
      - "5000:5000"
    volumes:
      - baseport-data:/data

volumes:
  baseport-data:
```

:::

Releases ship `linux-x64` and `win-x64` builds.

The first start writes an admin username and a one-time password to the log. `baseport logs` prints both. Sign in at `http://localhost:5000/_/admin` and replace the one-time password.

Baseport serves plain HTTP. An instance that is reachable from other machines requires a [reverse proxy](/docs/going-to-production#reverse-proxy) with TLS.

The installer adds the [`baseport` command](/docs/command-line) to the PATH.

## Addresses

| Interface        | Address                       | Access                            |
| ---------------- | ----------------------------- | --------------------------------- |
| Admin console    | `/_/admin`                    | Operators with a session cookie   |
| REST API         | `/api/v1/{apiName}/records`   | Callers with a bearer token       |
| End user sign-in | `/auth` and `/api/auth/v1`    | Application users, off by default |
| Forms            | `/f/{formId}` and `/embed.js` | Anyone, per published form        |
| OpenAPI document | `/api/openapi.json`           | Anonymous                         |

## Files on disk

Baseport writes all data to its working directory: the database, `baseport.key`, `keys/`, `uploads/`, `log/` and `backups/`. See [Backups](/docs/going-to-production#backups) for the contents of each file.

::: danger
Losing `baseport.key` invalidates every issued token. All users must sign in again.
:::

## Next

::: cards 3
- [How to use Baseport](/docs/how-to-use)
  Create a table, publish it and call its API.
- [Tables and fields](/docs/tables-and-fields)
  Field types and validation.
- [Going to production](/docs/going-to-production)
  Proxy, service and backups.
:::
