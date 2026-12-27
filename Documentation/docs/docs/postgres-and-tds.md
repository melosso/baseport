---
title: Postgres and TDS clients
description: "Read published tables from Postgres and SQL Server clients over the wire protocols"
---

# Postgres and TDS clients

Two optional listeners implement the Postgres and SQL Server (TDS) wire protocols. BI tools, drivers and command-line clients can query published tables. Both listeners are read-only and off by default.

## Enabling

**Settings > Providers** in the console, or the shell:

```bash
baseport providers postgres enable --port 5432 --bind 127.0.0.1
baseport providers tds enable --port 1433 --bind 127.0.0.1
baseport providers status
```

| Listener | Default address  |
| -------- | ---------------- |
| Postgres | `127.0.0.1:5432` |
| TDS      | `127.0.0.1:1433` |

A non-loopback bind address is refused unless [`Baseport:AllowRemoteProviders`](/docs/configuration#baseport-section) is on. In Docker, the host cannot reach the container loopback address: turn the setting on and publish the port.

## Connecting

The password is an account's API token. The username and database name are not checked.

| Client    | Connection                                                                                         |
| --------- | -------------------------------------------------------------------------------------------------- |
| psql      | `psql "host=127.0.0.1 port=5432 user=baseport dbname=baseport sslmode=disable"`, token as password |
| Npgsql    | `Host=127.0.0.1;Port=5432;Username=baseport;Password=<token>;SSL Mode=Disable`                     |
| SqlClient | `Server=127.0.0.1,1433;User Id=baseport;Password=<token>;Encrypt=False`                            |

The token must be enabled and unexpired. Its validity is checked again during the session.

## Encryption

Neither listener supports TLS: Postgres answers an SSL request with `N`, and TDS reports encryption as not supported. API tokens, queries and results are sent in cleartext.

Remote access requires an encrypted tunnel. An SSH tunnel works with the loopback bind address. Run on the client machine:

```bash
ssh -N -L 5432:127.0.0.1:5432 user@server
```

The client connects to `127.0.0.1:5432` with the connection strings above. For TDS, replace both ports with `1433`.

## Visible data

| Object             | Contents                                                                                                                       |
| ------------------ | ------------------------------------------------------------------------------------------------------------------------------ |
| One view per table | Tables with **API enabled** and `GET` allowed on the table and the token                                                       |
| View name          | The table name. Tables are omitted if the name is not a plain identifier or starts with `_` or `sqlite_`                       |
| Columns            | `_id`, `_created_at`, `_updated_at`, then each field with a plain-identifier name. `password` and other secret fields are omitted |
| Rows               | Filtered by the table's read rule for the calling account                                                                      |
| Catalog            | Postgres: `pg_catalog` and `information_schema`. TDS: `sys` and `INFORMATION_SCHEMA`                                           |

Reference fields join on `_id`.

::: warning
The record id is `_id`. `id` is a field of the table, if it has one. SQLite can read an unknown double-quoted name such as `"id"` as text without an error. Queries written for releases with the system columns `id`, `created_at` and `updated_at` must use `_id`, `_created_at` and `_updated_at`.
:::

Internal tables such as `_records`, `_users` and `_settings` are not readable. A statement that contains the name of an internal table is refused, also if the name is inside a string or a comment.

## Queries

Statements use the SQLite dialect. Accepted statements start with `SELECT`, `WITH`, `VALUES` or `EXPLAIN`. A Postgres simple query can contain several statements, separated by `;`. Every other query is one statement. Postgres `::type` casts are removed and `$1` parameters of the extended protocol are bound. Every `PRAGMA` is refused.

| Limit                    | Value      |
| ------------------------ | ---------- |
| Rows per result          | 200        |
| Statement time           | 10 seconds |
| Message size             | 1 MB       |
| Connections per listener | 32. The next is closed immediately |
| Handshake                | 10 seconds |
