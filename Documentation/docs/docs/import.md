---
title: Import
description: "Create a table from a file or an API, import records, and keep a table in sync with a remote source"
---

# Import

| Import                                              | Location                        | Route                                         |
| --------------------------------------------------- | ------------------------------- | --------------------------------------------- |
| New table from a file                               | **Tables > Import**             | `POST /api/_admin/tables/import`              |
| Records into an existing table                      | Table menu > **Import records** | `POST /api/_admin/tables/{id}/records/import` |
| New or existing table from an API or a SQL database | **Tables > Import from API**    | `POST /api/_admin/imports`                    |
| Scheduled copy of an API or a SQL table             | **Settings > Jobs > Clones**    | `/api/_admin/clones`                          |

## File formats

| Format    | Detection           | Rows                                                  |
| --------- | ------------------- | ----------------------------------------------------- |
| JSON      | `.json`, `.jsonl` or `.ndjson` extension | The largest array of objects at any depth, objects keyed by id, an array of arrays with a header row, or one object per line |
| XML       | `.xml` extension    | Repeated elements, nesting up to 4 levels             |
| Delimited | Any other extension | Header row plus rows; delimiter `,`, `;`, tab or pipe  |

| Limit     | Value            |
| --------- | ---------------- |
| File size | 8 MB             |
| Rows      | 5,000 per import |

- Encoding: set by a UTF-8 or UTF-16 byte order mark. Without one, UTF-8, or Windows-1252 if the file is not valid UTF-8.
- JSON accepts comments and trailing commas.
- For objects keyed by id, the key is stored in `id` if the object has no `id` member.

## New table from a file

