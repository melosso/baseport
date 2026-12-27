---
title: Tables and fields
description: "Field types, constraints and server-computed values"
---

# Tables and fields

Tables are managed under **Tables** in the console. Records are stored as JSON in one shared table. Baseport maintains the indexes. Each record has a random 12-character id.

## Field types

A field's type determines the accepted values on write and the form control.

| Group        | Types                                                              |
| ------------ | ------------------------------------------------------------------ |
| Text         | `text`, `longtext`, `richtext`, `slug`, `email`, `url`, `password` |
| Numbers      | `number`, `currency`                                               |
| Time         | `date`, `datetime`, `time`                                         |
| Choice       | `boolean`, `select`, `multiselect`                                 |
| Structured   | `json`, `array`, `file`, `reference`                               |
| Server owned | `calculated`, `derived`, `systemid`                                |

`password` fields are hashed on write and excluded from every API response.

A `currency` field has an ISO 4217 code, which defaults to the instance currency. `date` and `datetime` are stored in UTC and rendered in the instance time zone. The currency and time zone are set in **Settings > Host** and are included in the schema of a published form.

## Field names

A field name starts with a letter and contains only letters, digits and underscores, up to 64 characters. A leading underscore is reserved for the system columns `_id`, `_created_at` and `_updated_at` in SQL. Creating or renaming a field with a leading underscore is refused. Names such as `id` and `created_at` are allowed.

Existing fields with a leading underscore remain valid. Proxy tables are exempt: their field names must match the remote API.

## Objects and lists

A `json` field contains an object. An `array` field contains a list. Without a schema, both accept any value.

With a schema, each member is a field with the same `Required`, `Min`, `Max`, `Pattern`, select option and reference validation as a top-level field. The schema is included in the OpenAPI document.

- The maximum nesting depth is three levels.
- `PATCH` merges an object member by member. `PUT` replaces the whole record.
- A key that the schema does not declare is rejected. Unknown top-level keys are ignored.
- Members cannot be `calculated`, `derived`, `systemid`, `slug` or `password`, and cannot be unique or an identifier.
- Sorting and filtering apply to top-level fields only.

## Constraints

Every field has `Label`, `HelpText`, `DefaultValue`, `Min`, `Max` and `Pattern`, and these switches:

- **Required**: rejects a write with an empty value.
- **Unique**: rejects a write that repeats a stored value.
- **Identifier**: the field that a lookup form matches on. Requires **Required**.
- **Hidden**: excluded from forms. Admins edit it in **Records**.
- **Read only**: displayed in a form, not editable.

Forms, the REST API and the console use the same validation.

**Unique** and **Identifier** are checked against stored data when the field is saved. If duplicates exist, the save is refused and the error contains the duplicates. Comparison is case-insensitive: `A-1` equals `a-1`.

`Pattern` is a regular expression with a 100 millisecond timeout. A pattern that is too slow on ordinary input is rejected when the field is saved.

## Schema

The **Schema** tab of a table lists its columns, SQL types and constraints, and shows them as a `CREATE TABLE` statement. The names match the ones you query on the **SQL** page.

The statement is for reference. Baseport keeps records as JSON and checks the constraints itself.

## Changing a field

- **Rename**: Baseport updates the stored values, expressions, access rules, imports, and the drafts and unpublished forms that use the field.
- **Delete**: refused while a rule, expression, import or form still uses the field. The error names each one.
- A published form keeps its fields. Unpublish it or publish a version without the field first.

## Allowed changes

**Allowed changes** limits how the value of a select field changes, such as an order status. It contains one value per line:

```
Pending > Confirmed, Cancelled
Confirmed > Shipped
```

Values without a line of their own are final. The limit applies to every update: console, API, forms, actions, imports and clones. To limit the value of a new record, use a write rule or a create rule.

## Server-computed fields

Client-supplied values for these types are ignored. Expressions are validated when the field is saved.

- `systemid`: a random short id assigned on create.
- `calculated`: a JavaScript expression over the record. Forms display the result.
- `derived`: a `calculated` field that forms do not display.

Adding one of these fields to a table fills it in for existing records.

## Publishing

The API of a table requires an **API name**: url-safe, unique and not a reserved word. Routes, OpenAPI tags and schema names derive from the API name. Renaming the table in the console does not change them.

The methods are set per table. A disabled method returns `405` and is not in the OpenAPI document.
