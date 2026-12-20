using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncConfiguration.Models.Config;
using SyncConfiguration.Services;
using SyncConfiguration.Views;
using SyncConfiguration.Views.Authentication;
using System.Collections.ObjectModel;

namespace SyncConfiguration.ViewModels.Authentication;

public partial class LoginPageViewModel : ViewModelBase
{
    internal const string RestoreSessionParameter = "restoreSession";
    private readonly AuthenticationService _authenticationService;

    /// <summary>Gets or sets the email address for sign-in.</summary>
    [ObservableProperty]
    private string emailAddress;

    /// <summary>Gets or sets the list of environments available for sign-in.</summary>
    [ObservableProperty]
    private ObservableCollection<AppURLInfo> appUrlDataSource;

    /// <summary>Gets or sets the environment selected for sign-in.</summary>
    [ObservableProperty]
    private AppURLInfo selectedAppUrl;

    /// <summary>Gets or sets sign-in feedback for the user.</summary>
    [ObservableProperty]
    private string signInStatus;

    /// <summary>Gets or sets whether the saved session is being checked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSignIn))]
    private bool isRestoringSession;

    /// <summary>Gets whether the manual sign-in form is available.</summary>
    public bool CanSignIn => !IsRestoringSession;

    /// <summary>Creates the sign-in form with the configured environments.</summary>
    public LoginPageViewModel(InternalSettingsService settings, INavigationService navigationService,
        AppSettings appSettings, AuthenticationService authenticationService)
        : base(settings, navigationService)
    {
        _authenticationService = authenticationService;
        AppUrlDataSource = new(appSettings.BaseAppUrl);
        SelectedAppUrl = AppUrlDataSource.FirstOrDefault();
    }

    /// <summary>Starts email sign-in for the selected environment.</summary>
    [RelayCommand]
    private async Task Login()
    {
        if (!CanSignIn)
            return;

        if (SelectedAppUrl is null)
        {
            SignInStatus = "Choose an environment to sign in.";
            return;
        }

        try
        {
            await InternalSettingsService.SetSetting(InternalSettingsService.EmailKey, EmailAddress);
            var result = await NavigationService.NavigateAsync(nameof(AuthenticateEmailPage), new NavigationParameters
            {
                { "appUrl", SelectedAppUrl }
            });
            if (!result.Success)
                SignInStatus = "The sign-in page could not open. Try again.";
        }
        catch (Exception)
        {
            SignInStatus = "The sign-in details could not be saved. Try again.";
        }
    }

    /// <summary>Attempts to restore authentication on startup and pre-fills the sign-in email.</summary>
    public override async void OnNavigatedTo(INavigationParameters parameters)
    {
        SignInStatus = string.Empty;
        if (parameters.TryGetValue<bool>(RestoreSessionParameter, out var restoreSession) && restoreSession)
        {
            IsRestoringSession = true;
            try
            {
                // Let Prism finish creating the root window before doing I/O or replacing its page.
                await Task.Yield();
                if (await _authenticationService.RestoreSessionAsync())
                {
                    var result = await NavigationService.NavigateAsync($"/{nameof(NavigationPage)}/{nameof(MainPage)}");
                    if (result.Success)
                        return;

                    SignInStatus = "Your session was restored, but the applications page could not open.";
                }
            }
            catch (Exception)
            {
                SignInStatus = "Your saved sign-in could not be restored. You can sign in again or reopen the app to retry.";
            }
            finally
            {
                IsRestoringSession = false;
            }
        }

        try
        {
            EmailAddress = await InternalSettingsService.GetSetting<string>(InternalSettingsService.EmailKey);
        }
        catch (Exception)
        {
            SignInStatus = "Your saved email address could not be loaded. Enter it to sign in.";
        }
    }
}
