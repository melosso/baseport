---
title: Proxy tables
description: "Tables that forward form submissions and lookups to a remote OpenAPI operation"
---

# Proxy tables

A proxy table is defined by an operation in a remote OpenAPI 3.x document. It stores no records. Form submissions are sent to the remote operation. Lookups and lists read from the `GET` operation on the same path.

## Creating a proxy table

**Tables > New proxy** opens the import sheet:

| Field                | Purpose                                                                                             |
| -------------------- | --------------------------------------------------------------------------------------------------- |
| OpenAPI 3.x spec URL | Remote document. **Fetch** loads its operations                                                     |
| Target operation     | The operation that receives form submissions, usually `POST` or `PUT`                               |
| Path parameters      | Values for placeholders in the operation path                                                       |
| Table name           | Console name of the new table                                                                       |
| Bearer token         | Optional. Sent as `Authorization: Bearer` on every remote call, stored encrypted on this table only |

Fields are generated from the operation's request body schema:

| Schema               | Field type |
| -------------------- | ---------- |
| `enum`               | `select`   |
| `format: date`       | `date`     |
| `format: date-time`  | `datetime` |
| `format: email`      | `email`    |
| `format: uri`, `url` | `url`      |
| `integer`, `number`  | `number`   |
| `boolean`            | `boolean`  |
| `object`             | `json`     |
| `array`              | `array`    |
| other                | `text`     |

Required properties become required fields. If the body schema has no properties (`{"type":"object"}`), the fields are the keys of one record from the `GET` operation. The import fails if neither source contains a field.

## Forwarding

| Request     | Behavior                                                                                                                                                                                                     |
| ----------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Form submit | Validated locally with the table's fields, then sent as JSON to the target operation. Success returns `{ "success": true, "proxy": true, "status": <remote status> }`.                                       |
| Form lookup | `GET` on the read URL. `$filter=<field> eq '<value>'` is added if the operation declares `$filter` and the form matches on one field, otherwise `$top=1000`. The first case-insensitive match is returned. |
| Form list   | `GET` on the read URL with `$top` and `$filter=contains(...)` when declared. Filtering, search, sorting and paging are applied locally to the returned records.                                              |
| REST API    | Create, update and subscribe return `400`. Reads return no rows.                                                                                                                                             |

Remote failures:

| Case                                                | Response                                                                                    |
| --------------------------------------------------- | ------------------------------------------------------------------------------------------- |
| Remote returns `400`, `409` or `422` on submit      | `400` "The remote service rejected the submission." and the remote error text if parseable  |
| Remote returns another non-2xx status, or is unreachable | `502`                                                                                  |
| Remote times out                                    | `504`. A submission can have been received: check before retrying                           |
| Lookup or list on a table without a read URL        | `400` "This proxy table has no readable GET endpoint."                                      |

Every remote call is logged with method, target, outcome and elapsed time. Query-string secrets are redacted.

## Outbound restrictions

These restrictions apply to proxy tables, actions, API imports and scheduled query webhooks:

- Private and loopback addresses are refused, unless **Allow private targets** is on in **Settings**.
- The host is resolved once. The connection uses the checked address.
- Redirects are not followed. Configure the final URL of the remote API.

## Editing

The target URL, read URL, method and token are editable in the table settings. A blank token field retains the stored token. The token can be cleared separately.
