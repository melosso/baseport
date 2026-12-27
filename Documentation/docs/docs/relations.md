---
title: Relations
description: "Reference fields, relationship types and expansion"
---

# Relations

A `reference` field stores the id of one record in a target table as a string. The target table is set when the field is created.

```json
{ "OrderNo": "SO-100000", "Customer": "T7mQ2xR9vLbK" }
```

An id without a matching record in the target table returns `422`.

## Relationship types

The table that contains the reference field determines the relationship.

| Type         | Model                                                           |
| ------------ | --------------------------------------------------------------- |
| One to many  | Reference on the "many" side: a `Customer` field on **Orders**. |
| One to one   | A one to many reference with **Unique**.                        |
| Many to many | A junction table with two references.                           |

Many to many, orders and tags:

| Table     | Fields                                                   |
| --------- | -------------------------------------------------------- |
| Orders    | `OrderNo` and other order fields                         |
| Tags      | `Name`                                                   |
| OrderTags | `Order` (reference to Orders), `Tag` (reference to Tags) |

To read the tags of an order, request OrderTags with a filter on `Order` and `expand=Tag`.

## Links

Every record in an API response has a `links` block with `self`, `collection` and one entry per reference field:

```json
{
  "id": "gAOPLyJDI5UU",
  "data": { "OrderNo": "SO-100000", "Customer": "T7mQ2xR9vLbK" },
  "links": {
    "Customer": "/api/v1/customers/records/T7mQ2xR9vLbK",
    "self": "/api/v1/sales-orders/records/gAOPLyJDI5UU",
    "collection": "/api/v1/sales-orders/records"
  }
}
```

A reference is included if the target table is published and allows `GET`.

## Expanding a reference

`expand` includes the referenced record in the same response:

```bash
curl -H "Authorization: Bearer $TOKEN" \
  "http://localhost:5000/api/v1/sales-orders/records?expand=Customer"
```

```json
{
  "id": "gAOPLyJDI5UU",
  "data": { "OrderNo": "SO-100000", "Customer": "T7mQ2xR9vLbK" },
  "expanded": {
    "Customer": { "id": "T7mQ2xR9vLbK", "data": { "Name": "Ada Byrne" } }
  }
}
```

Multiple fields are comma-separated. A name that is not an expandable reference field returns `400`.

Expansion is one level deep and is available on list and single-record reads.

## Access rules on the target

Expansion applies the read rule of the target table. A target that the caller cannot read is omitted from `expanded`. The response includes the parent record and its `links` entry.

## Deleting a referenced record

Deleting a record does not change the records that refer to it. Reads of those records succeed and omit the target from `expanded`. **Updates fail**, including updates to other fields, because an update validates the whole record:

```json
{
  "status": 422,
  "detail": "Customer references a record that doesn't exist.",
  "invalid": ["Customer"]
}
```

Delete or change the referring records before you delete their target. A [scheduled query](/docs/sql-and-queries) can find records with a missing target.
