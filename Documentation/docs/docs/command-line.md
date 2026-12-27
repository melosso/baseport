---
title: Command line
description: "The baseport wrapper, account and provider commands, and service control"
---

# Command line

The installer adds a `baseport` wrapper to the PATH. It runs the binary from the install directory regardless of the working directory, so the database, logs and uploads stay in one place. Commands that need root invoke sudo themselves.

## Commands

| Command                              | Action                                                                                                                    |
| ------------------------------------ | ------------------------------------------------------------------------------------------------------------------------- |
| `baseport help`                      | List the commands                                                                                                         |
| `baseport version`                   | Print the version                                                                                                         |
| `baseport config [--check]`          | Each setting and its source; `--check` prints only problems                                                               |
| `baseport status`                    | Whether Baseport is running, and where                                                                                    |
| `baseport doctor`                    | Check the install; each `warn` and `FAIL` line names its fix                                                              |
| `baseport check`                     | `PRAGMA quick_check` on the database; exit 1 on damage                                                                    |
| `baseport backup`                    | Write an archive to `backups/`; exit 1 on failure, 2 without a database                                                   |
| `baseport restore <archive> [--yes]` | Replace the data with a backup; the current files move aside. See [Restore](/docs/going-to-production#restore)            |
| `baseport logs [lines]`              | Follow the log files, default 200 lines back, with the first-start login printed above the tail                           |
| `baseport update`                    | Back up, install the latest release, restart the service; undone on Linux if the new version does not start               |
| `baseport service [--urls URL]`      | Install the service: systemd as the `baseport` user (Linux, root), or a Windows service as `LocalService` (administrator) |
| `baseport start`, `stop`, `restart`  | Control the systemd service (Linux, root) or the `Baseport` Windows service (administrator)                               |
| `baseport stop --force`              | Stop the service and any foreground instance; succeeds when nothing runs                                                  |
| `baseport uninstall [--purge]`       | Remove the service, program files and wrapper. `--purge` also deletes the data, after a confirmation                      |
| `baseport accounts ...`              | Account operations, below                                                                                                 |
| `baseport providers ...`             | Wire listener control, below                                                                                              |

Every command except `update` is part of the binary, so `Baseport` and `Baseport.exe` answer them directly. `update` stays in the wrapper because a running binary cannot replace itself. `restore` stops the service around the restore and starts it again afterwards. Under systemd, `journalctl -u baseport` carries the same log output.

`doctor` checks: version and install path, whether the wrapper on the PATH belongs to this install, whether the database exists and passes `baseport check`, the service state, whether the unit runs from the updated directory, and whether the service address answers.

`update` is described in [Updating](/docs/going-to-production#updating).

`backup` works while Baseport runs. It writes a local archive only, without the S3 export, and removes no older archives: the nightly job applies the retention setting.

`uninstall` deletes the program files by name and keeps everything else in the directory, including the database, `baseport.key`, `keys/`, `uploads/` and `backups/`.

## Accounts

Operations the console refuses (see [Authentication](/docs/authentication#cli-only-operations)). They edit the database directly and work against a running instance.

| Command                                   | Action                                               |
| ----------------------------------------- | ---------------------------------------------------- |
| `accounts list`                           | Username, role, state and sign-in methods            |
| `accounts promote <account>`              | Make an admin                                        |
| `accounts demote <account>`               | Make a consumer; the last enabled admin is refused   |
| `accounts password <account> <pw>`        | Set a single-use password and revoke sessions        |
| `accounts rename <account> <new>`         | Change the username                                  |
| `accounts scope <account> <value>`        | Set the customer scope; an empty value removes it    |
| `accounts link <account> <key> <subject>` | Attach a single sign-on identity and revoke sessions |
| `accounts unlink <account>`               | Remove it; refused when the account has no password  |
| `accounts totp-reset <account>`           | Remove two-factor sign-in and revoke sessions        |

`<account>` is a username or a unique e-mail address.

## Providers

| Command                                              | Action                              |
| ---------------------------------------------------- | ----------------------------------- |
| `providers status`                                   | State and address of both listeners |
| `providers postgres enable [--port N] [--bind ADDR]` | Enable the Postgres listener        |
| `providers postgres disable`                         | Disable it                          |
| `providers tds enable [--port N] [--bind ADDR]`      | Enable the TDS listener             |
| `providers tds disable`                              | Disable it                          |

A non-loopback `--bind` requires `Baseport:AllowRemoteProviders`. See [Postgres and TDS clients](/docs/postgres-and-tds).

## Install location

| Installed as | Program and data | Wrapper          |
| ------------ | ---------------- | ---------------- |
| Regular user | `~/.baseport`    | `~/.local/bin`   |
| root         | `/opt/baseport`  | `/usr/local/bin` |

Both paths are printed before the download. `BASEPORT_DIR` and `BASEPORT_BIN` override them:

```bash
BASEPORT_DIR=/srv/baseport BASEPORT_BIN=/usr/local/bin \
  curl -sSL https://raw.githubusercontent.com/melosso/baseport/main/Scripts/install.sh | sudo bash
```

The wrapper stores the chosen directory; `baseport update` uses it.

## Docker

Docker installs have no wrapper. A shell function in `~/.bashrc` or `~/.zshrc` forwards the same commands into the container:

```bash
baseport() {
  local compose="docker compose -f $HOME/baseport/docker-compose.yml"
  if [ "$1" = "update" ]; then
    $compose pull && $compose up -d
  else
    $compose exec baseport /app/Baseport "$@"
  fi
}
```