The table name defaults to the file name. Field names are derived from the column headers: non-alphanumeric characters become `_`, and leading underscores are removed ([reserved](/docs/tables-and-fields#field-names)). An `id` column becomes a field named `id`, separate from the record id. Field types are inferred from the first 200 rows:

| Column values                                                          | Field type                                            |
| ---------------------------------------------------------------------- | ----------------------------------------------------- |
| All `true`/`false`                                                     | `boolean`                                             |
| All numeric                                                            | `number`                                              |
| All parseable dates                                                    | `date` (10 characters or fewer), otherwise `datetime` |
| All e-mail addresses                                                   | `email`                                               |
| All `http://` or `https://`                                            | `url`                                                 |
| 2 to 12 distinct values, each used at least twice, up to 48 characters | `select`                                              |
| All objects                                                            | `json`                                                |
| All arrays                                                             | `array`                                               |
| Anything else                                                          | `text`                                                |

A column with a value in every sampled row becomes **Required**, except booleans.

The members of a `json` field and of an `array` of objects are inferred with the same rules, up to 3 levels deep. If a member key is not a valid field name, that object or array has no schema.

The preview contains the inferred fields, the first five mapped rows and the validation errors. **Also import the rows** imports the rows in the same request.

## Records into an existing table

Columns match fields by name, by label, or by the derived field name, case-insensitively. Server-computed fields are not matched. A file without a matching column is refused. The error contains its first headers.

Every row is validated like an API write, including unique values within the file. If any row fails, nothing is written. The response contains up to 20 failing rows with their errors.

Proxy tables cannot receive imports.

## Secrets

**Settings > Secrets** contains credentials for outbound requests. The console displays the name, last change and last use of a secret, never its value. A secret that a connection uses cannot be deleted.

Values are encrypted with the key ring in `keys/`. After a restore without `keys/`, enter them again.

## Connections

**Settings > Connections** contains the remote sources for imports and clones.

| Setting        | Values                                                                                                         |
| -------------- | -------------------------------------------------------------------------------------------------------------- |
| Base URL       | `http` or `https`, no credentials in the URL. Private addresses need **Allow private targets**                 |
| Protocol       | `rest`, `odata`, `baseport` for another Baseport instance, or `sqlite`, `sqlserver`, `postgres` for a database |
| Authentication | None, bearer token, basic, or a named header. The credential is a secret                                       |
| Headers        | Up to 20, one per line. `{{name}}` sends a secret                                                              |

**Test** reads the first page. For a Baseport or SQL connection, **Test** displays the tables.

## From a SQL database

The only setting of a SQL connection is its connection string, stored as a secret.

| Database   | Requirements                                                                                   | Read-only access                   | Snapshot                                                       |
| ---------- | ---------------------------------------------------------------------------------------------- | ---------------------------------- | -------------------------------------------------------------- |
| SQLite     | An absolute file path (`Data Source=/srv/erp.db`). Baseport's own database is refused          | `Mode=ReadOnly`                    | One read transaction                                           |
| PostgreSQL | Private addresses need **Allow private targets**                                               | `READ ONLY` transaction            | `REPEATABLE READ` transaction                                  |
| SQL Server | Private addresses need **Allow private targets**                                               | `ApplicationIntent=ReadOnly`       | `SNAPSHOT` isolation if the database has `ALLOW_SNAPSHOT_ISOLATION ON`, otherwise `READ COMMITTED` |

A mirror from SQL Server without `SNAPSHOT` isolation is refused, unless the clone has **Allow reads without snapshot isolation (SQL Server)** on.

The table is selected from the database catalog (`schema.table` for SQL Server and PostgreSQL). It needs a single-column primary key. Rows are read in pages of 500 in primary key order. The row, page and time limits of an [API import](#from-an-api) apply.

| Source type                                         | Field type |
| --------------------------------------------------- | ---------- |
| Integers, decimals, floats                          | `number`   |
| `money`                                             | `currency` |
| `bit`, `boolean`                                    | `boolean`  |
| `date`                                              | `date`     |
| `datetime`, `datetime2`, `timestamp`, `timestamptz` | `datetime` |
| `char`, `varchar`, `nvarchar`, `uuid`, `time`       | `text`     |
| `text`, `nvarchar(max)`, `xml`                      | `longtext` |

Other columns (binary, `json`/`jsonb`, arrays, spatial) require a choice on the preview: **Store as text** or **Skip**. An import or clone does not run until each has one.

## From an API

The path is relative to the base URL. For a Baseport connection, the path is the API name of the table, and `sourceId` contains the remote record id.

The fields are inferred from the first page with the rules for files. **Records at** sets the path of the list (`data/items`) if it is not detected. The import runs in the background. The console displays the result.

Paging is detected from the first response or set explicitly:

| Paging      | Recognized by                                                                                     |
| ----------- | ------------------------------------------------------------------------------------------------- |
| OData       | `@odata.nextLink`, or `$skip` if the server omits it                                              |
| Link header | `Link: <...>; rel="next"`                                                                         |
| Next URL    | `next`, `nextLink`, `next_page_url`, `links.next`, `_links.next.href`, `paging.next`, `meta.next` |
| Cursor      | `nextCursor`, `next_cursor`, `nextPageToken`, `next_page_token`, `continuationToken`              |
| Page number | `page` with `totalPages`, `total_pages` or `last_page`                                            |
| Offset      | `offset` or `skip` with `total`, `count` or `totalCount`                                          |

| Limit         | Value               |
| ------------- | ------------------- |
| Rows          | 100,000 per run     |
| Pages         | 2,000 per run       |
| Page size     | 10 MB               |
| Response time | 30 seconds per page |

A next page on another origin stops the run before a credential is sent. A repeated page ends the run.

## Clones

A clone repeats an import on a schedule, into an existing table. For a SQL connection, **Columns** contains the columns that require a choice.

| Mode   | Effect                                                              |
| ------ | ------------------------------------------------------------------- |
| Upsert | Adds new records and updates changed ones, matched on the key field |
| Mirror | Upsert, then deletes records that are not in the source             |
| Append | Adds every record on every run                                      |

A mirror applies only a complete fetch, in one transaction. It refuses to delete more than half the table unless **Allow a mirror to delete more than half the table** is on. Rows that fail validation are skipped. The run displays them. Each clone has one active run at a time. **Run now** queues a run immediately.
