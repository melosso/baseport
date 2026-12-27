#:sdk Microsoft.NET.Sdk.Web
#:project ../../Source/Baseport/Baseport.csproj
#:property PublishAot=false
#:property NuGetAudit=false

using Baseport;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
await using var conn = new SqliteConnection("Filename=:memory:");
await conn.OpenAsync();
builder.Services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, conn));
builder.Services.AddHttpClient();
builder.Services.AddBaseportRateLimiter();
builder.Services.AddBaseportTimeouts();
EmbedOrigins.Set("https://publisher.test");
builder.Services.AddCors(o => o.AddPolicy("embed", p => p
    .SetIsOriginAllowed(origin => AllowedOrigins.Allows(EmbedOrigins.Current, origin))
    .AllowAnyMethod().AllowAnyHeader()));
await using var app = builder.Build();
app.UseRouting();
app.UseBodyLimits();
app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/api/forms"), b => b.UseCors("embed"));
app.UseRequestTimeouts();
app.UseRateLimiter();
app.UseSameOriginWrites();
app.UseAdminAuth();
app.MapAuthEndpoints();
app.MapFormEndpoints();
app.MapTableEndpoints();
app.MapFormDraftEndpoints();
app.MapFragmentEndpoints();
app.UseEndpoints(_ => { });
var pipeline = ((IApplicationBuilder)app).Build();

using var scope = app.Services.CreateScope();
var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
await db.Database.MigrateAsync();
var settings = new AppSettings { PublicAuthEnabled = true };
UserTokens.Initialize(null);
UserTokens.Configure(settings);
db.Add(settings);
var username = AdminAuth.SeededUsername();
var password = Guid.NewGuid().ToString();
db.Add(new UserAccount
{
    Id = Ids.NewShortId(12),
    Username = username,
    PasswordHash = AdminAuth.HashPassword(password),
    Role = AccountRoles.Admin
});
var customers = SeedTable("Customers", true);
SeedTable("Contacts", false);
var orders = SeedTable("Orders", false);
orders.Fields.Add(new()
{
    Id = Ids.NewShortId(12),
    Name = "Items",
    DataType = "array",
    Max = 2,
    OptionsJson = """{"fields":[{"name":"Item","dataType":"text","isRequired":true},{"name":"Quantity","dataType":"number"}]}"""
});
db.Add(new TableDefinition
{
    Id = Ids.NewShortId(12),
    Name = "Deliveries",
    Fields =
    [
        new() { Id = Ids.NewShortId(12), Name = "Order", DataType = "reference", OptionsJson = $$"""{"tableId":"{{orders.Id}}"}""" },
        new() { Id = Ids.NewShortId(12), Name = "Street", IsRequired = true, Min = 3 }
    ]
});
var fixture = new FormConfig
{
    Id = Ids.NewShortId(12),
    TableId = customers.Id,
    Title = "Customers - Create new",
    LayoutJson = $$"""
        {"rows":[
          {"id":"{{Ids.NewShortId(12)}}","t":"row","cols":[{"t":"col","w":12,"items":["Name","Email"]}]},
          {"id":"{{Ids.NewShortId(12)}}","t":"row","cols":[{"t":"col","w":12,"items":["City","Country","SignedUp"]}]}
        ]}
        """
};
db.Add(fixture);
await db.SaveChangesAsync();
foreach (var origin in new[] { "https://publisher.test", "https://other.test" })
{
    using var preflightScope = app.Services.CreateScope();
    var preflight = new DefaultHttpContext { RequestServices = preflightScope.ServiceProvider };
    preflight.Request.Method = HttpMethods.Options;
    preflight.Request.Path = $"/api/forms/{fixture.Id}/form";
    preflight.Request.Headers.Origin = origin;
    preflight.Request.Headers.AccessControlRequestMethod = "POST";
    preflight.Request.Headers.AccessControlRequestHeaders = "content-type,x-form-revision";
    await pipeline(preflight);
    var allowed = preflight.Response.Headers.AccessControlAllowOrigin.ToString();
    if (preflight.Response.StatusCode != 204 || allowed != (origin == "https://publisher.test" ? origin : ""))
        throw new InvalidOperationException("The embed preflight did not enforce the configured origins.");
}
Console.WriteLine(JsonSerializer.Serialize(new { fixture.Id, username, password }));

TableDefinition SeedTable(string name, bool measure)
{
    var table = new TableDefinition { Id = Ids.NewShortId(12), Name = name };
    void Add(string key, string type = "text", string? label = null)
    {
        table.Fields.Add(new FieldDefinition
        {
            Id = Ids.NewShortId(12),
            Position = table.Fields.Count,
            Name = key,
            DataType = type,
            Label = label ?? "",
            IsRequired = key is "Name" or "Email",
            HelpText = key == "Email" ? "Use your work email address." : "",
            OptionsJson = key == "Country" ? """["Belgium","Other"]""" : "[]",
            DefaultValue = key == "Status" ? "Pending" : ""
        });
    }
    Add("Name", label: measure ? "Account name" : null);
    Add("Email", "email", "Email address");
    Add("City");
    Add("Country", "select");
    if (measure)
    {
        Add("SignedUp", "date", "Signed up");
        Add("Address", "json");
        Add("Contact", "json");
        Add("Gln");
        Add("Reference", "systemid");
    }
    else
    {
        Add("Details", "longtext");
        Add("Status");
    }
    db.Add(table);
    return table;
}

while (Console.ReadLine() is { } line)
{
    var input = JsonSerializer.Deserialize<Request>(line, JsonSerializerOptions.Web)!;
    using var requestScope = app.Services.CreateScope();
    var context = new DefaultHttpContext { RequestServices = requestScope.ServiceProvider };
    var request = context.Request;
    request.Method = input.Method;
    request.Path = input.Path;
    request.QueryString = new QueryString(input.Query);
    request.Scheme = "https";
    request.Host = new HostString("baseport.test");
    foreach (var header in input.Headers) request.Headers[header.Key] = header.Value;
    request.Body = new MemoryStream(Convert.FromBase64String(input.Body));
    request.ContentLength = request.Body.Length;
    context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyFeature(request.ContentLength > 0));
    using var output = new MemoryStream();
    context.Response.Body = output;
    await pipeline(context);
    using var count = conn.CreateCommand();
    count.CommandText = "SELECT (SELECT count(*) FROM _form_receipts) + (SELECT count(*) FROM _form_attachments)";
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        status = context.Response.StatusCode,
        tag = context.Response.Headers.ETag.ToString(),
        cookies = context.Response.Headers.SetCookie.ToArray(),
        body = Encoding.UTF8.GetString(output.ToArray()),
        effects = (long)count.ExecuteScalar()! + await db.PendingActionRuns.CountAsync(),
        records = await db.Records.Select(r => r.JsonData).ToListAsync()
    }));
}

sealed record Request(string Method, string Path, string Query, Dictionary<string, string> Headers, string Body);
sealed record BodyFeature(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;
