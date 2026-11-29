using Swoovr.Client;
using Swoovr.Contracts;

namespace Swoovr.Mobile;

/// <summary>
/// Signed out: a sign-in button. Signed in: what the API says about this member, worded as on the web
/// (AccountText). The app never works out access, badges or beta status itself (D55).
/// </summary>
public partial class MainPage : ContentPage
{
	internal static readonly AppSignIn Auth = new();
	private bool busy;

	public MainPage()
	{
		InitializeComponent();
        AdviceHeading.Text=SafetyAdvice.Title; AdviceFirst.Text=SafetyAdvice.BeforeConnecting[0]; AdviceSecond.Text=SafetyAdvice.BeforeConnecting[1]; AdviceThird.Text=SafetyAdvice.BeforeConnecting[2];
		DateOfBirth.MaximumDate = DateTime.Today;
		DateOfBirth.MinimumDate = DateTime.Today.AddYears(-120);
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		await RefreshAsync();
	}

	private async Task RefreshAsync()
	{
		if (!Auth.Available) { ShowSignedOut("Sign-in isn't available in this build yet."); SignInButton.IsEnabled = false; return; }
		if (!await Auth.IsSignedInAsync()) { ShowSignedOut(null); return; }
		ShowStatus("Loading your account…");
		SessionSummary? session = null;
		ApiResult<MemberAccount>? me = null;
		try
		{
			var result = await Auth.Members!.SessionAsync();
			if (result.Status == 401) { await Auth.SignOutAsync(); ShowSignedOut("Your session ended. Sign in again."); return; }
			session = result.Value;
			if (session is not null) me = await Auth.Members.MeAsync();
		}
		catch (HttpRequestException) { }
		catch (TaskCanceledException) { }
		ShowAccount(session, me);
        await NativeAppearance.EnsureAccountAsync(Auth);
        FirstUseAdviceCard.IsVisible=false;
        if(me?.Value is {AccountState:"active",PhoneRequired:false,RegisteredNamesRequired:false,DateOfBirth:not null})
            try {FirstUseAdviceCard.IsVisible=(await Auth.Members!.SafetyAdviceAsync()).Value is{Acknowledged:false};}catch(Exception e) when(e is HttpRequestException or TaskCanceledException) { }
	}

	private void ShowSignedOut(string? message)
	{
		(Heading.Text, Intro.Text) = ("Swoovr", "Sign in to see your account.");
		(SignedOutPanel.IsVisible, AccountPanel.IsVisible) = (true, false);
        NativeAppearance.ShowGuestSurface();
        Shell.SetTabBarIsVisible(this, false);
        AppearanceButton.IsVisible=false;FirstUseAdviceCard.IsVisible=false;
		ShowStatus(message);
	}

	private void ShowStatus(string? message) => (Status.Text, Status.IsVisible) = (message, message is not null);

	private void ShowAccount(SessionSummary? session, ApiResult<MemberAccount>? me)
	{
		ShowStatus(null);
		EmailChangeCard.IsVisible = session?.EmailChangeProblem is not null;
		EmailChangeHeading.Text = AccountText.EmailChangeHeading;
		EmailChangeHelp.Text = AccountText.EmailChangeHelp;
		EmailChangeMessage.Text = session?.EmailChangeProblem is {} issue ? AccountText.EmailChangeMessage(issue) : null;
		(SignedOutPanel.IsVisible, AccountPanel.IsVisible) = (false, true);
        NativeAppearance.ShowAccountSurface();
        Shell.SetTabBarIsVisible(this, true);
        AppearanceButton.IsVisible=true;
		if (session is null)
		{
			(Heading.Text, Intro.Text) = ("Swoovr", "We couldn't confirm your session with the Swoovr API. Try signing in again.");
			BetaNotice.IsVisible = LockedCard.IsVisible = RestrictedCard.IsVisible = MemberSections.IsVisible = false;
			Method.Text = EmailVerified.Text = AdultAttested.Text = MemberArea.Text = "—";
			return;
		}
		var blocked = AccountText.BetaBlocked(session);
		(Heading.Text, Intro.Text) = blocked
			? ("Almost there.", "You're signed in. The Swoovr app opens once your email is on the invitation list.")
			: ("You're in.", "Manage your Swoovr account, profile and connections.");
		BetaNotice.IsVisible = blocked;
		Method.Text = AccountText.MethodLabel(session.Method) + (session.MultiFactor ? " + one-time code" : "");
		EmailVerified.Text = session.EmailVerified ? "Verified" : "Not verified yet";
		AdultAttested.Text = session.AdultAttested ? "Confirmed when you joined" : "Not recorded";
		MemberArea.Text = session.MemberArea ? "Allowed" : "Not allowed";
		ShowMember(me);
	}

