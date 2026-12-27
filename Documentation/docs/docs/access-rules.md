---
title: Access rules
description: "Per record create, read, update and delete rules, evaluated by SQLite"
---

# Access rules

Access rules restrict records per caller. Each table has a **create**, **read**, **update** and **delete** rule on its access panel. Each rule is a SQLite boolean expression. An empty rule is no restriction: every caller with API access can use every row.

```sql
_ROW_.owner = _USER_.id
```

## References

| Reference       | Resolves to                                                                   |
| --------------- | ----------------------------------------------------------------------------- |
| `_USER_.id`     | Id of the calling account.                                                    |
| `_USER_.role`   | Role of the calling account: `admin`, `consumer` or `user`.                   |
| `_USER_.scope`  | Customer scope of the calling account. `NULL` if the account has none.        |
| `_ROW_.<field>` | A field on the stored record. `NULL` on create.                               |
| `_REQ_.<field>` | A field in the request body.                                                  |

References become `json_extract` calls and bound parameters. The rest of the expression is passed to SQLite unchanged. Any expression that is valid in a SQLite `WHERE` clause is accepted.

```sql
_ROW_.status = 'open' AND _ROW_.owner = _USER_.id
```

```sql
_REQ_.total < 1000
```

```sql
_USER_.role = 'consumer'
```

The last example refuses end-user JWTs and allows service tokens.

## Evaluation

| Operation                   | Rule result `false` or `NULL` |
| --------------------------- | ----------------------------- |
| List (`GET /records`)       | Row omitted from the result   |
| Get, create, update, delete | `403`                         |
| Live updates (SSE)          | Event not delivered           |

A rule that refers to a deleted record is a refusal. Live updates read the rule for every event: a changed rule applies to open streams. Relation expansion, transactions and the wire views apply the same rules.

## Per-customer scope

To limit each account to one customer's rows, set the account's **Scope** (for example `ACME`) and choose a **Scope by** field on the endpoint. The field must be a text, select or reference field.

On a scoped endpoint:

- lists, gets, live updates and the wire views return the rows with a field value equal to the caller's scope;
- a create stores the caller's scope in the field and ignores the submitted value;
- an update cannot change the field, and update or delete of another customer's row is `403`;
- an account without a scope sees no rows and cannot create.

The scope applies in addition to the four rules. The field is read-only in the OpenAPI document. A form on a scoped table requires [sign-in](/docs/forms#who-can-use-a-form).

## Field rules

A field can have a **read rule** and a **write rule**, set in the field editor. They use the references and syntax of the table rules.

- A read rule that is `false` for a record removes the field from that record in lists, gets, write responses, expansions and live updates. On the wire views the column reads `NULL`. A read rule cannot use `_REQ_`.
- A write rule is checked when a request sets the field. `false` returns `403`. A `PUT` replaces every field and is checked against every write rule.
- A field with a read rule cannot be used in `filter` or `sort`, and search skips it.

```sql
_USER_.role = 'consumer'
```

A calculated or derived field does not inherit the read rule of its source fields. Set the same read rule on it.

## Validation

Rules are validated when the table is saved. The save is refused for:

- an unknown field name or alias (only `_USER_`, `_ROW_` and `_REQ_`);
- `;`, comments (`--`, `/*`), `{` or `}`;
- parameter markers (`?`, `$`, `:`, `@`) outside a quoted string;
- an unclosed quote or bracket, or unbalanced parentheses;
- `_USER_`, `_ROW_` or `_REQ_` inside a quoted string;
- anything SQLite rejects.

## Console and wire access

- The console (`/api/_admin/*`) is not filtered.
- The Postgres and TDS listeners apply the read rules. See [Visible data](/docs/postgres-and-tds#visible-data).
