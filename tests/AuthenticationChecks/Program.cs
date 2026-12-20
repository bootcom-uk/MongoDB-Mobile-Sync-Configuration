using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Maui.Storage;
using Services;
using SyncConfiguration;
using SyncConfiguration.Models.AppDetail;
using SyncConfiguration.Models.Config;
using SyncConfiguration.Services;

var settings = new InternalSettingsService(new MemoryStorage());
var environment = new AppURLInfo { Name = "Test", Url = "https://app.example", Audience = "test" };
var clients = new TestClientFactory();
var auth = new AuthenticationService(clients, settings);
var refreshCalls = 0;
var apiCalls = 0;
Guid deviceId = default;

Check(!await auth.RestoreSessionAsync(), "A clean install must require sign-in.");
await settings.SetSetting(InternalSettingsService.EmailKey, "user@example.com");

clients.Handle = async request =>
{
    var form = await request.Content.ReadAsStringAsync();
    if (request.RequestUri.AbsoluteUri == Endpoints.GenerateAccessCodeUrl + environment.Audience)
    {
        Check(form.Contains("emailAddress=user%40example.com"), "The request must use the supplied email.");
        deviceId = Guid.Parse(form.Split('&').Single(part => part.StartsWith("deviceId="))[9..]);
        Check(deviceId != Guid.Empty, "Sign-in must use a stable installation identifier.");
        return new(HttpStatusCode.OK);
    }

    Check(request.RequestUri.AbsoluteUri == Endpoints.ValidateAccessCodeUrl, "Unexpected identity request.");
    Check(form.Contains("accessCode=example-code") && form.Contains($"deviceId={deviceId}"),
        "Code verification must use the device that requested the code.");
    return Tokens("first-access", "first-refresh");
};
await auth.SendSignInCodeAsync("user@example.com", environment);
Check(await auth.CompleteSignInAsync("example-code", environment), "A valid email code must establish a session.");

var restarted = new AuthenticationService(clients, settings);
clients.Handle = request =>
{
    Check(request.RequestUri.AbsoluteUri == Endpoints.ValidateTokenUrl, "A valid access token should be reused.");
    Check(request.Headers.Authorization?.Parameter == "first-access", "Sign-in must persist the token across launches.");
    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
};
Check(await restarted.RestoreSessionAsync(), "Restart must reopen a valid session.");
Check(restarted.Environment.Url == environment.Url, "Restart must restore the selected environment.");

clients.Handle = async request =>
{
    if (request.RequestUri.AbsoluteUri == Endpoints.RefreshTokenUrl)
    {
        refreshCalls++;
        Check(request.Headers.Authorization?.Parameter == "first-access", "Refresh must send the rejected access token.");
        var form = await request.Content.ReadAsStringAsync();
        Check(form.Contains("refreshToken=first-refresh") && form.Contains($"deviceId={deviceId}"),
            "Refresh must use the saved token and its original device.");
        return Tokens("second-access", "second-refresh");
    }

    Check(request.RequestUri.AbsoluteUri == environment.Url + Endpoints.GetAppsPath, "Unexpected API request.");
    apiCalls++;
    return request.Headers.Authorization?.Parameter == "second-access"
        ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<object>()) }
        : new HttpResponseMessage(HttpStatusCode.Unauthorized);
};
var appDetails = new AppDetailService(new HttpService(clients), restarted);
await appDetails.CollectApps(environment.Url);
Check(refreshCalls == 1 && apiCalls == 2, "An API 401 must refresh and retry with the rotated access token.");

const string gameFilter = """{"$eq":["$UserId","$$USER_ID"]}""";
var configuration = new AppDetail
{
    AppName = "BOOTCOM_GAMING",
    AppId = "test",
    Endpoint = environment.Url,
    BearerToken = "test",
    Collections = [new() { DatabaseName = "gamedata", CollectionName = "Game", Fields = ["UserId"], Filter = gameFilter }]
};
var draft = configuration.Clone();
Check(draft.Collections.Single().Filter == gameFilter, "Cloning an app must retain the saved Game filter.");
var saveStatus = HttpStatusCode.BadRequest;
clients.Handle = async request =>
{
    Check(request.Method == HttpMethod.Post && request.RequestUri == new Uri(environment.Url), "Save must post to the configuration endpoint.");
    using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
    Check(body.RootElement.GetProperty("collections")[0].GetProperty("filter").GetString() == gameFilter,
        "Save must post the case-sensitive owner path and the server-resolved user placeholder.");
    return new HttpResponseMessage(saveStatus);
};
Check((await appDetails.SaveApp(draft)).Contains("HTTP 400"), "A rejected save must report an error.");
saveStatus = HttpStatusCode.NoContent;
Check(string.IsNullOrEmpty(await appDetails.SaveApp(draft)), "A successful save must clear the error.");

