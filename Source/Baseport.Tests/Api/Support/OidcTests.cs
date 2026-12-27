using Xunit;
using Baseport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Baseport.Tests;

public class OidcTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public OidcTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _db = TestDb.Open(_connection);
        _db.Database.EnsureCreated();
        OidcFlow.Reset();
    }

    private OidcProvider Provider(bool createAccounts = false)
    {
        var provider = new OidcProvider
        {
            Id = "prov00000001",
            Slug = "authelia",
            Name = "Authelia",
            Authority = "https://auth.example.com",
            ClientId = "baseport",
            IsEnabled = true,
            ConsoleEnabled = true,
            CreateAccounts = createAccounts
        };
        _db.OidcProviders.Add(provider);
        _db.SaveChanges();
        return provider;
    }

    private UserAccount Account(string username, string email = "", string role = AccountRoles.User,
        string providerId = "", string subject = "", bool disabled = false)
    {
        var account = new UserAccount
        {
            Id = Ids.NewShortId(12),
            Username = username,
            Email = email,
            Role = role,
            OidcProviderId = providerId,
            OidcSubject = subject,
            IsDisabled = disabled
        };
        _db.UserAccounts.Add(account);
        _db.SaveChanges();
        return account;
    }

    private static OidcFlow.PendingFlow Flow(OidcProvider provider, string linkTo = "") =>
        new(provider.Id, "verifier", "nonce", "https://app.example.com/cb", "/_/admin", true, DateTime.UtcNow.AddMinutes(5), linkTo);

    private static OpenIdConnectConfiguration Document() => new()
    {
        Issuer = "https://auth.example.com",
        AuthorizationEndpoint = "https://auth.example.com/authorize",
        TokenEndpoint = "https://auth.example.com/token"
    };

    [Theory]
    [InlineData("https://auth.example.com", "https://auth.example.com/.well-known/openid-configuration")]
    [InlineData("https://auth.example.com/", "https://auth.example.com/.well-known/openid-configuration")]
    public void DiscoveryUrlHasOneSlash(string authority, string expected) =>
        Assert.Equal(expected, OidcFlow.MetadataAddress(authority));

    [Theory]
    [InlineData("http://127.0.0.1:9091", true)]
    [InlineData("http://localhost:9091", true)]
    [InlineData("http://auth.example.com", false)]
    [InlineData("https://auth.example.com", false)]
    public void PlainHttpIsAcceptedOnlyForLocalProvider(string authority, bool allowed) =>
        Assert.Equal(allowed, OidcFlow.AllowsPlainHttp(authority));

    [Fact]
    public void SessionCookiesAreSentOnProviderReturn()
    {

        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();

        AdminAuth.IssueCookies(ctx, new UserTokenPair("auth-token", "refresh-token", DateTime.UtcNow.AddHours(1)));

        var cookies = ctx.Response.Headers.SetCookie.ToString();
        Assert.Contains(AdminAuth.AuthCookie, cookies);
        Assert.Contains(AdminAuth.RefreshCookie, cookies);
        Assert.Contains("samesite=lax", cookies.ToLowerInvariant());
        Assert.DoesNotContain("samesite=strict", cookies.ToLowerInvariant());

        Assert.Contains("httponly", cookies.ToLowerInvariant());
    }

    [Fact]
    public void AuthorizeIncludesPkceStateAndNonce()
    {
        var start = OidcFlow.Begin(Document(), Provider(), "https://app.example.com/api/auth/oidc/authelia/callback", "/_/admin", console: true);

        Assert.StartsWith("https://auth.example.com/authorize?", start.AuthorizeUrl);
        Assert.Contains("response_type=code", start.AuthorizeUrl);
        Assert.Contains("code_challenge_method=S256", start.AuthorizeUrl);
        Assert.Contains($"state={start.State}", start.AuthorizeUrl);
        Assert.Contains("nonce=", start.AuthorizeUrl);

        Assert.DoesNotContain("code_verifier", start.AuthorizeUrl);
        Assert.Contains("redirect_uri=https%3A%2F%2Fapp.example.com%2Fapi%2Fauth%2Foidc%2Fauthelia%2Fcallback", start.AuthorizeUrl);
    }

    [Fact]
    public void StateIsSingleUse()
    {
        var start = OidcFlow.Begin(Document(), Provider(), "https://app.example.com/cb", "/_/admin", console: true);

        Assert.NotNull(OidcFlow.Claim(start.State, OidcFlow.Binding(start.State)));

        Assert.Null(OidcFlow.Claim(start.State, OidcFlow.Binding(start.State)));
    }

    [Fact]
    public void UnknownStateIsRefused()
    {
        Assert.Null(OidcFlow.Claim("never-issued", OidcFlow.Binding("never-issued")));
        Assert.Null(OidcFlow.Claim("", ""));
        Assert.Null(OidcFlow.Claim(null, null));
    }

    [Fact]
    public void CallbackRequiresBindingCookie()
    {
        var start = OidcFlow.Begin(Document(), Provider(), "https://app.example.com/cb", "/_/admin", console: true);

        Assert.Null(OidcFlow.Claim(start.State, null));
    }

    [Fact]
    public void CallbackRejectsForeignBinding()
    {
        var provider = Provider();
        var attacker = OidcFlow.Begin(Document(), provider, "https://app.example.com/cb", "/_/admin", console: true);
        var victim = OidcFlow.Begin(Document(), provider, "https://app.example.com/cb", "/_/admin", console: true);

        Assert.Null(OidcFlow.Claim(attacker.State, OidcFlow.Binding(victim.State)));
    }

    [Fact]
    public void BindingCookieIsHttpOnlyLax()
    {
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        OidcFlow.Bind(ctx, "state-value");

        var cookie = ctx.Response.Headers.SetCookie.ToString();
        Assert.Contains(OidcFlow.BindingCookie + "=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("state-value", cookie);
    }

    [Fact]
    public void AbandonedSignInIsPruned()
    {
        var start = OidcFlow.Begin(Document(), Provider(), "https://app.example.com/cb", "/_/admin", console: true);

        Assert.Equal(1, OidcFlow.Prune(DateTime.UtcNow + OidcFlow.FlowLifetime + TimeSpan.FromMinutes(1)));
        Assert.Null(OidcFlow.Claim(start.State, OidcFlow.Binding(start.State)));
    }

    [Fact]
    public async Task SubjectMatchesAfterRename()
    {
        var provider = Provider();
        var linked = Account("jane", providerId: provider.Id, subject: "sub-1");

        Account("jane.doe");

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "jane.doe", "", false));

        Assert.Equal("", problem);
        Assert.Equal(linked.Id, user!.Id);
    }

    [Fact]
    public async Task UsernameClaimNeverLinks()
    {
        var provider = Provider();
        Account("jane", role: AccountRoles.Consumer);

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "jane", "", false));

        Assert.Null(user);
        Assert.Equal(OidcFlow.NoAccount, problem);
        Assert.Equal("", (await _db.UserAccounts.SingleAsync(TestContext.Current.CancellationToken)).OidcSubject);
    }

    [Fact]
    public async Task EmailNeverLinksPasswordAccount()
    {
        var provider = Provider();
        var existing = Account("someone", email: "jane@example.com");
        existing.PasswordHash = "hash";
        _db.SaveChanges();

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "", "jane@example.com", EmailVerified: true));

        Assert.Null(user);
        Assert.Equal(OidcFlow.NoAccount, problem);
        Assert.Contains("has a password", await OidcEndpoints.WhyNoEmailMatchAsync(_db, provider,
            new OidcIdentity("sub-1", "", "jane@example.com", EmailVerified: true)));
    }

    [Theory]

    [InlineData("admin", "", false)]

    [InlineData("", "admin@example.com", true)]
    public async Task AdminIsNeverLinkedByClaim(string username, string email, bool verified)
    {
        var provider = Provider();
        Account("admin", email: "admin@example.com", role: AccountRoles.Admin);

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", username, email, verified));

        Assert.Null(user);
        Assert.Equal(OidcFlow.NoAccount, problem);

        Assert.Equal("", (await _db.UserAccounts.SingleAsync(TestContext.Current.CancellationToken)).OidcSubject);
    }

    [Fact]
    public void LinkFlowHasAccount()
    {
        var provider = Provider();
        var link = OidcFlow.Begin(Document(), provider, "https://app.example.com/cb", "/_/admin/settings/auth", console: true, linkTo: "acct00000001");
        var signIn = OidcFlow.Begin(Document(), provider, "https://app.example.com/cb", "/_/admin", console: true);

        Assert.Equal("acct00000001", OidcFlow.Claim(link.State, OidcFlow.Binding(link.State))!.LinkTo);

        Assert.Equal("", OidcFlow.Claim(signIn.State, OidcFlow.Binding(signIn.State))!.LinkTo);
    }

    [Fact]
    public async Task LinkRequiresStartingAccount()
    {
        var provider = Provider();
        var starter = Account("alice");
        var other = Account("mallory");
        var flow = Flow(provider, linkTo: starter.Id);

        var refusal = await OidcEndpoints.LinkRefusalAsync(_db, provider, flow, new OidcIdentity("sub-1", "", "", false), other.Id);

        Assert.Equal("the session no longer stores the account that started it", refusal);
        Assert.Equal("", (await _db.UserAccounts.SingleAsync(u => u.Id == other.Id, TestContext.Current.CancellationToken)).OidcSubject);
    }

    [Fact]
    public async Task LinkRequiresSession()
    {
        var provider = Provider();
        var flow = Flow(provider, linkTo: Account("alice").Id);

        Assert.Equal("there is no signed-in account to link",
            await OidcEndpoints.LinkRefusalAsync(_db, provider, flow, new OidcIdentity("sub-1", "", "", false), ""));
    }

    [Fact]
    public async Task LinkRejectsSignInFlow()
    {
        var provider = Provider();
        var alice = Account("alice");

        Assert.Equal("that flow was a sign-in, not a link",
            await OidcEndpoints.LinkRefusalAsync(_db, provider, Flow(provider), new OidcIdentity("sub-1", "", "", false), alice.Id));
    }

    [Fact]
    public async Task LinkRejectsLinkedSubject()
    {
        var provider = Provider();
        Account("bob", providerId: provider.Id, subject: "sub-1");
        var alice = Account("alice");
        var flow = Flow(provider, linkTo: alice.Id);

        Assert.Equal("that identity is already held by another account",
            await OidcEndpoints.LinkRefusalAsync(_db, provider, flow, new OidcIdentity("sub-1", "", "", false), alice.Id));
    }

    [Fact]
    public async Task LinkWithLiveSessionIsAllowed()
    {
        var provider = Provider();
        var alice = Account("alice");
        var flow = Flow(provider, linkTo: alice.Id);

        Assert.Null(await OidcEndpoints.LinkRefusalAsync(_db, provider, flow, new OidcIdentity("sub-1", "", "", false), alice.Id));
    }

    [Fact]
    public async Task RefusalExplainsAdminBlock()
    {
        var provider = Provider();
        Account("admin-a1b2c3d4", role: AccountRoles.Admin);

        var note = await OidcEndpoints.AdminNeverLinksNoteAsync(_db, provider, new OidcIdentity("sub-1", "", "", false));

        Assert.Contains("never linked by a claim", note);
        Assert.Contains("accounts link", note);
    }

    [Fact]
    public async Task LinkedAdminsReceiveNoHint()
    {
        var provider = Provider();
        Account("admin-a1b2c3d4", role: AccountRoles.Admin, providerId: provider.Id, subject: "sub-9");

        Assert.Equal("", await OidcEndpoints.AdminNeverLinksNoteAsync(_db, provider, new OidcIdentity("sub-1", "", "", false)));
    }

    [Fact]
    public async Task LinkedAdminSignsIn()
    {

        var provider = Provider();
        var linked = Account("admin", role: AccountRoles.Admin, providerId: provider.Id, subject: "sub-1");

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "admin", "", false));

        Assert.Equal("", problem);
        Assert.Equal(linked.Id, user!.Id);
    }

    [Fact]
    public async Task ProvisionCannotBypassAdminBlock()
    {

        var provider = Provider(createAccounts: true);
        var existing = Account("admin", role: AccountRoles.Admin);

        var (user, _) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "admin", "", false));

        Assert.NotEqual(existing.Id, user!.Id);
        Assert.Equal(AccountRoles.User, user.Role);
        Assert.NotEqual("admin", user.Username);
    }

    [Fact]
    public async Task LinkedAccountIsNotRelinked()
    {
        var provider = Provider();
        Account("jane", providerId: "other0000001", subject: "sub-elsewhere");

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "jane", "", false));

        Assert.Null(user);
        Assert.Equal(OidcFlow.NoAccount, problem);
    }

    [Fact]
    public async Task UnverifiedEmailNeverLinks()
    {
        var provider = Provider();
        Account("someone", email: "jane@example.com");

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "", "jane@example.com", EmailVerified: false));

        Assert.Null(user);
        Assert.Equal(OidcFlow.NoAccount, problem);
    }

    [Fact]
    public async Task VerifiedEmailLinks()
    {
        var provider = Provider();
        var existing = Account("someone", email: "jane@example.com");

        var (user, _) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "", "jane@example.com", EmailVerified: true));

        Assert.Equal(existing.Id, user!.Id);
        Assert.Equal("sub-1", user.OidcSubject);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, OidcFlow.Disabled)]
    public async Task EmailLinkIsStoredBeforeRefusal(bool disabled, string expected)
    {
        var provider = Provider(createAccounts: true);
        var existing = Account("someone", email: "jane@example.com", disabled: disabled);

        var (_, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "", "jane@example.com", EmailVerified: true));

        Assert.Equal(expected, problem);
        _db.ChangeTracker.Clear();
        var stored = await _db.UserAccounts.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal((existing.Id, "sub-1"), (stored.Id, stored.OidcSubject));
    }

    [Theory]
    [InlineData("https://10.0.0.5", "https://10.0.0.5/token", true)]
    [InlineData("http://127.0.0.1:9091", "http://127.0.0.1:9091/token", true)]
    [InlineData("https://8.8.8.8", "https://1.1.1.1/token", true)]
    [InlineData("https://8.8.8.8", "https://10.0.0.5/token", false)]
    [InlineData("http://127.0.0.1:9091", "http://127.0.0.1:8031/token", false)]
    [InlineData("https://8.8.8.8", "http://8.8.8.8/token", false)]
    [InlineData("https://8.8.8.8", "", false)]
    public void TokenEndpointIsPublicOrOnIssuer(string authority, string endpoint, bool allowed)
    {
        ProxyTarget.AllowPrivateHere.Value = false;

        Assert.Equal(allowed, OidcFlow.TokenEndpointProblem(authority, endpoint) is null);
    }

    [Fact]
    public async Task UnknownSubjectRequiresProvisioning()
    {
        var provider = Provider(createAccounts: false);

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "newcomer", "new@example.com", true));

        Assert.Null(user);
        Assert.Equal(OidcFlow.NoAccount, problem);
        Assert.Empty(await _db.UserAccounts.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ProvisionedAccountIsNotAdmin()
    {
        var provider = Provider(createAccounts: true);

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "newcomer", "new@example.com", true));

        Assert.Equal("", problem);
        Assert.Equal(AccountRoles.User, user!.Role);
        Assert.Equal("newcomer", user.Username);
        Assert.Equal("new@example.com", user.Email);
        Assert.Equal("sub-1", user.OidcSubject);
    }

    [Fact]
    public async Task ProvisionedUsernameIsUnique()
    {
        var provider = Provider(createAccounts: true);

        Account("newcomer", providerId: "other0000001", subject: "sub-elsewhere");

        var (user, _) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "newcomer", "new@example.com", EmailVerified: false));

        Assert.NotEqual("newcomer", user!.Username);
        Assert.Equal(2, await _db.UserAccounts.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DisabledAccountIsAlwaysRefused()
    {
        var provider = Provider();
        Account("jane", providerId: provider.Id, subject: "sub-1", disabled: true);

        var (user, problem) = await OidcEndpoints.ResolveAccountAsync(_db, provider,
            new OidcIdentity("sub-1", "jane", "", false));

        Assert.Null(user);
        Assert.Equal(OidcFlow.Disabled, problem);
    }

    [Fact]
    public async Task ProviderWithoutSurfaceIsRejected()
    {

        var body = new System.Text.Json.Nodes.JsonObject
        {
            ["name"] = "Pocket ID",
            ["slug"] = "pocket-id",
            ["authority"] = "https://id.example.com",
            ["clientId"] = "baseport",
            ["isEnabled"] = true,
            ["consoleEnabled"] = false,
            ["publicEnabled"] = false
        };

        var problem = await OidcEndpoints.ApplyAsync(_db, new OidcProvider { Id = "prov00000002" }, body, TestContext.Current.CancellationToken);

        Assert.Contains("at least one sign-in screen", problem);
    }

    [Fact]
    public async Task RefusalExplainsMissingEmailMatch()
    {
        var provider = Provider();

        Assert.Contains("sent no email claim",
            await OidcEndpoints.WhyNoEmailMatchAsync(_db, provider, new OidcIdentity("s", "n", "", false)));

        Assert.Contains("did not mark",
            await OidcEndpoints.WhyNoEmailMatchAsync(_db, provider, new OidcIdentity("s", "n", "a@b.com", false)));

        Assert.Contains("No Baseport account includes",
            await OidcEndpoints.WhyNoEmailMatchAsync(_db, provider, new OidcIdentity("s", "n", "a@b.com", true)));

        Account("admin", email: "a@b.com", role: AccountRoles.Admin);
        var note = await OidcEndpoints.WhyNoEmailMatchAsync(_db, provider, new OidcIdentity("s", "n", "a@b.com", true));
        Assert.Contains("is an admin", note);
        Assert.Contains("admin", note);
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "hash")]
    public void SingleSignOnRetiresOneTimePassword(bool oneTime, string expected)
    {
        var user = new UserAccount { PasswordHash = "hash", MustChangePassword = oneTime };

        OidcEndpoints.RetireOneTimePassword(user);

        Assert.Equal(expected, user.PasswordHash);
        Assert.False(user.MustChangePassword);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("https://app.example.com", true)]
    [InlineData("http://localhost:5000/", true)]
    [InlineData("https://app.example.com/baseport", false)]
    [InlineData("https://app.example.com/?a=1", false)]
    [InlineData("https://me@app.example.com", false)]
    [InlineData("ftp://app.example.com", false)]
    [InlineData("app.example.com", false)]
    public void SiteUrlIsOrigin(string url, bool valid) => Assert.Equal(valid, AccountValidation.SiteUrlProblem(url) is null);

    [Theory]

    [InlineData("/api/auth/oidc/authelia/start", true)]
    [InlineData("/api/auth/oidc/authelia/callback", true)]

    [InlineData("/api/_admin/oidc-providers", false)]
    public void OidcFlowIsPublicAndManagementIsNot(string path, bool anonymous) =>
        Assert.Equal(anonymous, AdminAuthMiddleware.IsPublicPath(path));

    public void Dispose()
    {
        OidcFlow.Reset();
        _db.Dispose();
        _connection.Dispose();
    }
}