	private void ShowMember(ApiResult<MemberAccount>? result)
	{
		var locked = result?.Code == ProblemCodes.AccountLocked;
		LockedCard.IsVisible = locked;
        PolicyGateCard.IsVisible=false;
		var account = locked ? null : result?.Value;
		// D325: suspended, terminated, locked or deleting shows only this card (restrictions don't); notices and appeals stay open.
		var restricted = account is not null && MemberText.RestrictedTitle(account.AccountState) is not null;
		RestrictedCard.IsVisible = restricted;
		(RestrictedTitle.Text, RestrictedBody.Text) = (account is null ? null : MemberText.RestrictedTitle(account.AccountState), MemberText.RestrictedBodyFor(account?.AccountState, account?.StatusReference));
		RestrictedNotices.IsVisible = account?.AccountState != "pendingDeletion";
		MemberSections.IsVisible = account is not null && !restricted;
		if (account is null || restricted) return;
        if(account.MfaAccessRequired)
        {
            MemberSections.IsVisible=false;
            if(Navigation.NavigationStack.LastOrDefault() is not MfaPage) MainThread.BeginInvokeOnMainThread(async()=>await Ui.PushAsync(new MfaPage()));
            return;
        }
        if(account.RegisteredNamesRequired)
        {
            MemberSections.IsVisible=false;
            if(Navigation.NavigationStack.LastOrDefault() is not RegisteredNamesPage)
                MainThread.BeginInvokeOnMainThread(async()=>await Ui.PushAsync(new RegisteredNamesPage()));
            return;
        }
		SetupAgeStep.Text=account.DateOfBirth is null?(account.PhoneRequired?"Step 1 of 2 · Verify your mobile first":account.PhoneGateEnabled?"Step 2 of 2 · Confirm date of birth":"Step 1 of 1 · Confirm date of birth"):"";
        if(account.PolicyRequired){MemberSections.IsVisible=false;PolicyGateCard.IsVisible=true;return;}
		AgeCheckCard.IsVisible = account.AgeStatus == "needsVerification";
		// D148: with the gate on, the phone step opens before anything else.
		if (account.PhoneRequired && Navigation.NavigationStack.LastOrDefault() is not PhonePage)
			MainThread.BeginInvokeOnMainThread(async () => await Ui.PushAsync(new PhonePage()));
		BadgeList.Children.Clear();
		var badges = AccountText.OwnBadges(account.Badges); // D475: known badges only, in the verification order
		if (badges.Count == 0)
			BadgeList.Children.Add(new Label { Text = "No badges yet. Each badge shows one check, such as a photo or ID check, once it's done.", Style = Ui.Style("FooterClaims") });
		foreach (var badge in badges)
			BadgeList.Children.Add(new HorizontalStackLayout
			{
				Spacing = 8,
				Children =
				{
					Ui.BadgeIcon(AccountText.BadgeKind(badge.Badge), 20),
					new Label { Text = AccountText.BadgeLabel(badge.Badge) + (badge.CheckedAt is { } at ? $" · checked {at:d MMM yyyy}" : ""), VerticalOptions = LayoutOptions.Center },
				},
			});
		if (account.DateOfBirth is { } dob) DateOfBirth.Date = dob.ToDateTime(TimeOnly.MinValue);
		DateOfBirthVerified.IsVisible = account.DateOfBirth is not null || account.DobCheck == "manualReview";
		DateOfBirthVerified.Text = account.DobCheck == "manualReview"
			? "Swoovr is checking your date of birth against your ID, so it can't be changed for now."
			: account.DateOfBirthVerified ? "Verified with your ID. The saved date is locked." : "Your saved date of birth is locked. Request a correction through support.";
		SaveAge.IsEnabled = DateOfBirth.IsEnabled = account.DobCheck == "none" && (account.DateOfBirth is null || account.DateOfBirthCorrectionUntil>DateTimeOffset.UtcNow);
		SaveAge.IsVisible = SaveAge.IsEnabled;
		// D166: the one-time correction pops up over Me when an approved check reported a different date of birth.
		if (account.DobCheck == "correctionNeeded" && Navigation.ModalStack.Count == 0)
			MainThread.BeginInvokeOnMainThread(async () => await Navigation.PushModalAsync(new DobCorrectionPage(account.DateOfBirth, async updated =>
			{
				ShowMember(new ApiResult<MemberAccount>(200, updated, null));
				AgeMessage.Text = updated.DateOfBirthVerified ? "Thanks. Your date of birth now matches your ID." : "Thanks. It still differs from your ID, so Swoovr's team will check it.";
				await Task.CompletedTask;
			})));
	}