clients.Handle = async request =>
{
    if (request.RequestUri.AbsoluteUri == Endpoints.ValidateTokenUrl)
    {
        Check(request.Headers.Authorization?.Parameter == "second-access", "Restart must use the rotated access token.");
        return new(HttpStatusCode.Unauthorized);
    }

    Check((await request.Content.ReadAsStringAsync()).Contains("refreshToken=second-refresh"),
        "Restart must use the rotated refresh token.");
    return Tokens("third-access", "third-refresh");
};
restarted = new AuthenticationService(clients, settings);
Check(await restarted.RestoreSessionAsync(), "An expired access token must be refreshed at launch.");

var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var finishRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
clients.Handle = async _ =>
{
    refreshCalls++;
    refreshStarted.SetResult();
    await finishRefresh.Task;
    return Tokens("fourth-access", "fourth-refresh");
};
var sessionId = restarted.SessionId;
var refresh = restarted.RefreshAfterUnauthorizedAsync(sessionId, "third-access");
await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
var duplicate = restarted.RefreshAfterUnauthorizedAsync(sessionId, "third-access");
var logout = restarted.SignOutAsync();
finishRefresh.SetResult();
await Task.WhenAll(refresh, duplicate, logout);
Check(refreshCalls == 2, "Concurrent refresh requests must share one rotation.");
Check(restarted.GetAccessToken(sessionId) is null, "Logout must clear the active token.");
Check(!await new AuthenticationService(clients, settings).RestoreSessionAsync(), "Logout must survive restart.");
Check(await settings.GetSetting<string>(InternalSettingsService.EmailKey) == "user@example.com",
    "Logout should retain the email address for the sign-in form.");
Check(await settings.GetSetting<Guid>(InternalSettingsService.DeviceIdKey) == deviceId,
    "Logout should retain the installation identifier.");

await settings.SetSetting(InternalSettingsService.UserTokenKey, "legacy-access");
await settings.SetSetting(InternalSettingsService.RefreshTokenKey, "legacy-refresh");
await settings.SetSetting(InternalSettingsService.AppURLInfo, environment);
clients.Handle = request =>
{
    Check(request.Headers.Authorization?.Parameter == "legacy-access", "The previous app's access token must be read.");
    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
};
Check(await new AuthenticationService(clients, settings).RestoreSessionAsync(),
    "Sessions saved under the previous settings layout must still work.");

clients.Handle = request => Task.FromResult(new HttpResponseMessage(
    request.Method == HttpMethod.Get ? HttpStatusCode.Unauthorized : HttpStatusCode.ServiceUnavailable));
try
{
    await new AuthenticationService(clients, settings).RestoreSessionAsync();
    throw new InvalidOperationException("An identity service outage should be reported.");
}
catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.ServiceUnavailable)
{
    Check(await settings.GetSetting<string>(InternalSettingsService.RefreshTokenKey) == "legacy-refresh",
        "A transient failure must leave the saved session available for retry.");
}

clients.Handle = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
Check(!await new AuthenticationService(clients, settings).RestoreSessionAsync(),
    "An explicitly rejected refresh token must require a new sign-in.");
Check(await settings.GetSetting<string>(InternalSettingsService.RefreshTokenKey) is null,
    "An explicitly rejected legacy refresh token must be removed.");

Console.WriteLine("Authentication checks passed.");

/// <summary>Asserts an expected authentication outcome.</summary>
static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

/// <summary>Creates the identity service's successful token response.</summary>
static HttpResponseMessage Tokens(string access, string refresh) =>
    new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new Dictionary<string, string> { ["JwtToken"] = access, ["RefreshToken"] = refresh })
    };

/// <summary>Captures requests without contacting the identity service or an app endpoint.</summary>
sealed class TestClientFactory : HttpMessageHandler, IHttpClientFactory
{
    /// <summary>Gets or sets the response callback for the current test case.</summary>
    public Func<HttpRequestMessage, Task<HttpResponseMessage>> Handle { get; set; } =
        _ => throw new InvalidOperationException("Unexpected network request.");

    /// <inheritdoc />
    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Handle(request);
}

/// <summary>Reuses an in-memory secure store across simulated app restarts.</summary>
sealed class MemoryStorage : ISecureStorage
{
    private readonly Dictionary<string, string> _values = new();

    /// <inheritdoc />
    public Task<string> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));

    /// <inheritdoc />
    public Task SetAsync(string key, string value)
    {
        _values[key] = value;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public bool Remove(string key) => _values.Remove(key);

    /// <inheritdoc />
    public void RemoveAll() => _values.Clear();
}
