using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed class TemporaryPasswordApiTests : IAsyncLifetime
{
    private const string User = "temporary";
    private const string Temporary = "issued password";
    private const string Next = "replacement password";

    private readonly Bench _bench = new();
    private readonly HttpClient _client = new();
    private readonly WebApplication _app;

    /// <summary>
    /// ctor
    /// </summary>
    public TemporaryPasswordApiTests()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton<TimeProvider>(_bench.Clock);
        builder.Services.AddSingleton(_bench.Options);
        builder.Services.AddSingleton<ITokenIssuer>(_bench.Issuer);
        builder.Services.AddServerDatabase(_bench.DatabasePath, _bench.Options);
        _app = builder.Build();
        _app.UseBearer();
        _app.MapAuth();
        _app.MapGet("/api/state", () => "ready").RequireScope(Scopes.ReadState);
    }

    public async ValueTask InitializeAsync()
    {
        await _bench.UserAsync(User, Temporary, mustChange: true).ConfigureAwait(false);
        await _app.StartAsync().ConfigureAwait(false);
        var url = _app.Urls.Single() + "/api/auth/";
        _client.BaseAddress = new Uri(url);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
        _bench.Dispose();
    }

    [Fact]
    public async Task TemporaryLoginAllowsOneChangeAndNoPanelAccess()
    {
        var limited = await LoginAsync(Temporary).ConfigureAwait(false);
        Assert.True(limited.MustChangePassword);
        Assert.Null(limited.Refresh);
        var scope = Assert.Single(limited.User.Scopes);
        Assert.Equal(Scopes.ChangePassword, scope);
        foreach (var route in new[] { "me", "/api/state" })
        {
            using var denied = await _client.GetAsync(route).ConfigureAwait(false);
            Assert.True(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        }

        var other = await LoginAsync(Temporary).ConfigureAwait(false);
        Assert.NotEqual(limited.Access, other.Access);
        Use(limited);
        await RejectPasswordAsync("short", "weak").ConfigureAwait(false);
        await RejectPasswordAsync("          ", "weak").ConfigureAwait(false);
        await RejectPasswordAsync(Temporary, "password-reused").ConfigureAwait(false);
        using var changed = await ChangeAsync(Next).ConfigureAwait(false);
        var session = await SessionAsync(changed).ConfigureAwait(false);
        Assert.False(session.MustChangePassword);
        Assert.NotEmpty(session.Refresh!);
        Assert.Contains(Scopes.ReadState, session.User.Scopes);
        await AssertExpiredAsync().ConfigureAwait(false);

        Use(other);
        await AssertExpiredAsync().ConfigureAwait(false);
        Use(session);
        using var state = await _client.GetAsync("/api/state").ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        var old = new LoginRequest(User, Temporary);
        using var refused = await _client.PostAsJsonAsync("login", old).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        var signedIn = await LoginAsync(Next).ConfigureAwait(false);
        Assert.False(signedIn.MustChangePassword);
    }

    [Theory]
    [InlineData(600, 300)]
    [InlineData(60, 60)]
    public async Task ExpiredConfirmationRequiresAnotherLogin(int accessSeconds, int expectedSeconds)
    {
        _bench.Options.AccessLifetime = TimeSpan.FromSeconds(accessSeconds);
        var session = await LoginAsync(Temporary).ConfigureAwait(false);
        Assert.Equal(expectedSeconds, session.ExpiresIn);
        var duration = TimeSpan.FromSeconds(expectedSeconds);
        _bench.Clock.Pass(duration);
        await AssertExpiredAsync().ConfigureAwait(false);
        await LoginAsync(Temporary).ConfigureAwait(false);
        using var changed = await ChangeAsync(Next).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    [Fact]
    public async Task LogoutRevokesTheConfirmation()
    {
        await LoginAsync(Temporary).ConfigureAwait(false);
        using var logout = await _client.PostAsync("logout", null).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await AssertExpiredAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task ReissuingATemporaryPasswordRevokesThePreviousConfirmation()
    {
        await LoginAsync(Temporary).ConfigureAwait(false);
        await SetPasswordAsync("reissued password", true).ConfigureAwait(false);
        await AssertExpiredAsync().ConfigureAwait(false);
        var session = await LoginAsync("reissued password").ConfigureAwait(false);
        Assert.True(session.MustChangePassword);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyOneConcurrentChangeSucceeds(bool separateLogins)
    {
        var login = await LoginAsync(Temporary).ConfigureAwait(false);
        var other = separateLogins ? await LoginAsync(Temporary).ConfigureAwait(false) : login;
        const string alternative = "alternative password";
        var first = SubmitAsync(login, Next);
        var second = SubmitAsync(other, alternative);
        using var a = await first.ConfigureAwait(false);
        using var b = await second.ConfigureAwait(false);
        var winner = a.IsSuccessStatusCode ? a : b;
        var loser = a.IsSuccessStatusCode ? b : a;
        Assert.Equal(HttpStatusCode.OK, winner.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, loser.StatusCode);
        var accepted = a.IsSuccessStatusCode ? Next : alternative;
        var session = await LoginAsync(accepted).ConfigureAwait(false);
        Assert.False(session.MustChangePassword);
    }

    [Fact]
    public async Task OnlyTheOriginalAccountCanUseItsConfirmation()
    {
        var session = await LoginAsync(Temporary).ConfigureAwait(false);
        var now = _bench.Clock.GetUtcNow();
        var caller = _bench.Issuer.Read(session.Access, now);
        Assert.NotNull(caller);
        var other = await _bench.UserAsync("other", Temporary, mustChange: true).ConfigureAwait(false);
        var different = caller with { Id = other.Id, Name = other.Name };
        var mismatched = _bench.Issuer.Issue(different, now);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", mismatched);
        await AssertExpiredAsync().ConfigureAwait(false);
        Use(session);
        using var success = await ChangeAsync(Next).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
    }

    [Fact]
    public async Task ConfirmationWorksAcrossTwoHostsSharingTheDatabase()
    {
        var login = await _bench.Login.PasswordAsync(User, Temporary, null, "cli", CancellationToken.None).ConfigureAwait(false);
        Assert.True(login.MustChangePassword);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Access);
        using var changed = await ChangeAsync(Next).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    [Fact]
    public async Task EarlierSessionCannotBypassAnAdministratorReset()
    {
        await SetPasswordAsync("regular password", false).ConfigureAwait(false);
        var session = await LoginAsync("regular password").ConfigureAwait(false);
        await SetPasswordAsync(Temporary, true).ConfigureAwait(false);
        var request = new PasswordRequest(Temporary, Temporary);
        using var change = await _client.PostAsJsonAsync("password", request).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
        var refresh = new RefreshRequest(session.Refresh);
        using var renewal = await _client.PostAsJsonAsync("refresh", refresh).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, renewal.StatusCode);
        var limited = await LoginAsync(Temporary).ConfigureAwait(false);
        Assert.True(limited.MustChangePassword);
    }

    [Fact]
    public async Task APreResetSessionCannotRenewAfterTheTemporaryPasswordWasReplaced()
    {
        await SetPasswordAsync("regular password", false).ConfigureAwait(false);
        var earlier = await LoginAsync("regular password").ConfigureAwait(false);
        var elapsed = TimeSpan.FromSeconds(1);
        _bench.Clock.Pass(elapsed);
        await SetPasswordAsync(Temporary, true).ConfigureAwait(false);
        await LoginAsync(Temporary).ConfigureAwait(false);
        using var change = await ChangeAsync(Next).ConfigureAwait(false);
        var current = await SessionAsync(change).ConfigureAwait(false);
        var stale = new RefreshRequest(earlier.Refresh);
        using var denied = await _client.PostAsJsonAsync("refresh", stale).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var valid = new RefreshRequest(current.Refresh);
        using var renewed = await _client.PostAsJsonAsync("refresh", valid).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
    }

    [Fact]
    public async Task OrdinaryChangeStillChecksTheCurrentPassword()
    {
        await SetPasswordAsync("regular password", false).ConfigureAwait(false);
        await LoginAsync("regular password").ConfigureAwait(false);
        await RejectPasswordAsync(Next, "incomplete").ConfigureAwait(false);
        var wrong = new PasswordRequest("incorrect", Next);
        using var refused = await _client.PostAsJsonAsync("password", wrong).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        var valid = new PasswordRequest("regular password", Next);
        using var success = await _client.PostAsJsonAsync("password", valid).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
    }

    private async Task SetPasswordAsync(string password, bool mustChange)
    {
        using var scope = _app.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AccountManager>();
        var result = await accounts.SetPasswordAsync(User, password, mustChange, CancellationToken.None).ConfigureAwait(false);
        Assert.True(result.IsOk, result.Message);
    }

    private async Task<SessionResponse> LoginAsync(string password)
    {
        _client.DefaultRequestHeaders.Authorization = null;
        var login = new LoginRequest(User, password);
        using var response = await _client.PostAsJsonAsync("login", login).ConfigureAwait(false);
        var session = await SessionAsync(response).ConfigureAwait(false);
        Use(session);
        return session;
    }

    private void Use(SessionResponse session) =>
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);

    private static async Task<SessionResponse> SessionAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionResponse>().ConfigureAwait(false);
        Assert.NotNull(session);
        return session;
    }

    private async Task<HttpResponseMessage> SubmitAsync(SessionResponse session, string next)
    {
        var body = new { next };
        using var request = new HttpRequestMessage(HttpMethod.Post, "password");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
        request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request).ConfigureAwait(false);
    }

    private Task<HttpResponseMessage> ChangeAsync(string next)
    {
        var request = new { next };
        return _client.PostAsJsonAsync("password", request);
    }

    private async Task RejectPasswordAsync(string next, string error)
    {
        using var response = await ChangeAsync(next).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var failure = await response.Content.ReadFromJsonAsync<Failure>().ConfigureAwait(false);
        Assert.Equal(error, failure?.Error);
    }

    private async Task AssertExpiredAsync()
    {
        using var replay = await ChangeAsync("a different password").ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }
}
