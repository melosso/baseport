---
title: SQL and scheduled queries
description: "Read-only SQL console, saved queries, and scheduled queries with webhooks"
---

# SQL and scheduled queries

The **SQL** console runs read-only queries against the live database. **Execute** runs the text in the editor, saved or not.

The browser keeps a new query you have not saved. Select **New query** again to start over. Signing out removes it. Double-click an error to copy it.

## Accepted statements

One statement that starts with `SELECT`, `PRAGMA`, `EXPLAIN`, `WITH` or `VALUES`. A trailing `;` is allowed. The connection is `query_only`. A SQLite authorizer allows only pragmas that read, such as `table_info` and `journal_mode` without an argument.

| Limit           | Value      |
| --------------- | ---------- |
| Rows per result | 200        |
| Statement time  | 10 seconds |

## Tables and columns

Each table is also a view under its own name, with its fields followed by the system columns `_created_at`, `_updated_at` and `_id`. Quote a name that contains anything other than letters, digits and underscores, such as `"stock-levels"`. Reference fields join on `_id`:

```sql
SELECT c.Country, COUNT(DISTINCT o._id) AS orders
FROM Orders o
JOIN Customers c ON c._id = o.Customer
GROUP BY c.Country;
```

See [Visible data](/docs/postgres-and-tds#visible-data) for queries written with the earlier column names.

The `_records` table contains the records of all tables. Field values are in `JsonData` and are read with the SQLite JSON1 functions:

```sql
SELECT json_extract(JsonData, '$.OrderNo')  AS order_no,
       json_extract(JsonData, '$.Total')    AS total,
       CreatedAt
FROM _records
WHERE TableId = 'Kf3nQ8xR2vLm'
ORDER BY CreatedAt DESC;
```

Each indexable field has a generated column with an index, named `g_<fieldId>`. SQLite uses the index if the expression matches the generated column exactly. Other `json_extract` queries scan the table.

The console sends statements in the body of `POST /api/_admin/fragments/sql`. Access logs do not contain them. The response headers are `X-Row-Count`, `X-Column-Count` and `X-Truncated`.

::: warning
[Access rules](/docs/access-rules) do not apply to the console. An operator can read every table, including `_users` and `_settings`.
:::

## Scheduled queries

A saved query with a cron expression runs on a schedule. Five- and six-field expressions, `@daily` and `@hourly` are accepted:

```
0 7 * * *      07:00 every day
0 0 7 * * *    the same, with an explicit seconds field
@hourly
```

With a **webhook URL**, each run sends its result with `POST`:

```json
{
  "query": "Daily revenue",
  "ranAt": "2026-08-20T07:00:00Z",
  "columns": ["day", "total"],
  "rows": [["2026-08-19", "4210.50"]]
}
```

Without a URL, the console displays the row count of the run. **Run now** runs the query immediately. A paused query retains its cron expression.

### Validation

| Check                                                | On save | At run time |
| ---------------------------------------------------- | ------- | ----------- |
| SQL is read-only and a single statement              | yes     | yes         |
| Cron parses                                          | yes     |             |
| Webhook URL resolves, and is not private or loopback | yes     | yes         |

The [outbound restrictions](/docs/proxy-tables#outbound-restrictions) apply to the webhook. A failed run is recorded on the query and does not stop other jobs.
