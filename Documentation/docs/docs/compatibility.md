---
title: Compatibility
description: "Stability guarantees between Baseport releases"
---

# Compatibility

::: warning
Baseport is pre-alpha. The guarantees for stored data apply to every release. The guarantees for the API apply from version 0.1.0.
:::

## Stored data

- A new version upgrades an existing database when it starts. Deleting or rebuilding a database is never required.
- Released migrations are not changed or removed.
- A database from a newer version is refused with a message. The file is not changed.
- Stored names retain their meaning: field types and their aliases, form kinds, form actions, layout blocks, action triggers, action steps, account roles and API methods. New names can be added.
- A published form and a running automation use the version they were published with.

Repository tests compare these names with the released ones and upgrade databases created by earlier releases.

Downgrades are not supported. To return to an earlier version, restore a backup.

## API

From version 0.1.0:

- `/api/v1`, `/api/auth/v1` and `/api/transaction/v1` have fixed routes, field names and types.
- A response can contain new members. Clients must ignore unknown members.
- A request with an unknown member is refused on the authentication and transaction routes.
- An error is a problem document (`application/problem+json`). Use `type` to identify the problem. The text of `title`, `detail` and `errors` can change.
- A route is removed only after its responses include `Deprecation` and `Sunset` headers.

## Forms

- The address of a form and its embed tag are fixed for the lifetime of the form.
- `/api/forms`, `/api/portal` and `embed.js` can change together in a release. Load `embed.js` from your own instance.

## No guarantees

The console, its routes under `/api/_admin`, the database schema and the log format can change in any release. Use the API or an [SQL endpoint](/docs/postgres-and-tds) to read data.