	private async void OnProfile(object? sender, EventArgs e) => await Ui.PushAsync(new ProfilePage());
	private async void OnPhotos(object? sender, EventArgs e) => await Ui.PushAsync(new PhotosPage());
	private async void OnMatching(object? sender, EventArgs e) => await Ui.PushAsync(new MatchingPage());
	private async void OnTravel(object? sender, EventArgs e) => await Ui.PushAsync(new TravelPage());
	private async void OnVerification(object? sender, EventArgs e) => await Ui.PushAsync(new VerificationPage());
	private async void OnAdviceGotIt(object? sender,EventArgs e)
    {
        try{if((await Auth.Members!.AcknowledgeSafetyAdviceAsync()).Value?.Acknowledged==true)FirstUseAdviceCard.IsVisible=false;else ShowStatus("We couldn't save that. Please try again.");}
        catch(Exception error) when(error is HttpRequestException or TaskCanceledException){ShowStatus("We couldn't save that. Please try again.");}
    }
    private async void OnRegisteredNames(object? sender,EventArgs e)=>await Ui.PushAsync(new RegisteredNamesPage());
	private async void OnPolicies(object? sender,EventArgs e)=>await Ui.PushAsync(new PolicyAcceptancePage());
	private async void OnNotices(object? sender, EventArgs e) => await Ui.PushAsync(new NoticesPage());
	private async void OnStanding(object? sender, EventArgs e) => await Ui.PushAsync(new StandingPage());
	private async void OnEmailSupport(object? sender, EventArgs e) => await Ui.PushAsync(new SupportPage());
	private async void OnSupport(object? sender, EventArgs e) => await Ui.PushAsync(new SupportPage());
	internal static async Task<bool> RefreshSignInAsync()
	{
		try { return await Auth.SignInAsync(reauthenticate: true); }
		catch (Exception error) when (error is NativeSignInException or HttpRequestException or TaskCanceledException) { return false; }
	}
	private async void OnEmailRefresh(object? sender, EventArgs e)
	{
		if (busy) return;
		busy = true;
		bool refreshed;
		try { refreshed = await RefreshSignInAsync(); await RefreshAsync(); }
		finally { busy = false; }
		if (!refreshed) ShowStatus("Sign-in was cancelled or unavailable. Try again or contact Support.");
	}
	private async void OnNotifications(object? sender, EventArgs e) => await Ui.PushAsync(new NotificationsPage());
	private async void OnSafety(object? sender, EventArgs e) => await Ui.PushAsync(new SafetyPage());
	private async void OnData(object? sender, EventArgs e) => await Ui.PushAsync(new DataPage());
	private async void OnTerms(object? sender,EventArgs e)=>await Ui.PushAsync(new PublicPolicyPage("terms"));
	private async void OnCommunity(object? sender,EventArgs e)=>await Ui.PushAsync(new PublicPolicyPage("community"));
    private async void OnAppearance(object? sender,EventArgs e)=>await Ui.PushAsync(new AppearancePage());
	private async void OnPrivacy(object? sender, EventArgs e) => await Ui.PushAsync(new PrivacyPage());
	private async void OnMfa(object? sender, EventArgs e) => await Ui.PushAsync(new MfaPage());
	private async void OnPhone(object? sender, EventArgs e) => await Ui.PushAsync(new PhonePage());

	private async void OnSignIn(object? sender, EventArgs e)
	{
		if (busy) return;
		(busy, SignInButton.IsEnabled) = (true, false);
		try
		{
			ShowStatus(await Auth.SignInAsync() ? null : "Sign-in was cancelled.");
		}
		catch (Exception error) when (error is NativeSignInException or HttpRequestException or TaskCanceledException)
		{
			ShowStatus("We couldn't sign you in. Try again.");
		}
		finally { (busy, SignInButton.IsEnabled) = (false, true); }
		if (await Auth.IsSignedInAsync()) await RefreshAsync();
	}

	private async void OnSignOut(object? sender, EventArgs e)
	{
		await Auth.SignOutAsync();
		ShowSignedOut("You're signed out.");
	}

	private async void OnBetaLink(object? sender, TappedEventArgs e) => await Launcher.Default.OpenAsync(AccountText.BetaUrl);

	private async void OnSafetyAdvice(object? sender,EventArgs e)=>await Ui.PushAsync(new SafetyAdvicePage());

	private async void OnSaveAge(object? sender, EventArgs e)
	{
		if (DateOfBirth.Date is not { } date) return;
		if(!await DisplayAlertAsync("Confirm date of birth",$"Save {date:d MMMM yyyy}? This date will be locked after saving.","Confirm and save","Cancel"))return;
		SaveAge.IsEnabled = false;
		var result = await Auth.Members!.SaveAgeAsync(new AgeUpdate(DateOnly.FromDateTime(date), null, true));
		SaveAge.IsEnabled = true;
		if (result.Code is ProblemCodes.InvalidAge or ProblemCodes.DateOfBirthRequired) { AgeMessage.Text = AccountText.InvalidAge; return; }
		if (result.Code == ProblemCodes.DateOfBirthLocked) { AgeMessage.Text = "Your saved date of birth is locked. Request a correction at https://swoovr.com/support."; return; }
		ShowMember(result);
        if(result.Value is not null)await RefreshAsync();
		AgeMessage.Text = result.Code == ProblemCodes.AccountLocked ? null : AccountText.AgeSaved(result.Value);
	}
	private async void OnDobSupport(object? sender,EventArgs e)=>await Ui.PushAsync(new SupportPage(compose:true));

	private async void OnApplyCoupon(object? sender, EventArgs e)
	{
		if (string.IsNullOrWhiteSpace(Coupon.Text)) return;
		ApplyCoupon.IsEnabled = false;
		var result = await Auth.Members!.RedeemAsync(Coupon.Text.Trim());
		ApplyCoupon.IsEnabled = true;
		CouponMessage.Text = AccountText.Coupon(result).Message;
		if (result.Value is not null) { ShowMember(result); Coupon.Text = null; }
	}
}
