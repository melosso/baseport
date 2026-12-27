---
title: Command line
description: "The baseport wrapper, account and provider commands, and service control"
---

# Command line

The installer adds a `baseport` wrapper to the PATH. The wrapper runs the binary in the install directory. Commands that need root call `sudo`.

## Commands

| Command                              | Action                                                                                                                    |
| ------------------------------------ | ------------------------------------------------------------------------------------------------------------------------- |
| `baseport help`                      | Print the commands                                                                                                        |
| `baseport version`                   | Print the version                                                                                                         |
| `baseport config [--check]`          | Each setting and its source; `--check` prints only problems                                                               |
| `baseport status`                    | Whether Baseport is running, and where                                                                                    |
| `baseport doctor`                    | Check the install. Each `warn` and `FAIL` line contains its fix                                                           |
| `baseport check`                     | `PRAGMA quick_check` on the database; exit 1 on damage                                                                    |
| `baseport backup`                    | Write an archive to `backups/`; exit 1 on failure, 2 without a database                                                   |
| `baseport restore <archive> [--yes]` | Replace the data with a backup; the current files move aside. See [Restore](/docs/going-to-production#restore)            |
| `baseport logs [lines]`              | Follow the log files from the last 200 lines. Prints the first-start login above them                                     |
| `baseport update`                    | Back up, install the latest release, restart the service. See [Updating](/docs/going-to-production#updating)              |
| `baseport service [--urls URL]`      | Install the service. See [Service install](/docs/going-to-production#service-install)                                     |
| `baseport start`, `stop`, `restart`  | Control the systemd service (Linux, root) or the `Baseport` Windows service (administrator)                               |
| `baseport stop --force`              | Stop the service and any foreground instance; succeeds when nothing runs                                                  |
| `baseport uninstall [--purge]`       | Remove the service, program files and wrapper. `--purge` also deletes the data, after a confirmation                      |
| `baseport accounts ...`              | See [Accounts](#accounts)                                                                                                 |
| `baseport providers ...`             | See [Providers](#providers)                                                                                               |

Every command except `update` is also available on the `Baseport` and `Baseport.exe` binaries. Under systemd, `journalctl -u baseport` contains the same log output.

`doctor` checks: version and install path, whether the wrapper on the PATH belongs to this install, whether the database exists and passes `baseport check`, the service state, whether the unit runs from the updated directory, and whether the service address answers.

`backup` can run while Baseport runs. It writes a local archive without the S3 export and removes no older archives.

`uninstall` without `--purge` deletes the program files and retains all other files in the directory.

## Accounts

These commands edit the database directly and can run while Baseport runs.

| Command                                   | Action                                               |
| ----------------------------------------- | ---------------------------------------------------- |
| `accounts list`                           | Username, role, state and sign-in methods            |
| `accounts promote <account>`              | Make an admin                                        |
| `accounts demote <account>`               | Make a consumer; the last enabled admin is refused   |
| `accounts password <account> <pw>`        | Set a single-use password and revoke sessions. The user must change it at the next sign-in |
| `accounts rename <account> <new>`         | Change the username, such as the generated `admin-xxxxxxxx` |
| `accounts scope <account> <value>`        | Set the customer scope; an empty value removes it    |
| `accounts link <account> <key> <subject>` | Attach a single sign-on identity and revoke sessions |
| `accounts unlink <account>`               | Remove it. Refused if the account has no password    |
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

See [Postgres and TDS clients](/docs/postgres-and-tds) for addresses and connections.

## Install location

| Installed as | Program and data | Wrapper          |
| ------------ | ---------------- | ---------------- |
| Regular user | `~/.baseport`    | `~/.local/bin`   |
| root         | `/opt/baseport`  | `/usr/local/bin` |

The installer prints both paths before the download. `BASEPORT_DIR` and `BASEPORT_BIN` override them:

```bash
BASEPORT_DIR=/srv/baseport BASEPORT_BIN=/usr/local/bin \
  curl -sSL https://raw.githubusercontent.com/melosso/baseport/main/Scripts/install.sh | sudo bash
```

The wrapper stores the selected directory for `baseport update`.

## Docker

Docker installs have no wrapper. This shell function runs the same commands in the container:

```bash [~/.bashrc]
baseport() {
  local compose="docker compose -f $HOME/baseport/docker-compose.yml"
  if [ "$1" = "update" ]; then
    $compose pull && $compose up -d
  else
    $compose exec baseport /app/Baseport "$@"
  fi
}
```
