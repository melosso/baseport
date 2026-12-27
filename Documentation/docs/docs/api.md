---
title: Web APIs reference
description: "Published routes, parameters and responses"
---

# Web APIs reference

Every route under `/api/v1` requires a bearer token: an account's API token or a JWT from a sign-in.

```
Authorization: Bearer <token>
```

The OpenAPI document names them `ApiToken` (account token) and `UserJwt` (end-user sign-in, present while public authentication is on).

## OpenAPI document

Each instance publishes an OpenAPI 3.2 document at `/api/openapi.json`, rendered at `/docs`. Turning it off in **Settings** makes the document return `404`; the `/api/v1` routes are unaffected.

The document covers records, end-user authentication, buckets and transactions, each while its switch is on. Responses carry an `ETag`; `If-None-Match` returns `304`. `info.version` is the Baseport version. Limit: 60 requests per minute per client, shared with `/api/auth/v1/jwks.json`.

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

::: warning
The server closes a stream on a restart and when the client falls more than 256 events behind. Missed events are not sent again. To recover without a gap:

1. Open a new stream and wait for the response headers. They arrive when the subscription is active.
2. Reload the records.
3. Apply the events of the new stream by record ID. A change made during the reload can be in both.
:::

A table can only return values if both the endpoint and the method for said endpoint is enabled. Send an authenticated `OPTIONS` request to the collection or an individual record to discover them. A `204` response has no body. Its `Allow` header lists the methods available to your key. When you can patch a record, `Accept-Patch` lists the supported request formats as described in [RFC 5789](https://www.rfc-editor.org/rfc/rfc5789.html#section-3.1).

Create returns `201` with the new record's URI in `Location`. Delete returns `200` with the deleted ID. Repeating the delete returns `404` and leaves the record absent.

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

Every collection endpoint is paged.

### Cursor paging

`page` suits interactive grids. Full-table walks use `nextCursor`:

```bash
curl "http://localhost:5000/api/v1/sales-orders/records?pageSize=200" -H "Authorization: Bearer $TOKEN"
# -> { "rows": [...], "nextCursor": "eyJDIjoi..." }

curl "http://localhost:5000/api/v1/sales-orders/records?pageSize=200&cursor=eyJDIjoi..." -H "Authorization: Bearer $TOKEN"
```

`links.next` contains the same URL. The walk ends when `nextCursor` is null.

The cursor is a keyset on `(CreatedAt, Id)` of the previous page's last row: every page has the same cost, and concurrent inserts do not shift rows between pages.

Cursors apply to the default `CreatedAt DESC, Id DESC` order only; `sort` with `cursor` returns `400`.

### Optimistic concurrency

Single-record `GET`, `POST` and `PATCH` responses carry an opaque `ETag`. Use the tag from an unexpanded record for conditional writes. A tag from an expanded response also covers its related data. Record timestamps use UTC.

**Updating clients that use PUT** — Baseport transforms the input into a record envelope, so the `PUT` response retains its JSON body and omits the validator per [RFC 9110 §9.3.4](https://www.rfc-editor.org/rfc/rfc9110.html#section-9.3.4). Fetch the record again before the next conditional edit.

```bash
curl -X PATCH http://localhost:5000/api/v1/sales-orders/records/gAOPLyJDI5UU \
  -H "Authorization: Bearer $TOKEN" \
  -H 'If-Match: "gAOPLyJDI5UU-638912736000000000"' \
  -H 'Content-Type: application/json' \
  -d '{"Total":91.0}'
```

`If-Match` is optional. `Record.UpdatedAt` is a concurrency token in the `UPDATE`'s `WHERE` clause, so a write that loses a race returns `409` without a precondition. `If-Match` reports the conflict before the write is attempted.

Baseport checks `If-Match` first using strong comparison. A mismatch returns `412`. Next, `If-None-Match` uses weak comparison. A match returns an empty `304` on reads or `412` on writes. A wildcard matches an existing resource.

Record reads use `Cache-Control: private, no-cache` so clients revalidate before reuse. Authentication responses use `no-store`. The OpenAPI document supports revalidation with its own ETag. See [RFC 9111](https://www.rfc-editor.org/rfc/rfc9111.html#section-5.2.2).

### Bodies

Send a UTF-8 object with `Content-Type: application/json`, keyed by field name. Comments, duplicate keys and trailing commas are rejected. For files use `multipart/form-data`. Record writes also accept `application/x-www-form-urlencoded`.

`PATCH` merges the supplied fields atomically. An invalid patch leaves the record unchanged. JSON Patch operation arrays (`application/json-patch+json`) receive `415`. Filtering uses the field predicates above. JSONPath expressions are unsupported.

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
| `false` (default) | Each operation commits on its own; an error leaves earlier operations applied. |
| `true`            | One database transaction; the first error rolls back the batch.                |

Each operation passes the same validation, method switches and access rules as the single-record routes. Body limit: 4 MB. Unknown members, an unknown `op`, or `update`/`delete` without `recordId` return `400` before any operation runs.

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

## Files

| Method   | Route                           |
| -------- | ------------------------------- |
| `POST`   | `/api/v1/files/{bucket}`        |
| `GET`    | `/api/v1/files/{bucket}/{name}` |
| `DELETE` | `/api/v1/files/{bucket}/{name}` |

Buckets are declared in Settings. See [Files and uploads](/docs/files).

## End user authentication

Available when public authentication is on. See [Authentication](/docs/authentication).

| Method   | Route                          |
| -------- | ------------------------------ |
| `POST`   | `/api/auth/v1/register`        |
| `POST`   | `/api/auth/v1/login`           |
| `POST`   | `/api/auth/v1/anonymous`       |
| `POST`   | `/api/auth/v1/refresh`         |
| `POST`   | `/api/auth/v1/logout`          |
| `GET`    | `/api/auth/v1/status`          |
| `POST`   | `/api/auth/v1/change_password` |
| `DELETE` | `/api/auth/v1/delete`          |
| `GET`    | `/api/auth/v1/jwks.json`       |

Body limit: 16 KB. Unknown members return `400`.

## Forms

Anonymous, per form, rate limited. See [Forms and embeds](/docs/forms).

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

`errors` and `invalid` extend the standard members. `invalid` lists the rejected field names. For JSON record validation, `pointers` lists the same field locations as [RFC 6901 JSON Pointers](https://www.rfc-editor.org/rfc/rfc6901.html). All errors under `/api/v1`, `/api/auth/v1` and `/api/transaction` use this format.

| Status | Meaning                                                                           |
| ------ | --------------------------------------------------------------------------------- |
| `401`  | Missing or invalid credentials. Check the `WWW-Authenticate` challenge.             |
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

A table with its API off returns `404`, identical to a missing table. A disabled method returns `405` with an `Allow` header.

Record reads and writes have separate queues shared across all tables and clients. Transactions share the write queue. Each queue holds up to 64 waiting requests so bursts of traffic leave room for the console. When a queue fills, Baseport returns `429` with `Retry-After: 1` before starting the operation. Wait at least one second before retrying and reduce concurrency if this happens repeatedly.


## Endpoint retirement

No public endpoint currently has a scheduled retirement. When a migration is scheduled, the affected route will include the following headers.

- [`Deprecation`](https://www.rfc-editor.org/rfc/rfc9745.html) gives the deprecation date as `@` followed by Unix seconds.
- [`Sunset`](https://www.rfc-editor.org/rfc/rfc8594.html) gives the planned retirement time as an HTTP date in GMT.
- `Link` with `rel="deprecation"` points to the migration guide.

Clients can continue using the endpoint during the transition. Migrate before the sunset date.
