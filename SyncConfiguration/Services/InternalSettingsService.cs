using Microsoft.Maui.Storage;
using System.Text.Json;

namespace SyncConfiguration.Services;

/// <summary>Reads and writes the app's settings in secure storage.</summary>
public class InternalSettingsService(ISecureStorage storage)
{
    internal const string UserTokenKey = "UserToken";
    internal const string EmailKey = "EmailAddress";
    internal const string DeviceIdKey = "DeviceId";
    internal const string RefreshTokenKey = "RefreshToken";
    internal const string UserIdKey = "UserId";
    internal const string CurrentScreenKey = "CurrentScreen";
    internal const string AppURLInfo = "AppURLInfo";

    /// <summary>Reads a stored setting or returns its default when absent.</summary>
    public async Task<T> GetSetting<T>(string key)
    {
        var json = await storage.GetAsync(key);
        return string.IsNullOrEmpty(json) ? default : JsonSerializer.Deserialize<T>(json);
    }

    /// <summary>Saves a setting to secure storage.</summary>
    public Task SetSetting<T>(string key, T value) => storage.SetAsync(key, JsonSerializer.Serialize(value));

    /// <summary>Removes one setting from secure storage.</summary>
    public void RemoveSetting(string key) => storage.Remove(key);
}
