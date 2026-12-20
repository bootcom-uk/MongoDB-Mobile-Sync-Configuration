using CommunityToolkit.Mvvm.ComponentModel;
using MongoDB.Sync.Models;
using Services;
using SyncConfiguration.Convertors;
using SyncConfiguration.Models.AppDetail;
using System.Collections.ObjectModel;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SyncConfiguration.Services
{
    public partial class AppDetailService(HttpService httpService, AuthenticationService authenticationService) : ObservableObject
    {

        /// <summary>Gets or sets the API URL for the current environment.</summary>
        [ObservableProperty]
        private string appUrl;

        /// <summary>Builds a request that can refresh credentials within its original sign-in.</summary>
        private HttpRequestBuilder CreateAuthenticatedRequest(string url, HttpMethod method)
        {
            var sessionId = authenticationService.SessionId;
            string accessToken = null;
            return httpService.CreateBuilder(new Uri(url), method)
                .PreRequest(request =>
                {
                    accessToken = authenticationService.GetAccessToken(sessionId);
                    if (accessToken is null)
                        throw new InvalidOperationException("The sign-in session has ended.");

                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    return Task.CompletedTask;
                })
                .OnStatus(System.Net.HttpStatusCode.Unauthorized, _ =>
                    authenticationService.RefreshAfterUnauthorizedAsync(sessionId, accessToken))
                .WithRetry(3);
        }

        /// <summary>Clears application data belonging to the previous sign-in.</summary>
        public void Reset()
        {
            AppDetails = new();
            AppUrl = null;
        }

        /// <summary>Gets or sets the list of applications in the current environment.</summary>
        [ObservableProperty]
        ObservableCollection<AppDetail> appDetails;


        /// <summary>Loads the schema available to the signed-in user.</summary>
        public async Task<IEnumerable<EditDatabaseModel>> GetSchema()
        {
            var builder = CreateAuthenticatedRequest($"{AppUrl}{Endpoints.GetSchemaPath}", HttpMethod.Get);
            var response = await builder.SendAsync<IEnumerable<EditDatabaseModel>>();
            if (response is null || !response.Success || response.Result is null)
            {
                throw new InvalidOperationException("The database schema could not be loaded.");
            }
            var result = response.Result!.ToList();
            result.Remove(result.FirstOrDefault(record => record.DatabaseName == "AppServices"));
            result.Remove(result.FirstOrDefault(record => record.DatabaseName == "admin"));
            result.Remove(result.FirstOrDefault(record => record.DatabaseName == "local"));
            return result;
        }

        /// <summary>Loads the applications for the signed-in environment.</summary>
        public async Task CollectApps(string appUrl)
        {
            AppUrl = appUrl;
            var apps = new ObservableCollection<AppDetail>();
            AppDetails = apps;

            var builder = CreateAuthenticatedRequest($"{appUrl}{Endpoints.GetAppsPath}", HttpMethod.Get);
            var response = await builder.SendAsync<List<AppDetail>>();
            if (response is null || !response.Success || response.Result is null)
                throw new InvalidOperationException("Applications could not be loaded.");

            if (ReferenceEquals(AppDetails, apps))
                AppDetails = new(response.Result);
        }

        /// <summary>Requests a resync of the specified collection.</summary>
        public async Task ReSyncCollection(AppDetail appDetail, string databaseName, string collectionName)
        {
            var builder = CreateAuthenticatedRequest($"{AppUrl}/SyncCollection/{databaseName}/{collectionName}", HttpMethod.Post);
            var response = await builder
                .WithJsonContent(appDetail, new()
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    Converters = { new ObjectIdConverter() }
                })
                .SendAsync();
            if (response is null)
            {
                return;
            }
        }

        /// <summary>Saves the application configuration and reports a failed request to the caller.</summary>
        public async Task<string> SaveApp(AppDetail appDetail)
        {
            var builder = CreateAuthenticatedRequest(AppUrl, HttpMethod.Post);
            var response = await builder
                .WithJsonContent(appDetail, new()
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    Converters = { new ObjectIdConverter() }
                })
                .SendAsync();
            if (response?.Success == true)
                return string.Empty;

            return response is not null && (int)response.StatusCode != 0
                ? $"The server could not confirm the save (HTTP {(int)response.StatusCode}). Your draft is still open."
                : "Could not confirm the save. Check your connection and sign-in. Your draft is still open.";
        }

    }
}
