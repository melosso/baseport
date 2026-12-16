# Baseport.Client

Typed .NET client for the Baseport REST, auth, storage and realtime APIs.

## Install

```
dotnet add package Baseport.Client
```

## Usage

```csharp
using Baseport.Client;

var client = new BaseportClient("https://your-baseport-site.example");
await client.LoginAsync("user@example.com", "password");

var records = client.Records("orders");
var open = await records.ListAsync(filter: new Dictionary<string, string> { ["status"] = "open" });
var storage = client.Storage;

var ids = await client.ExecuteAsync(
[
    RecordOperation.Create("orders", new { status = "open" }),
    RecordOperation.Delete("orders", "abc123def456")
], transaction: true);
```

### Submit a local form with child rows

Get the revision and component IDs from the form schema. Keep the same key, session and payload when retrying after a lost response. For authenticated forms, sign in and omit `publicSession`.

```csharp
var key = Guid.NewGuid();
var session = Guid.NewGuid();
var receipt = await client.SubmitFormAsync("Kf3nQ8xR2vLm", "R6Y4J9yMRj8D",
    new { Reference = "A" },
    new Dictionary<string, IReadOnlyList<object>>
    {
        ["orderLines01"] = [new { Sku = "X" }, new { Sku = "Y" }]
    },
    key, publicSession: session,
    files: [new FormUpload("Document", "order.txt", "Example"u8.ToArray())]);
```

### Edit an owned record

Sign in with a user session. Keep the returned `FormRecord` for its ETag and published revision. Reuse the same record, payload and key for a retry after a lost response. On 412, reload the order and review the changes.

```csharp
var order = await client.GetFormRecordAsync("Kf3nQ8xR2vLm", "order0000001");
if (order.CanUpdate)
{
    var editKey = Guid.NewGuid();
    var lines = new Dictionary<string, IReadOnlyList<object>>
    {
        ["orderLines01"] = [new { op = "add", values = new { Sku = "BLUE", Quantity = 1 } }]
    };
    var saved = await client.UpdateFormRecordAsync("Kf3nQ8xR2vLm", order,
        new { Reference = "Customer PO 7" }, lines, editKey);
}
```

### With dependency injection

```csharp
services.AddBaseport(options =>
{
    options.BaseUrl = "https://your-baseport-site.example";
    options.ApiToken = "..."; // optional, for server-to-server calls
});
```

## Links

- Source: https://github.com/melosso/baseport
- License: EUPL-1.2
