---
title: Web APIs reference
description: "Published routes, parameters and responses"
---

# Web APIs reference

Every route under `/api/v1` requires a [bearer token](/docs/authentication): an account API token (`ApiToken` in the OpenAPI document) or an end-user JWT (`UserJwt`).

## OpenAPI document

Each instance has an OpenAPI 3.2 document at `/api/openapi.json`, rendered at `/docs`. The **API** section of the console lists the same endpoints with their fields, status codes and a `curl` example. The document contains the enabled record, authentication, bucket and transaction routes. `info.version` is the Baseport version.

- If the document is off in **Settings**: it returns `404`. The `/api/v1` routes are not affected.
- Limit: 60 requests per minute per client, shared with `/api/auth/v1/jwks.json`.

## Records

`{apiName}` is the table's API name.

| Method   | Route                              | Notes                             |
| -------- | ---------------------------------- | --------------------------------- |
| `GET`    | `/api/v1/{apiName}/records`        | Paged, searchable, sortable       |
| `GET`    | `/api/v1/{apiName}/records/{id}`   | One record                        |
| `POST`   | `/api/v1/{apiName}/records`        | Create                            |
| `PATCH`  | `/api/v1/{apiName}/records/{id}`   | Merge onto the stored record      |
| `PUT`    | `/api/v1/{apiName}/records/{id}`   | Replace it                        |
| `DELETE` | `/api/v1/{apiName}/records/{id}`   | Delete                            |
| `GET`    | `/api/v1/{apiName}/subscribe`      | Server-Sent Events for the table  |
| `GET`    | `/api/v1/{apiName}/subscribe/{id}` | Server-Sent Events for one record |

A quiet stream sends a `: keep-alive` comment every 25 seconds, so proxies leave it open. JSON bodies on record routes are limited to 4 MB.

::: warning
The server closes a stream on a restart and if more than 256 events are waiting for the client. Missed events are not sent again. To recover without a gap:

1. Open a new stream and wait for the response headers. The subscription is then active.
2. Reload the records.
3. Apply the events of the new stream by record ID. A change during the reload can be in both.
:::

