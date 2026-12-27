---
title: Going to production
description: "Configuration, reverse proxy, service install, backups, jobs and default-off switches"
---

# Going to production

## Configuration

Process settings are in `.env`. See the [Configuration reference](/docs/configuration) for its location and all keys.

```ini [.env]
BASEPORT_CONNECTION_STRING=Data Source=/data/baseport.db
BASEPORT_TRUST_FORWARDED_HEADERS=true
BASEPORT_ADMIN_ADDRESS=0.0.0.0:5264
```

## Listening address

`--urls` sets the interfaces Kestrel binds:

| Value                   | Reachable from |
| ----------------------- | -------------- |
| `http://localhost:5000` | The host only  |
| `http://0.0.0.0:5000`   | Any interface  |

Use `localhost` with a reverse proxy on the same host. Baseport does not terminate TLS: traffic to a public address without a proxy is unencrypted.

## Reverse proxy

`BASEPORT_TRUST_FORWARDED_HEADERS=true` is required behind a proxy. Baseport then reads the client address and scheme from the forwarded headers. Without this setting:

- all clients share one rate-limit budget;
- sign-in is refused with "Sign-in needs HTTPS on this address".

### Sign-in without TLS

Session cookies are `Secure`, and sign-in over plain HTTP is refused. The hosts `localhost`, `127.0.0.1` and `[::1]` are exempt. For a server without TLS, use an SSH tunnel and open `localhost:5000`:

```bash
ssh -L 5000:localhost:5000 servername
```

::: danger
`BASEPORT_ALLOW_INSECURE_SIGNIN=true` removes both rules. Anyone on the network path can take over a session. Use it on a trusted test network only.
:::

### Separate console address

`BASEPORT_ADMIN_ADDRESS` moves the console to a second listener. The console routes return `404` on the public port. Publish the second port on loopback only:

```yaml [docker-compose.yml]
ports:
  - "127.0.0.1:5264:5264"
```

## Service install

`baseport service` installs Baseport as a service. Install as root first:

```bash
curl -sSL https://raw.githubusercontent.com/melosso/baseport/main/Scripts/install.sh | sudo bash

sudo /usr/local/bin/baseport service
```

On Linux, `service` requires root, creates a `baseport` system user and writes the systemd unit. On Windows, it requires an administrator and installs a Windows service as `LocalService`. Host options are passed to the service:

```bash
sudo /usr/local/bin/baseport service --urls http://0.0.0.0:5000
```

Running `service` again with other options rewrites the unit and restarts the service. `service` refuses if systemd is missing or if the service account cannot read the install directory.

