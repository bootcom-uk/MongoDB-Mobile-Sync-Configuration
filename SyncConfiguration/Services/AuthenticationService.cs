using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SyncConfiguration.Models.Config;

namespace SyncConfiguration.Services;

/// <summary>Manages sign-in and the persisted authentication session.</summary>
public class AuthenticationService(IHttpClientFactory clients, InternalSettingsService settings)
{
    internal const string HttpClientName = "Identity";
    private const string SessionKey = "AuthenticationSession";
    private readonly SemaphoreSlim _sessionLock = new(1, 1);
    private volatile Session _session;

    /// <summary>Gets the environment associated with the current sign-in.</summary>
    public AppURLInfo Environment => _session?.Environment;

    /// <summary>Gets the identity of the current sign-in, which stays the same when tokens rotate.</summary>
    internal Guid SessionId => _session?.Id ?? Guid.Empty;

    /// <summary>Restores the stored sign-in, refreshing an expired access token as needed.</summary>
    public async Task<bool> RestoreSessionAsync()
    {
        await _sessionLock.WaitAsync();
        try
        {
            var session = await settings.GetSetting<Session>(SessionKey) ?? await ReadLegacySessionAsync();
            if (session is null)
                return false;

            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoints.ValidateTokenUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            using var client = clients.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return await RefreshSessionAsync(session);

            _session = session;
            return true;
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    /// <summary>Requests a sign-in code for the chosen environment and this installation.</summary>
    public async Task SendSignInCodeAsync(string emailAddress, AppURLInfo environment)
    {
        var deviceId = await settings.GetSetting<Guid>(InternalSettingsService.DeviceIdKey);
        if (deviceId == Guid.Empty)
        {
            deviceId = Guid.NewGuid();
            await settings.SetSetting(InternalSettingsService.DeviceIdKey, deviceId);
        }

        using var client = clients.CreateClient(HttpClientName);
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["deviceId"] = deviceId.ToString(),
            ["emailAddress"] = emailAddress
        });
        using var response = await client.PostAsync(Endpoints.GenerateAccessCodeUrl + environment.Audience, content);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Exchanges a sign-in code and saves the resulting session.</summary>
    public async Task<bool> CompleteSignInAsync(string accessCode, AppURLInfo environment)
    {
        await _sessionLock.WaitAsync();
        try
        {
            var deviceId = await settings.GetSetting<Guid>(InternalSettingsService.DeviceIdKey);
            using var client = clients.CreateClient(HttpClientName);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["accessCode"] = accessCode,
                ["deviceId"] = deviceId.ToString()
            });
            using var response = await client.PostAsync(Endpoints.ValidateAccessCodeUrl, content);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return false;

            response.EnsureSuccessStatusCode();
            var tokens = await ReadTokensAsync(response);
            await SaveSessionAsync(new Session(Guid.NewGuid(), tokens.AccessToken, tokens.RefreshToken, deviceId, environment));
            return true;
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    /// <summary>Removes the saved session and signs out the current user.</summary>
    public async Task SignOutAsync()
    {
        await _sessionLock.WaitAsync();
        try
        {
            ClearSession();
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    /// <summary>Gets the access token while the request's original sign-in is active.</summary>
    internal string GetAccessToken(Guid sessionId)
    {
        var session = _session;
        return session?.Id == sessionId ? session.AccessToken : null;
    }

    /// <summary>Renews a rejected token if another request has yet to refresh it.</summary>
    internal async Task RefreshAfterUnauthorizedAsync(Guid sessionId, string rejectedToken)
    {
        await _sessionLock.WaitAsync();
        try
        {
            var session = _session;
            if (session?.Id == sessionId && session.AccessToken == rejectedToken)
                await RefreshSessionAsync(session);
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    /// <summary>Reads sessions saved as separate settings by previous app versions.</summary>
    private async Task<Session> ReadLegacySessionAsync()
    {
        var accessToken = await settings.GetSetting<string>(InternalSettingsService.UserTokenKey);
        var refreshToken = await settings.GetSetting<string>(InternalSettingsService.RefreshTokenKey);
        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(refreshToken))
            return null;

        var environment = await settings.GetSetting<AppURLInfo>(InternalSettingsService.AppURLInfo);
        if (environment is null || string.IsNullOrWhiteSpace(environment.Url))
            return null;

        var deviceId = await settings.GetSetting<Guid>(InternalSettingsService.DeviceIdKey);
        return new Session(Guid.NewGuid(), accessToken, refreshToken, deviceId, environment);
    }

    /// <summary>Exchanges the refresh token and persists the rotated pair together.</summary>
    private async Task<bool> RefreshSessionAsync(Session session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoints.RefreshTokenUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["deviceId"] = session.DeviceId.ToString(),
            ["refreshToken"] = session.RefreshToken
        });
        using var client = clients.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            ClearSession();
            return false;
        }

        response.EnsureSuccessStatusCode();
        var tokens = await ReadTokensAsync(response);
        await SaveSessionAsync(session with { AccessToken = tokens.AccessToken, RefreshToken = tokens.RefreshToken });
        return true;
    }

    /// <summary>Reads a complete token pair from the identity service response.</summary>
    private static async Task<(string AccessToken, string RefreshToken)> ReadTokensAsync(HttpResponseMessage response)
    {
        var result = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        if (result is null ||
            !result.TryGetValue("JwtToken", out var accessToken) || string.IsNullOrWhiteSpace(accessToken) ||
            !result.TryGetValue("RefreshToken", out var refreshToken) || string.IsNullOrWhiteSpace(refreshToken))
            throw new JsonException("The identity service response did not include both session tokens.");

        return (accessToken, refreshToken);
    }

    /// <summary>Stores the complete session before making it available for authenticated requests.</summary>
    private async Task SaveSessionAsync(Session session)
    {
        await settings.SetSetting(SessionKey, session);
        _session = session;
    }

    /// <summary>Removes credentials stored under both current and legacy setting names.</summary>
    private void ClearSession()
    {
        _session = null;
        settings.RemoveSetting(InternalSettingsService.RefreshTokenKey);
        settings.RemoveSetting(InternalSettingsService.UserTokenKey);
        settings.RemoveSetting(InternalSettingsService.UserIdKey);
        settings.RemoveSetting(InternalSettingsService.AppURLInfo);
        settings.RemoveSetting(InternalSettingsService.CurrentScreenKey);
        settings.RemoveSetting(SessionKey);
    }

    /// <summary>Stores the token pair and the context required to renew it.</summary>
    /// <param name="Id">The identity of this sign-in.</param>
    /// <param name="AccessToken">The bearer token used for authenticated requests.</param>
    /// <param name="RefreshToken">The credential used to renew the session.</param>
    /// <param name="DeviceId">The installation identifier sent at sign-in.</param>
    /// <param name="Environment">The environment selected at sign-in.</param>
    private sealed record Session(Guid Id, string AccessToken, string RefreshToken, Guid DeviceId, AppURLInfo Environment)
    {
        /// <summary>Returns the sign-in identifier without including credentials.</summary>
        public override string ToString() => Id.ToString();
    }
}