The table and the method must both be enabled. An authenticated `OPTIONS` request to the collection or a record returns `204` without a body. `Allow` contains the methods available to the token. `Accept-Patch` contains the supported `PATCH` formats ([RFC 5789](https://www.rfc-editor.org/rfc/rfc5789.html#section-3.1)).

Create returns `201` with the URI of the record in `Location`. Delete returns `200` with the deleted ID. A repeated delete returns `404`.

### List parameters

| Parameter  | Default | Notes                                                              |
| ---------- | ------- | ------------------------------------------------------------------ |
| `q`        | none    | Full text search across the record                                 |
| `sort`     | none    | A field name                                                       |
| `order`    | `desc`  | `asc` or `desc`                                                    |
| `page`     | `1`     |                                                                    |
| `pageSize` | `50`    | Capped at 200                                                      |
| `filter`   | none    | `field:value`, exact and case-sensitive. Repeat it to combine with AND |
| `cursor`   | none    | Position from a previous response's `nextCursor`                   |
| `expand`   | none    | Comma separated reference fields, see [Relations](/docs/relations) |

### Cursor paging

Use `page` for interactive grids and `nextCursor` to read a full table:

```bash
curl -H "Authorization: Bearer $TOKEN" \
  "http://localhost:5000/api/v1/sales-orders/records?pageSize=200&cursor=eyJDIjoi..."
```

- `links.next` contains the URL of the next page. On the last page, `nextCursor` is null.
- The cursor is a keyset on `(CreatedAt, Id)`. Every page has the same cost, and concurrent inserts do not move rows between pages.
- Cursors require the default order `CreatedAt DESC, Id DESC`. `sort` with `cursor` returns `400`.

### Optimistic concurrency

Single-record `GET`, `POST` and `PATCH` responses have an opaque `ETag`. Use the tag of an unexpanded record for conditional writes: the tag of an expanded response also depends on the related records. A `PUT` response has no `ETag` ([RFC 9110 §9.3.4](https://www.rfc-editor.org/rfc/rfc9110.html#section-9.3.4)): fetch the record before the next conditional edit.

```bash
curl -X PATCH http://localhost:5000/api/v1/sales-orders/records/gAOPLyJDI5UU \
  -H "Authorization: Bearer $TOKEN" \
  -H 'If-Match: "gAOPLyJDI5UU-638912736000000000"' \
  -H 'Content-Type: application/json' \
  -d '{"Total":91.0}'
```

| Header, in order of evaluation | Comparison | Result                                                    |
| ------------------------------ | ---------- | --------------------------------------------------------- |
| `If-Match`                     | Strong     | Mismatch: `412`                                           |
| `If-None-Match`                | Weak       | Match: empty `304` on reads, `412` on writes              |

A wildcard matches an existing resource. Both headers are optional. Without `If-Match`, a write that loses a race returns `409`.

Record reads have `Cache-Control: private, no-cache`. Authentication responses have `no-store`. The OpenAPI document has its own `ETag`.

### Bodies

Send a UTF-8 object with `Content-Type: application/json`, keyed by field name. Comments, duplicate keys and trailing commas are rejected. For files use `multipart/form-data`. Record writes also accept `application/x-www-form-urlencoded`.

`PATCH` merges the supplied fields atomically. JSON Patch (`application/json-patch+json`) returns `415`. JSONPath is not supported.

```bash
curl -X POST http://localhost:5000/api/v1/sales-orders/records \
  -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{"OrderNo":"SO-100001","Total":88.4}'
```

Values for server-owned and read-only fields are ignored.

## Transactions

`POST /api/transaction/v1/execute` runs up to 128 operations across tables in one call.

```json
{
  "transaction": true,
  "operations": [
    { "op": "create", "apiName": "sales-orders", "value": { "OrderNo": "SO-100002" } },
    { "op": "update", "apiName": "customers", "recordId": "T7mQ2xR9vLbK", "value": { "Name": "Ada" } },
    { "op": "delete", "apiName": "order-tags", "recordId": "b8Xk2mQ9pLwR" }
  ]
}
```

| `transaction`     | Behavior                                                                       |
| ----------------- | ------------------------------------------------------------------------------ |
| `false` (default) | Each operation commits separately. An error does not undo earlier operations.   |
| `true`            | One database transaction. The first error rolls back the batch.                |

Validation, method switches and access rules are those of the single-record routes. Body limit: 4 MB. Unknown members, an unknown `op`, or `update`/`delete` without `recordId` return `400` before any operation runs.

A failure adds `index` (failing operation) and `completed` (operations committed before it):

```json
{
  "type": "urn:baseport:problem:not-found",
  "status": 404,
  "detail": "'no-such-table' is not a published table.",
  "errors": ["'no-such-table' is not a published table."],
  "index": 2,
  "completed": [{ "index": 0, "id": "T7mQ2xR9vLbK" }, { "index": 1, "id": "b8Xk2mQ9pLwR" }]
}
```

`completed` is empty when `transaction` is `true`.

## Other routes

| Routes                    | Reference                                                    |
| ------------------------- | ------------------------------------------------------------ |
| `/api/v1/files/{bucket}`  | [Files and uploads](/docs/files#uploading)                   |
| `/api/auth/v1`            | [End user accounts](/docs/authentication#end-user-accounts)  |
| `/api/hooks/{actionId}`   | [Webhooks](/docs/actions#webhooks)                           |
| `/api/mcp`                | [MCP and agent skill](/docs/mcp)                             |

## Forms

These routes have an [audience](/docs/forms#who-can-use-a-form) and [rate limits](/docs/forms#rate-limits) per form.

| Method | Route                                       |
| ------ | ------------------------------------------- |
| `GET`  | `/api/forms/{formId}/schema`                |
| `GET`  | `/api/forms/{formId}/list`                  |
| `GET`  | `/api/forms/{formId}/form`                  |
| `POST` | `/api/forms/{formId}/form`                  |
| `GET`  | `/api/forms/{formId}/reference/{fieldName}` |
| `GET`  | `/f/{formId}`                               |

## Errors

Errors are [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem documents, served as `application/problem+json`:

```json
{
  "type": "urn:baseport:problem:validation-failed",
  "title": "Validation failed",
  "status": 422,
  "detail": "Field 'Total' is required.",
  "instance": "/api/v1/sales-orders/records",
  "errors": ["Field 'Total' is required."],
  "invalid": ["Total"],
  "pointers": ["/Total"]
}
```

`errors`, `invalid` and `pointers` extend the standard members. `invalid` contains the rejected field names. `pointers` contains the same fields as [JSON Pointers](https://www.rfc-editor.org/rfc/rfc6901.html), for JSON record validation. All errors under `/api/v1`, `/api/auth/v1` and `/api/transaction` use this format.

| Status | Meaning                                                                           |
| ------ | --------------------------------------------------------------------------------- |
| `401`  | Missing or invalid credentials. Check the `WWW-Authenticate` challenge.             |
| `404`  | Missing record, missing table, or a table with its API off.                       |
| `405`  | Method unavailable. Check `Allow`.                                                |
| `406`  | The requested representation is unavailable. Check `Accept`.                      |
| `409`  | Conflict with stored data: a duplicate unique value, or a concurrent write.       |
| `412`  | A precondition failed. Read the current representation before retrying.            |
| `413`  | Body over the route's limit.                                                      |
| `415`  | Unsupported media type, character encoding or file type.                           |
| `422`  | Record validation failed. Correct the invalid fields before retrying.             |
| `429`  | Rate limit reached or request queue full. Wait for the `Retry-After` interval.   |
| `503`  | Subscriber limit reached on `/subscribe` (1,000 per instance). `Retry-After: 30`. |
| `507`  | Upload storage full or disk space low.                                            |

Record reads and record writes have separate queues for all tables and clients. Transactions use the write queue. Each queue has a maximum of 64 waiting requests. If a queue is full: `429` with `Retry-After: 1`, and the operation is not started. Reduce concurrency if this response repeats.

## Endpoint retirement

No public endpoint has a scheduled retirement. The responses of a route with a scheduled retirement contain these headers:

| Header                                                             | Value                                         |
| ------------------------------------------------------------------ | --------------------------------------------- |
| [`Deprecation`](https://www.rfc-editor.org/rfc/rfc9745.html)       | Deprecation date: `@` followed by Unix seconds |
| [`Sunset`](https://www.rfc-editor.org/rfc/rfc8594.html)            | Retirement time, an HTTP date in GMT          |
| `Link` with `rel="deprecation"`                                    | URL of the migration guide                    |

The route is available until the sunset date.
