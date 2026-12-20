using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncConfiguration.Models.Config;
using SyncConfiguration.Services;
using SyncConfiguration.Views;

namespace SyncConfiguration.ViewModels.Authentication;

public partial class AuthenticateEmailPageViewModel(
    InternalSettingsService settings,
    INavigationService navigationService,
    AuthenticationService authenticationService) : ViewModelBase(settings, navigationService)
{
    private AppURLInfo _environment;

    /// <summary>Gets or sets whether the code request popup is displayed.</summary>
    [ObservableProperty]
    private bool openPopup;

    /// <summary>Gets or sets the code entered by the user.</summary>
    [ObservableProperty]
    private string quickAccessCode;

    /// <summary>Gets or sets feedback about sending or verifying the sign-in code.</summary>
    [ObservableProperty]
    private string signInStatus;

    /// <summary>Exchanges the code for a saved session and opens the applications page.</summary>
    [RelayCommand]
    private async Task CompleteSignIn()
    {
        try
        {
            SignInStatus = string.Empty;
            if (!await authenticationService.CompleteSignInAsync(QuickAccessCode, _environment))
            {
                SignInStatus = "That code was rejected. Check the code or go back to request a new one.";
                return;
            }

            var result = await NavigationService.NavigateAsync($"/{nameof(NavigationPage)}/{nameof(MainPage)}");
            if (!result.Success)
                SignInStatus = "You’re signed in. Reopen the app to load your applications.";
        }
        catch (Exception)
        {
            SignInStatus = "Sign-in could not be completed. Check your connection and try again.";
        }
    }

    /// <summary>Requests a code when the user opens the verification page.</summary>
    public override async void OnNavigatedTo(INavigationParameters parameters)
    {
        _environment = parameters.GetValue<AppURLInfo>("appUrl");
        OpenPopup = true;
        try
        {
            var email = await InternalSettingsService.GetSetting<string>(InternalSettingsService.EmailKey);
            await authenticationService.SendSignInCodeAsync(email, _environment);
        }
        catch (Exception)
        {
            SignInStatus = "The code could not be sent. Go back to sign-in and try again.";
        }
        finally
        {
            OpenPopup = false;
        }
    }
}