See [Command line](/docs/command-line) for service control and [install locations](/docs/command-line#install-location).

::: warning
`baseport update` updates the directory of the wrapper. With a local install in `~/.baseport` and a service in `/opt/baseport`, the update changes the inactive copy. `BASEPORT_DIR` selects the correct directory.
:::

## Backups

The working directory contains all data:

| File               | Contents                                                              |
| ------------------ | --------------------------------------------------------------------- |
| `baseport.db`      | Schema, records, accounts, settings                                   |
| `baseport.key`     | ES256 token signing key. Without it every issued token is invalid     |
| `keys/`            | Encryption keys for secrets, proxy tokens and provider client secrets |
| `uploads/public/`  | Files served at `/uploads`                                            |
| `uploads/private/` | Form files in private buckets, never served statically                |
| `appsettings.json`, `.env` | Local configuration. Not included in archives                 |
| `log/`             | Log files. Not included in archives                                   |
| `backups/`         | Archives                                                              |

The `backup` job writes an archive to `backups/` daily at 03:00 and retains the five most recent. **Settings > Backups** sets the retention. **Settings > Backups** and `baseport backup` also create an archive on demand. One backup runs at a time.

An archive is a zip with the data files and a `manifest.json` with a checksum per file. Each snapshot must pass `PRAGMA integrity_check`. If the check fails, the job fails and older archives are retained.

On Linux, the database and the archives have mode `600`, and `log/` has mode `700`. Every start applies these modes. The log contains one-time passwords and sign-in codes. A copy script or log shipper requires the Baseport account or root.

Copy `backups/` to another host, or turn on **Export to S3** (**Settings > Backups**). If an upload fails, the archive is retained on the server and the `backup` job has the status failed. The S3 copy excludes `baseport.key`, because the key can sign tokens for any account. Restoring an S3 archive ends every session.

::: warning
An archive contains password hashes, encrypted credentials and the keys that decrypt them. Use private storage: anyone with read access can use the credentials.
:::

Test a restore every quarter: restore an archive into a separate directory, start Baseport on it and sign in.

### Recovery point

The recovery point of daily archives is up to 24 hours. For a shorter recovery point, run [Litestream](https://litestream.io) on the same host. Litestream copies `baseport.db` to object storage or a file path within seconds of each write:

```yaml [/etc/litestream.yml]
dbs:
  - path: /opt/baseport/baseport.db
    replica:
      url: s3://my-bucket/baseport
```

```bash
litestream replicate
litestream restore -o /opt/baseport/baseport.db /opt/baseport/baseport.db
```

Litestream copies the database only. To restore:

1. Stop Baseport.
2. Restore the newest archive for uploads, `keys/` and `baseport.key`.
3. Restore the Litestream copy of `baseport.db` over it.

Private form files that are newer than the archive return `404`. On SELinux hosts, mount the volumes of a Litestream container with `:z`.

### Restore

```bash
baseport restore backups/baseport-20261001030000000-AbCd.zip
```

The wrapper stops the service, runs the restore and starts the service. The binary refuses if a Baseport process uses the database. It also refuses an archive with:

- a failed checksum or `PRAGMA integrity_check`;
- a file that is not in the manifest, is larger than its manifest entry, or has a path outside the data directory;
- a migration that is unknown to this version (update Baseport first).

The current `baseport.db`, `uploads/`, `keys/` and `baseport.key` move to `restore-previous-<time>/`. `--yes` skips the confirmation. Pending migrations run on the next start.

::: warning
A `.db` snapshot from an older release restores the database only. The `private-files` job then deletes private files that the restored database does not refer to. Turn the job off if a return to the newer database is possible.
:::

### Integrity

Every start runs `PRAGMA quick_check`. If the database is damaged, the server exits with an error that contains the file path.

- After a crash or power loss, the check runs before the server listens.
- After a clean shutdown, the check runs in the background.

The check reads the whole file: about 11 seconds for a 700 MB database. `baseport check` runs the check on demand.

### One instance per database

A running server has an exclusive lock on `baseport.lock` beside the database. A second server on the same database exits with an error. The lock has no effect on network file systems such as NFS, or if `DOTNET_SYSTEM_IO_DISABLEFILELOCKING` is set.

## Health and limits

| Route              | Response                                                                     |
| ------------------ | ---------------------------------------------------------------------------- |
| `GET /api/healthz` | `200` while the process runs                                                 |
| `GET /api/readyz`  | `200` if the database is available without pending migrations, otherwise `503` |

Both routes are anonymous and available on the public and the admin listener. Limit: 120 requests per minute per client. The `HEALTHCHECK` of the container image uses `/api/readyz`.

| Limit                                                             | Value                                                                          |
| ----------------------------------------------------------------- | ------------------------------------------------------------------------------ |
| Request time                                                      | 30 s, then `504`                                                               |
| Uploads, record writes with files, imports, backups, proxy import | 10 min                                                                         |
| Realtime streams (`/subscribe`)                                   | none                                                                           |
| Concurrent HTTP connections                                       | 1000, `Baseport:MaxConnections`                                                |
| Shutdown                                                          | 30 s. Realtime streams close immediately. A running job can finish             |

SQL statements have a separate [limit](/docs/sql-and-queries#accepted-statements).

## Metrics

Baseport publishes a `Baseport` meter. Read it on the host with [dotnet-counters](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-counters):

```bash
dotnet-counters monitor -n Baseport --counters Baseport,Microsoft.AspNetCore.Hosting
```

| Instrument                       | Unit | Meaning                             |
| -------------------------------- | ---- | ----------------------------------- |
| `baseport.sse.subscribers`       |      | Open realtime subscriptions         |
| `baseport.backup.age`            | s    | Age of the newest archive           |
| `baseport.record.write.duration` | ms   | Time to save a change to records    |
| `baseport.audit.queue`           |      | Audit entries waiting to be written |
| `baseport.job.failures`          |      | Failed job runs, tagged by `job`    |

A histogram or counter appears after its first measurement.

## Jobs

The scheduler runs maintenance jobs. Schedules and switches are under **Settings > Jobs**.

| Key                 | Default       | Action                                                                            |
| ------------------- | ------------- | --------------------------------------------------------------------------------- |
| `backup`            | 03:00 daily   | Write an archive, see [Backups](#backups)                                         |
| `heartbeat`         | every 5 min   | Record scheduler liveness                                                         |
| `logs-cleanup`      | 04:00 daily   | Delete audit rows older than the log retention setting                            |
| `session-cleanup`   | hourly        | Remove expired sessions, sign-in codes and lockouts                               |
| `anonymous-cleanup` | 04:15 daily   | Delete unused [anonymous accounts](/docs/authentication#anonymous-accounts)       |
| `private-files`     | hourly        | Delete [unused](/docs/files#unused-files) private form files                      |
| `query-optimizer`   | 05:00 Sundays | `PRAGMA optimize`                                                                 |
| `search-index`      | 05:30 Sundays | Optimize the full text index. Rebuild it if it differs from the records           |
| `file-deletions`    | **off**       | Delete [unused](/docs/files#unused-files) public uploads                          |

The scheduler also runs [clones](/docs/import#clones) and [scheduled queries](/docs/sql-and-queries#scheduled-queries).

## Default-off switches

| Switch                | Enables                                                                                             |
| --------------------- | --------------------------------------------------------------------------------------------------- |
| Public authentication | `/auth` and `/api/auth/v1`                                                                          |
| Public registration   | Self sign-up                                                                                        |
| Anonymous accounts    | Account creation by unauthenticated callers                                                         |
| Postgres and TDS listeners | [SQL access](/docs/postgres-and-tds) to published tables                                       |
| `Baseport:McpEnabled` | [MCP endpoint](/docs/mcp) for AI agents                                                             |
| Allow private targets | Outbound proxy, action and webhook requests to private networks, including cloud metadata endpoints |

## Updating

`baseport update` replaces the binary in the install directory and retains data and configuration. See [Compatibility](/docs/compatibility) for the guarantees between releases.

::: code-group

```sh [Linux]
baseport update
```

```powershell [Windows]
baseport update
```

```sh [Docker]
docker compose pull && docker compose up -d
```

:::

Without the wrapper on the PATH, run the installer again.

On Linux the installer:

1. Downloads the release, verifies its checksum and runs the new binary once. Baseport is not stopped. If this step fails, nothing changes.
2. Stops Baseport and writes a backup to `backups/`. If the backup fails, the old version starts again.
3. Starts the new version as the service and waits up to two minutes for `/api/readyz`.
4. If the new version does not start: restores the backup and the old binary, starts the old version and exits 1. The database of the new version is in `restore-previous-<time>/`.

- If the new version runs but `/api/readyz` does not respond within two minutes: the new version is retained, because a large database can take longer to migrate. The command exits 1 and prints the paths of the backup and the old binary.
- Without the systemd service: `update` does not start Baseport and does not revert automatically. It prints the commands to revert.
- Required free disk space: about twice the database plus the uploads.
- The retention setting applies to the backup. To retain it longer, copy it to another location.

On Windows, `update` stops Baseport, replaces the binary and starts the service. It makes no backup: run `baseport backup` first.

## Verifying a release

Each release archive has a build provenance attestation and an SPDX SBOM (`Baseport-<tag>-<rid>.spdx.json`) on the release page. The container image has both as registry attestations.

```bash
gh attestation verify Baseport-v0.1.0-linux-x64.tar.gz --repo melosso/baseport
```
