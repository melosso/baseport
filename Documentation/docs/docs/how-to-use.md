---
title: How to use Baseport
description: "Create a table, publish it and call its REST API"
---

# How to use Baseport

Create a table, publish it, and read and write its records over HTTP.

## 1. Create a table

Add a table and its fields under **Tables**. The type of a field determines its storage and validation. See [Tables and fields](/docs/tables-and-fields).

## 2. Publish it

Tables are private by default. On the table's API panel, set an **API name** and turn on **API enabled**. The API name is part of the URL and is independent of the console name.

## 3. Issue a token

Open an account under **Authentication** and generate an API token with an expiry date. The token is displayed once. Use a `consumer` account: it has no console access.

## 4. Call it

```bash
curl -H "Authorization: Bearer $TOKEN" \
  "http://localhost:5000/api/v1/sales-orders/records?pageSize=5"
```

```json
{
  "rows": [
    {
      "id": "unique-id",
      "createdAt": "2026-08-20T09:14:00Z",
      "updatedAt": "2026-08-20T09:14:00Z",
      "data": {
        "OrderNo": "SO-100000",
        "Total": 421.5
      },
      "links": {
        "self": "/api/v1/sales-orders/records/unique-id",
        "collection": "/api/v1/sales-orders/records"
      }
    }
  ],
  "page": 1,
  "pageSize": 5,
  "total": 294000,
  "totalPages": 58800,
  "hasMore": true
}
```

Writes use the same path. See the [Web APIs reference](/docs/api) for all routes.

## 5. Subscribe to changes

```bash
curl -N -H "Authorization: Bearer $TOKEN" \
  http://localhost:5000/api/v1/sales-orders/subscribe
```

```
event: record
data: {"action":"create","id":"unique-id","record":{"OrderNo":"SO-100000"}}
```

Every write to the table sends one Server-Sent Event. A record id at the end of the path limits the stream to that record.

## API switches

| **API enabled** switch | Response when off                          |
| ---------------------- | ------------------------------------------ |
| Account                | `401`                                      |
| Table                  | `404`, identical to a table that is missing |

[Access rules](/docs/access-rules) limit the records per caller.

## Demo data

`./POPULATE.sh` (source checkout) creates products, customers, orders and order lines with references: about 294,000 rows in 20 seconds. `SCALE=0.05` creates 15,000 rows. The script also creates ten public forms and the **Sales desk** app, and turns on public sign-in.
