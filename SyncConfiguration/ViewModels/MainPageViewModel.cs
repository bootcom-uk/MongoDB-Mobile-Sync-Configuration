using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncConfiguration.Models.AppDetail;
using SyncConfiguration.Services;
using SyncConfiguration.Views.AppDetails;
using SyncConfiguration.Views.Authentication;

namespace SyncConfiguration.ViewModels;

public partial class MainPageViewModel(
    InternalSettingsService settings,
    INavigationService navigationService,
    AppDetailService appDetailService,
    AuthenticationService authenticationService) : ViewModelBase(settings, navigationService)
{
    /// <summary>Gets the application data for the current environment.</summary>
    public AppDetailService AppDetailService { get; } = appDetailService;

    /// <summary>Gets or sets feedback about loading applications or signing out.</summary>
    [ObservableProperty]
    private string statusMessage;

    /// <summary>Loads applications for the environment associated with the current sign-in.</summary>
    public override async void OnNavigatedTo(INavigationParameters parameters)
    {
        var environment = authenticationService.Environment;
        if (environment is null)
        {
            StatusMessage = "Your session has ended. Log out and sign in again.";
            return;
        }

        try
        {
            StatusMessage = string.Empty;
            await AppDetailService.CollectApps(environment.Url);
        }
        catch (Exception)
        {
            StatusMessage = authenticationService.Environment is null
                ? "Your session has ended. Log out and sign in again."
                : "Applications could not be loaded. Check your connection.";
        }
    }

    /// <summary>Clears the signed-in session and replaces the navigation stack with sign-in.</summary>
    [RelayCommand]
    private async Task Logout()
    {
        try
        {
            await authenticationService.SignOutAsync();
            AppDetailService.Reset();
            var result = await NavigationService.NavigateAsync($"/{nameof(NavigationPage)}/{nameof(LoginPage)}");
            if (!result.Success)
                StatusMessage = "You’re logged out. Reopen the app to sign in again.";
        }
        catch (Exception)
        {
            StatusMessage = "Logout could not be completed. Try again.";
        }
    }

    /// <summary>Opens the editor for an existing application or a new configuration.</summary>
    [RelayCommand]
    private async Task ModifyApp(AppDetail selectedApp)
    {
        if (authenticationService.Environment is null)
            return;

        if (selectedApp is null)
        {
            await NavigationService.NavigateAsync(nameof(ConfigureAppPage));
            return;
        }

        await NavigationService.NavigateAsync(nameof(ConfigureAppPage), new NavigationParameters
        {
            { "appId", selectedApp.Id }
        });
    }
}
