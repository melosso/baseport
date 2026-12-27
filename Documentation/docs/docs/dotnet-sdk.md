---
title: .NET SDK
description: "Typed .NET client for records, storage, auth and live updates"
---

# .NET SDK

`Baseport.Client` is a typed client for the `/api/v1` routes. It targets `net8.0` and supports MAUI, WPF, Avalonia and ASP.NET Core hosts.

```bash
dotnet add package Baseport.Client
```

## Registration

```csharp
services.AddBaseport(o =>
{
    o.BaseUrl = "http://localhost:5000";
    o.ApiToken = builder.Configuration["Baseport:ApiToken"];
});
```

`AddBaseport` registers `IBaseportClient` as a singleton over `IHttpClientFactory`. For end-user sessions, omit `ApiToken` and call `LoginAsync`. The client refreshes the token one minute before expiry.

## Records

`Records()` takes the table's API name.

```csharp
public sealed record SalesOrder(string OrderNo, decimal Total);

var orders = client.Records("sales-orders");

var id = await orders.CreateAsync(new { OrderNo = "SO-100001", Total = 88.4m });

var page = await orders.ListAsync(query: "SO-1000", pageSize: 25);
foreach (var row in page.Rows)
    Console.WriteLine(row.As<SalesOrder>()?.OrderNo);

await orders.UpdateAsync(id, new { Total = 91.0m });
await orders.DeleteAsync(id);
```

`As<T>()` deserializes the record's `data`.

## Full-table walks

```csharp
await foreach (var row in orders.WalkAsync(pageSize: 200, cancellationToken: ct))
    Process(row.As<SalesOrder>());
```

`WalkAsync` uses [cursor paging](/docs/api#cursor-paging). The cost of numbered pages increases with the page number.

## Optimistic concurrency

Each record has an `ETag`. A write with an outdated `ETag` is refused:

```csharp
var order = await orders.ReadAsync(id);

try
{
    await orders.UpdateAsync(id, new { Total = 91.0m }, order.ETag);
}
catch (BaseportException e) when (e.IsPreconditionFailure)
{
    // re-read and merge
}
```

The `ETag` is optional. Without it, a write that loses a race fails with `e.IsConflict`. See [Optimistic concurrency](/docs/api#optimistic-concurrency).

## Errors

Failures throw `BaseportException`. `Detail`, `InvalidFields` and the predicates are read from the problem document:

```csharp
catch (BaseportException e) when (e.IsValidationFailure)
{
    // e.InvalidFields contains the rejected fields
}
catch (BaseportException e) when (e.IsConflict)
{
    // duplicate unique value, or a lost race
}
```

## Live updates

```csharp
await foreach (var change in orders.SubscribeAsync(ct))
    Console.WriteLine($"{change.Action} {change.Id}");
```

A record id limits the stream to one record. Read rules apply to events.

::: warning
The loop ends without an error if the server closes the stream, for example on a restart or if more than 256 events are waiting. The client does not reconnect. Missed events are not sent again. Subscribe again and reload the records after the new subscription starts. The client does not expose the start of a subscription: also reload at intervals if every change matters.
:::

## Files

```csharp
var stored = await client.Storage
    .Bucket("avatars")
    .UploadAsync("photo.png", "image/png", stream, ct);
```

`stored.Url` is the public file URL. See [Files and uploads](/docs/files).

## Token verification only

A service that only verifies Baseport JWTs does not need this package. Configure `AddJwtBearer` with `/api/auth/v1/jwks.json` and the issuer and audience from **Settings > Authentication**.
