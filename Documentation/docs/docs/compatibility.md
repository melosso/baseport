---
title: Compatibility
description: "What stays the same between Baseport releases"
---

# Compatibility

:::warning
Baseport is pre-alpha. The guarantees for stored data apply to every release. The guarantees for the API apply from version 0.1.0.
:::

## Stored data

- A new version upgrades an existing database when it starts. You never have to delete or rebuild a database.
- Released migrations are not changed or removed.
- A database from a newer version is refused with a message. The file is not changed.
- Stored names keep their meaning: field types and their aliases, form kinds, form actions, layout blocks, action triggers, action steps, account roles and API methods. New names can be added.
- A published form and a running automation keep the version they were published with.

A test in the repository compares each of these lists with the released one. Another test upgrades databases created by earlier releases.

There is no downgrade. Restore a backup to return to an earlier version.

## API

From version 0.1.0:

- `/api/v1`, `/api/auth/v1` and `/api/transaction/v1` keep their routes, field names and types.
- A response can get new members. Ignore members you do not know.
- A request with an unknown member is refused on the authentication and transaction routes.
- An error is a problem document (`application/problem+json`). Use `type` to identify the problem. The text of `title`, `detail` and `errors` can change.
- A route is removed only after its responses include `Deprecation` and `Sunset` headers.

## Forms

- The address of a form and its embed tag stay the same for the lifetime of the form.
- `/api/forms`, `/api/portal` and `embed.js` belong to the same release. They are used by the embed and can change together. Load `embed.js` from your own instance.

## Not covered

The console, its routes under `/api/_admin`, the database schema and the log format can change in any release. Use the API or an [SQL endpoint](/docs/postgres-and-tds) to read data.
