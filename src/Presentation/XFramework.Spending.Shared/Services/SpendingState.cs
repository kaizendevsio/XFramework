using System.Text.Json;
using Spending.Contracts;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

public enum SpendingMode { SignedOut, Live, Demo }

/// <summary>Tabs. In the UI, Overview is labelled "Home" and Settings is labelled "You".</summary>
public enum SpendingView { Overview, Wallets, Activity, Settings }

/// <summary>Framework7 visual theme. Both themes share every behaviour; only the look and motion differ.</summary>
public enum SpendingTheme { Ios, Material }

/// <summary>Light or dark colours. <see cref="System"/> follows the device setting.</summary>
public enum SpendingAppearance { System, Light, Dark }

/// <summary>
/// Animation level. <see cref="System"/> follows the device's reduce-motion setting; <see cref="Full"/> plays
/// all motion even when the device asks for less; <see cref="Reduced"/> keeps only instant state changes.
/// </summary>
public enum SpendingMotion { System, Full, Reduced }

/// <summary>Pages that can be pushed onto a tab's stack. <see cref="Root"/> is the tab's own page.</summary>
public enum SpendingPage
{
    Root, Wallet, Entry, Category, About, Trends, EntryEdit, Categories, CategoryEdit, Labels, LabelEdit,
    WalletSettings, WalletEdit, Preferences, Budgets, Budget, BudgetEdit, Appearance
}

/// <summary>One page in a tab's navigation stack. <paramref name="Key"/> is unique per pushed page instance.</summary>
public sealed record SpendingRoute(int Key, SpendingPage Page, Guid Id = default, string? Name = null,
    string? Currency = null, SpendingEntry? Entry = null, EntryKind Kind = EntryKind.Expense);

public enum RouteDirection { Forward, Backward }

/// <summary>A page transition in progress on one tab. The view renders Framework7's router-transition classes from it.</summary>
public sealed record RouteTransition(SpendingView View, RouteDirection Direction);

public sealed record SpendingToast(int Id, string Title, string Body);

public sealed record ConfirmRequest(string Title, string Body, string ConfirmText, string CancelText = "Cancel", bool Destructive = false);

/// <summary>
/// UI state for one Spending app instance (one browser tab or one MAUI window). Holds the active mode,
/// loaded wallets and the selected UTC reporting month, and routes commands to the live or demo backend.
/// Errors are converted to readable messages; the state never falls back from live to demo by itself.
/// </summary>
public sealed class SpendingState(SpendingApiClient api, SpendingOptions options, TimeProvider clock)
{
    private ISpendingBackend? _backend;
    private CancellationTokenSource _lifetime = new();
    private int _loadVersion;
    private bool _initializing;

    public event Action? Changed;

    public SpendingMode Mode { get; private set; }
    public SpendingView View { get; private set; } = SpendingView.Overview;
    public bool IsInitialized { get; private set; }
    public bool IsLoading { get; private set; }
    public bool HasLoaded { get; private set; }
    public string? LoadError { get; private set; }
    /// <summary>Message shown on the sign-in screen after the app ended a session (e.g. it expired).</summary>
    public string? SignedOutNotice { get; private set; }
    public DateTimeOffset? LastRefreshed { get; private set; }

    public IReadOnlyList<SpendingWallet> Wallets { get; private set; } = [];
    public IReadOnlyList<WalletOption> WalletOptions { get; private set; } = [];
    public IReadOnlyList<SpendingEntry> Activity { get; private set; } = [];

    /// <summary>First day of the selected reporting month, UTC.</summary>
    public DateTime Month { get; private set; }
    public string? SelectedCurrency { get; private set; }

    // Dialog requests, so any page (or the mobile add button) can open the shared dialogs.
    public EntryKind? EntryDialogKind { get; private set; }
    public Guid? EntryDialogWalletId { get; private set; }
    public bool TransferDialogOpen { get; private set; }
    public bool CreateWalletDialogOpen { get; private set; }

    // App-owned feedback (replaces a component library's toast and confirm services).
    private readonly List<SpendingToast> _toasts = [];
    private int _toastId;
    private TaskCompletionSource<bool>? _confirm;
    public IReadOnlyList<SpendingToast> Toasts => _toasts;
    public ConfirmRequest? PendingConfirm { get; private set; }

    public SpendingOptions Options => options;
    public SpendingSession? Session => api.Session;
    public bool IsLiveConfigured => options.IsConfigured;
    public bool IsDemo => Mode == SpendingMode.Demo;
    public bool IsSignedIn => Mode != SpendingMode.SignedOut;
    public string DisplayName => Mode switch
    {
        SpendingMode.Demo => DemoSpendingBackend.DemoDisplayName,
        SpendingMode.Live => api.Session?.DisplayName ?? "Signed in",
        _ => string.Empty
    };

    public DateTimeOffset Now => clock.GetUtcNow();
    public DateTime CurrentMonth => FirstOfMonth(clock.GetUtcNow().UtcDateTime);
    public bool IsCurrentMonth => Month == CurrentMonth;

    /// <summary>Currencies of the loaded wallets, most-used first. Totals are only ever shown per currency.</summary>
    public IReadOnlyList<string> Currencies => (OverviewWallets.Count > 0 ? OverviewWallets : Wallets).GroupBy(x => x.Currency)
        .OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key).ToList();

    // ── Customization: categories, labels, wallet presentation, budgets, preferences ─────────────
    // The profile is saved whole with its Version; a conflict reloads it and the person makes the change again.

    public SpendingCustomization? Customization { get; private set; }
    public bool IsSaving { get; private set; }
    public SpendingPreferences Preferences => Customization?.Preferences ?? new SpendingPreferences();

    /// <summary>Hide-amounts is on, and the person hasn't tapped to show them for now.</summary>
    public bool AmountsHidden => Preferences.HideAmounts && !_amountsRevealed;
    private bool _amountsRevealed;

    public void ToggleAmountsRevealed()
    {
        _amountsRevealed = !_amountsRevealed;
        Notify();
    }

    public IReadOnlyList<SpendingCategory> CategoriesOf(EntryKind kind, bool archived = false) => (Customization?.Categories ?? [])
        .Where(c => c.Kind == kind.ToString() && c.Archived == archived).OrderBy(c => c.Order).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public SpendingCategory? FindCategory(Guid id) => Customization?.Categories.FirstOrDefault(c => c.Id == id);

    /// <summary>The category definition behind an entry: by id, else by its (legacy) name for that kind.</summary>
    public SpendingCategory? CategoryOf(SpendingEntry entry) => entry.CategoryId is { } id && FindCategory(id) is { } found
        ? found : CategoryNamed(entry.Category, entry.Kind);

    public SpendingCategory? CategoryNamed(string name, EntryKind kind) => Customization?.Categories
        .Where(c => c.Kind == kind.ToString()).OrderBy(c => c.Archived)
        .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal) || string.Equals(c.LegacyName, name, StringComparison.Ordinal));

    public IReadOnlyList<SpendingLabel> LabelsList(bool archived = false) => (Customization?.Labels ?? [])
        .Where(l => l.Archived == archived).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public SpendingLabel? FindLabel(Guid id) => Customization?.Labels.FirstOrDefault(l => l.Id == id);

    public SpendingBudget? FindBudget(Guid id) => Customization?.Budgets.FirstOrDefault(b => b.Id == id);

    public WalletPresentation? PresentationOf(Guid walletId) => Customization?.Wallets.FirstOrDefault(w => w.WalletId == walletId);

    /// <summary>All wallets in the person's order (wallets without a saved position keep their loaded order, after the rest).</summary>
    public IReadOnlyList<SpendingWallet> OrderedWallets => Wallets
        .Select((w, i) => (w, order: PresentationOf(w.Id)?.Order ?? 10_000 + i)).OrderBy(x => x.order).Select(x => x.w).ToList();

    public bool IsHidden(Guid walletId) => PresentationOf(walletId)?.Hidden == true;

    /// <summary>Hidden wallets and wallets excluded from the overview are left out of Home totals and charts.</summary>
    public bool CountsInOverview(Guid walletId) => PresentationOf(walletId) is not { } p || (!p.Hidden && !p.ExcludeFromOverview);

    public IReadOnlyList<SpendingWallet> VisibleWallets => OrderedWallets.Where(w => !IsHidden(w.Id)).ToList();
    public IReadOnlyList<SpendingWallet> OverviewWallets => OrderedWallets.Where(w => CountsInOverview(w.Id)).ToList();
    public IReadOnlyList<SpendingEntry> OverviewActivity => Activity.Where(e => CountsInOverview(e.WalletId)).ToList();
    public IReadOnlyList<SpendingEntry> VisibleActivity => Activity.Where(e => !IsHidden(e.WalletId)).ToList();
    public int LeftOutOfOverview => Wallets.Count(w => !CountsInOverview(w.Id));

    /// <summary>
    /// Saves a change to the profile. Form checks run first (throwing a readable <see cref="SpendingException"/>);
    /// on a failed save, including a version conflict, the latest profile is reloaded and the error is rethrown.
    /// </summary>
    public async Task SaveCustomizationAsync(Func<SpendingCustomization, SpendingCustomization> change)
    {
        var backend = _backend ?? throw new SpendingException("Sign in or open the demo to continue.");
        var current = Customization ?? throw new SpendingException("Your settings haven't loaded yet. Refresh and try again.");
        var next = change(current);
        CustomizationRules.Validate(current, next, Wallets);
        var token = _lifetime.Token;
        IsSaving = true;
        Notify();
        try
        {
            var saved = await backend.SaveCustomizationAsync(next, token);
            if (token.IsCancellationRequested) return;
            ApplyCustomization(saved);
        }
        catch (Exception ex)
        {
            var message = Fail(ex);
            if (!token.IsCancellationRequested && _backend is not null)
            {
                try { ApplyCustomization(await backend.GetCustomizationAsync(token)); }
                catch (Exception) { /* keep what we had; the message below still explains the failure */ }
            }
            throw new SpendingException(message);
        }
        finally
        {
            IsSaving = false;
            Notify();
        }
        await RefreshAllAsync(); // category and wallet names in activity follow the saved profile
    }

    /// <summary>
    /// Changes an entry's category, labels, note or date. Amounts and wallets never change here. Afterwards the
    /// reporting month is the one the entry is dated in, so the entry (and Activity) shows where it landed.
    /// </summary>
    public async Task AnnotateAsync(SpendingEntryAnnotation annotation)
    {
        var backend = _backend ?? throw new SpendingException("Sign in or open the demo to continue.");
        IsSaving = true;
        Notify();
        try
        {
            var saved = await backend.AnnotateEntryAsync(annotation, _lifetime.Token);
            Month = FirstOfMonth(saved.EffectiveAt == default ? annotation.EffectiveAt : saved.EffectiveAt); // show the month it now belongs to
        }
        catch (Exception ex)
        {
            var message = Fail(ex);
            _ = RefreshAllAsync(); // show the latest version of the entry
            throw new SpendingException(message);
        }
        finally
        {
            IsSaving = false;
            Notify();
        }
        await RefreshAllAsync();
    }

    /// <summary>Finds an entry in the loaded month or any cached month.</summary>
    public SpendingEntry? FindEntry(Guid id)
        => Activity.FirstOrDefault(x => x.Id == id) ?? _history.Values.SelectMany(x => x).FirstOrDefault(x => x.Id == id);

    private void ApplyCustomization(SpendingCustomization profile)
    {
        Customization = profile;
        SpendingInsights.UseNumberFormat(profile.Preferences.NumberFormat);
    }

    public IReadOnlyList<WalletOption> AvailableWalletOptions => WalletOptions
        .Where(option => Wallets.All(wallet => wallet.WalletTypeId != option.Id)).ToList();

    public SpendingWallet? FindWallet(Guid id) => Wallets.FirstOrDefault(x => x.Id == id);

    // ── Lifecycle ───────────────────────────────────────────────────────────────────────────────

    public async Task InitializeAsync()
    {
        if (IsInitialized || _initializing) return;
        _initializing = true;
        Month = CurrentMonth;
        try
        {
            await api.RestoreAsync();
        }
        catch (Exception)
        {
            SignedOutNotice = "Your saved sign-in could not be read on this device. Please sign in again.";
        }
        if (api.Session is not null) StartMode(SpendingMode.Live, new LiveSpendingBackend(api));
        IsInitialized = true;
        _initializing = false;
        Notify();
        if (Mode == SpendingMode.Live) await RefreshAsync();
    }

    public async Task SignInAsync(string username, string password)
    {
        try
        {
            await api.LoginAsync(username, password, _lifetime.Token);
        }
        catch (Exception ex)
        {
            throw new SpendingException(Describe(ex));
        }
        SignedOutNotice = null;
        StartMode(SpendingMode.Live, new LiveSpendingBackend(api));
        Notify();
        await RefreshAsync();
    }

    /// <summary>Starts the clearly labelled, in-memory demo. Only called from an explicit user action.</summary>
    public async Task StartDemoAsync()
    {
        SignedOutNotice = null;
        StartMode(SpendingMode.Demo, new DemoSpendingBackend(clock));
        Notify();
        await RefreshAsync();
    }

    public async Task ResetDemoAsync()
    {
        if (Mode != SpendingMode.Demo) return;
        await StartDemoAsync();
    }

    public async Task SignOutAsync()
    {
        var wasLive = Mode == SpendingMode.Live;
        EndMode(null);
        if (wasLive)
        {
            try { await api.LogoutAsync(); }
            catch (Exception)
            {
                // The local session is always cleared by LogoutAsync; a failed server call must not keep the user signed in.
            }
        }
        Notify();
    }

    // ── Theme ──────────────────────────────────────────────────────────────────────────────────

    public SpendingTheme Theme { get; private set; } = SpendingTheme.Ios;

    public void SetTheme(SpendingTheme theme)
    {
        if (Theme == theme) return;
        Theme = theme;
        Notify();
    }

    public SpendingAppearance Appearance { get; private set; } = SpendingAppearance.System;

    /// <summary>The device's own dark-mode setting, reported by the host page.</summary>
    public bool SystemPrefersDark { get; private set; }

    public bool IsDark => Appearance == SpendingAppearance.Dark || (Appearance == SpendingAppearance.System && SystemPrefersDark);

    public void SetAppearance(SpendingAppearance appearance)
    {
        if (Appearance == appearance) return;
        Appearance = appearance;
        Notify();
    }

    public void SetSystemPrefersDark(bool dark)
    {
        if (SystemPrefersDark == dark) return;
        SystemPrefersDark = dark;
        Notify();
    }

    public SpendingMotion Motion { get; private set; } = SpendingMotion.System;

    /// <summary>The device's own reduce-motion setting (e.g. Windows "Animation effects" off), reported by the host page.</summary>
    public bool SystemPrefersReducedMotion { get; private set; }

    public bool IsReducedMotion => Motion == SpendingMotion.Reduced || (Motion == SpendingMotion.System && SystemPrefersReducedMotion);

    public void SetMotion(SpendingMotion motion)
    {
        if (Motion == motion) return;
        Motion = motion;
        Notify();
    }

    public void SetSystemPrefersReducedMotion(bool reduced)
    {
        if (SystemPrefersReducedMotion == reduced) return;
        SystemPrefersReducedMotion = reduced;
        Notify();
    }

    // ── Navigation ─────────────────────────────────────────────────────────────────────────────
    // Each tab keeps its own stack of pages (like iOS tab bars). Pushing or popping runs Framework7's CSS
    // page transition for the theme's duration, then settles the stack. One transition at a time per app,
    // which also stops double taps from pushing a page twice.

    private readonly Dictionary<SpendingView, List<SpendingRoute>> _stacks = [];
    private int _routeKey;

    public RouteTransition? Transition { get; private set; }

    public IReadOnlyList<SpendingRoute> StackOf(SpendingView view) => Stack(view);

    private List<SpendingRoute> Stack(SpendingView view)
    {
        if (!_stacks.TryGetValue(view, out var stack))
        {
            stack = [new SpendingRoute(++_routeKey, SpendingPage.Root)];
            _stacks[view] = stack;
        }
        return stack;
    }

    /// <summary>Title of a page, used for navbars and back labels.</summary>
    public static string TitleOf(SpendingView view, SpendingRoute route) => route.Page switch
    {
        SpendingPage.Wallet => route.Name ?? "Wallet",
        SpendingPage.Entry => route.Entry is { } e ? SpendingInsights.KindLabel(e.Kind) : "Entry",
        SpendingPage.Category => route.Name ?? "Category",
        SpendingPage.About => "How it works",
        SpendingPage.Trends => "Trends",
        SpendingPage.EntryEdit => "Edit entry",
        SpendingPage.Categories => "Categories",
        SpendingPage.CategoryEdit => route.Id == Guid.Empty ? "New category" : "Edit category",
        SpendingPage.Labels => "Labels",
        SpendingPage.LabelEdit => route.Id == Guid.Empty ? "New label" : "Edit label",
        SpendingPage.WalletSettings => "Wallet settings",
        SpendingPage.WalletEdit => route.Name ?? "Wallet",
        SpendingPage.Preferences => "Preferences",
        SpendingPage.Appearance => "Appearance",
        SpendingPage.Budgets => "Budgets",
        SpendingPage.Budget => route.Name ?? "Budget",
        SpendingPage.BudgetEdit => route.Id == Guid.Empty ? "New budget" : "Edit budget",
        _ => view switch
        {
            SpendingView.Wallets => "Wallets",
            SpendingView.Activity => "Activity",
            SpendingView.Settings => "You",
            _ => "Home"
        }
    };

    /// <summary>Switches tab. Tapping the tab you are on goes back to its first page.</summary>
    public async Task NavigateAsync(SpendingView view)
    {
        if (View != view)
        {
            View = view;
            Notify();
            return;
        }
        var stack = Stack(view);
        if (stack.Count < 2 || Transition is not null) return;
        stack.RemoveRange(1, stack.Count - 2); // animate from the top page straight back to the root
        await BackAsync();
    }

    public void Navigate(SpendingView view) => _ = NavigateAsync(view);

    public Task OpenWalletAsync(SpendingWallet wallet) => PushAsync(SpendingPage.Wallet, id: wallet.Id, name: wallet.Name);

    public Task OpenEntryAsync(SpendingEntry entry) => PushAsync(SpendingPage.Entry, id: entry.Id, entry: entry);

    /// <summary>
    /// Opens a category's page for one currency. The page matches entries by <paramref name="categoryId"/> (stable across
    /// renames and duplicate names); <paramref name="name"/> is only the title, and the match when there's no id.
    /// </summary>
    public Task OpenCategoryAsync(Guid? categoryId, string name, string currency, EntryKind kind = EntryKind.Expense)
        => PushAsync(SpendingPage.Category, id: categoryId ?? Guid.Empty, name: name, currency: currency, kind: kind);

    public Task OpenCategoryAsync(CategoryShare share, string currency, EntryKind kind)
        => OpenCategoryAsync(share.CategoryId, share.Category, currency, kind);

    public Task OpenAboutAsync() => PushAsync(SpendingPage.About);

    public Task OpenTrendsAsync() => PushAsync(SpendingPage.Trends);

    public Task OpenEntryEditAsync(SpendingEntry entry) => PushAsync(SpendingPage.EntryEdit, id: entry.Id, entry: entry);
    public Task OpenCategoriesAsync() => PushAsync(SpendingPage.Categories);
    /// <summary>Edits a category, or creates one of <paramref name="kind"/> when <paramref name="id"/> is empty.</summary>
    public Task OpenCategoryEditAsync(Guid id, EntryKind kind) => PushAsync(SpendingPage.CategoryEdit, id: id, name: kind.ToString());
    public Task OpenLabelsAsync() => PushAsync(SpendingPage.Labels);
    public Task OpenLabelEditAsync(Guid id) => PushAsync(SpendingPage.LabelEdit, id: id);
    public Task OpenWalletSettingsAsync() => PushAsync(SpendingPage.WalletSettings);
    public Task OpenWalletEditAsync(SpendingWallet wallet) => PushAsync(SpendingPage.WalletEdit, id: wallet.Id, name: wallet.Name);
    public Task OpenPreferencesAsync() => PushAsync(SpendingPage.Preferences);
    public Task OpenAppearanceAsync() => PushAsync(SpendingPage.Appearance);
    public Task OpenBudgetsAsync() => PushAsync(SpendingPage.Budgets);
    public Task OpenBudgetAsync(SpendingBudget budget) => PushAsync(SpendingPage.Budget, id: budget.Id, name: budget.Name);
    public Task OpenBudgetEditAsync(Guid id) => PushAsync(SpendingPage.BudgetEdit, id: id);

    private async Task PushAsync(SpendingPage page, Guid id = default, string? name = null, string? currency = null, SpendingEntry? entry = null,
        EntryKind kind = EntryKind.Expense)
    {
        if (Transition is not null || !IsSignedIn) return;
        var view = View;
        Stack(view).Add(new SpendingRoute(++_routeKey, page, id, name, currency, entry, kind));
        var transition = new RouteTransition(view, RouteDirection.Forward);
        Transition = transition;
        Notify();
        await Task.Delay(TransitionDuration(RouteDirection.Forward));
        if (Transition != transition) return;
        Transition = null;
        Notify();
    }

    public async Task BackAsync()
    {
        if (Transition is not null) return;
        var view = View;
        var stack = Stack(view);
        if (stack.Count < 2) return;
        var leaving = stack[^1];
        var transition = new RouteTransition(view, RouteDirection.Backward);
        Transition = transition;
        Notify();
        await Task.Delay(TransitionDuration(RouteDirection.Backward));
        if (Transition != transition) return; // the stacks were reset meanwhile (sign out, demo reset)
        stack.Remove(leaving);
        Transition = null;
        Notify();
    }

    /// <summary>
    /// Finishes an iOS edge swipe-back: the page has already been dragged off screen by the gesture,
    /// so it is removed without playing the back transition again.
    /// </summary>
    public void CompleteSwipeBack(SpendingView view)
    {
        if (Transition is not null) return;
        var stack = Stack(view);
        if (stack.Count < 2) return;
        stack.RemoveAt(stack.Count - 1);
        Notify();
    }

    /// <summary>Matches --f7-page-transition-duration (400ms; Material plays its back transition at half that).</summary>
    private TimeSpan TransitionDuration(RouteDirection direction) =>
        TimeSpan.FromMilliseconds(IsReducedMotion ? 30 : Theme == SpendingTheme.Material && direction == RouteDirection.Backward ? 220 : 420);

    /// <summary>How long a closing sheet keeps its close transition: iOS 300ms, Material 400ms, instant when motion is reduced.</summary>
    public TimeSpan SheetCloseDuration => TimeSpan.FromMilliseconds(IsReducedMotion ? 30 : Theme == SpendingTheme.Ios ? 320 : 420);

    public void SelectCurrency(string currency)
    {
        if (SelectedCurrency == currency || !Currencies.Contains(currency)) return;
        SelectedCurrency = currency;
        Notify();
    }

    public Task ShowPreviousMonthAsync() => SetMonthAsync(Month.AddMonths(-1));

    public Task ShowNextMonthAsync() => IsCurrentMonth ? Task.CompletedTask : SetMonthAsync(Month.AddMonths(1));

    public Task ShowCurrentMonthAsync() => SetMonthAsync(CurrentMonth);

    /// <summary>Shows one month in Activity (used by the trend table).</summary>
    public async Task ShowMonthInActivityAsync(DateTime month)
    {
        View = SpendingView.Activity;
        Notify();
        await SetMonthAsync(month);
    }

    private async Task SetMonthAsync(DateTime month)
    {
        month = FirstOfMonth(month);
        if (month > CurrentMonth) month = CurrentMonth;
        if (month == Month && HasLoaded) return;
        Month = month;
        await RefreshAsync();
    }

    public void OpenEntryDialog(EntryKind kind, Guid? walletId = null)
    {
        EntryDialogKind = kind is EntryKind.Income ? EntryKind.Income : EntryKind.Expense;
        EntryDialogWalletId = walletId;
        Notify();
    }
    public void CloseEntryDialog() { EntryDialogKind = null; EntryDialogWalletId = null; Notify(); }
    public void OpenTransferDialog() { TransferDialogOpen = true; Notify(); }
    public void CloseTransferDialog() { TransferDialogOpen = false; Notify(); }
    public void OpenCreateWalletDialog() { CreateWalletDialogOpen = true; Notify(); }
    public void CloseCreateWalletDialog() { CreateWalletDialogOpen = false; Notify(); }

    /// <summary>Shows a short confirmation at the top of the screen; it dismisses itself.</summary>
    public void ShowToast(string title, string body)
    {
        var toast = new SpendingToast(++_toastId, title, body);
        _toasts.Clear();
        _toasts.Add(toast);
        Notify();
        _ = DismissToastLaterAsync(toast.Id);
    }

    public void DismissToast(int id)
    {
        if (_toasts.RemoveAll(x => x.Id == id) > 0) Notify();
    }

    private async Task DismissToastLaterAsync(int id)
    {
        await Task.Delay(TimeSpan.FromSeconds(2.8));
        DismissToast(id);
    }

    /// <summary>Asks the person to confirm in a bottom sheet. Resolves false if dismissed or superseded.</summary>
    public Task<bool> ConfirmAsync(ConfirmRequest request)
    {
        _confirm?.TrySetResult(false);
        _confirm = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PendingConfirm = request;
        Notify();
        return _confirm.Task;
    }

    public void ResolveConfirm(bool confirmed)
    {
        var pending = _confirm;
        _confirm = null;
        PendingConfirm = null;
        Notify();
        pending?.TrySetResult(confirmed);
    }

    // ── History: several UTC months for trends and drilldowns ──────────────────────────────────
    // Built from the same activity contract as the month view, one request per month, cached per month.
    // Past months cannot change from this app (entries are recorded now, never backdated), so they stay
    // cached until the wallet list changes, the mode ends, or the person refreshes. The current month is
    // replaced on every refresh, including the one after each write.

    private readonly Dictionary<DateTime, IReadOnlyList<SpendingEntry>> _history = [];
    private string _historyWallets = string.Empty;
    private int _historyVersion;

    /// <summary>Range of the trend charts, in months ending with the current month: 3, 6 or 12.</summary>
    public int TrendMonths { get; private set; } = 6;
    public bool IsHistoryLoading { get; private set; }
    public string? HistoryError { get; private set; }

    public void SetTrendMonths(int months)
    {
        if (months is not (3 or 6 or 12) || months == TrendMonths) return;
        TrendMonths = months;
        Notify();
        _ = EnsureHistoryAsync(months);
    }

    /// <summary>The last <paramref name="count"/> UTC months, oldest first, ending with the current month.</summary>
    public IReadOnlyList<DateTime> RecentMonths(int count)
        => Enumerable.Range(0, count).Select(i => CurrentMonth.AddMonths(i - count + 1)).ToList();

    public bool HasHistory(int count) => RecentMonths(count).All(_history.ContainsKey);

    public IReadOnlyList<SpendingEntry>? EntriesIn(DateTime month) => _history.GetValueOrDefault(FirstOfMonth(month));

    /// <summary>Loads any of the last <paramref name="count"/> months not yet cached.</summary>
    public Task EnsureHistoryAsync(int count) => EnsureMonthsAsync(RecentMonths(count));

    public bool HasMonths(IEnumerable<DateTime> months) => months.All(m => _history.ContainsKey(FirstOfMonth(m)));

    /// <summary>Loads the given UTC months that are not cached yet, four requests at a time.</summary>
    public async Task EnsureMonthsAsync(IReadOnlyList<DateTime> months)
    {
        if (_backend is not { } backend || !HasLoaded || IsHistoryLoading) return;
        var missing = months.Select(FirstOfMonth).Where(m => m <= CurrentMonth && !_history.ContainsKey(m)).Distinct().ToList();
        if (missing.Count == 0) return;
        var version = _historyVersion;
        var token = _lifetime.Token;
        var wallets = Wallets;
        IsHistoryLoading = true;
        HistoryError = null;
        Notify();
        try
        {
            foreach (var chunk in missing.Chunk(4))
            {
                var results = await Task.WhenAll(chunk.Select(m => backend.GetActivityAsync(m, wallets, token)));
                if (version != _historyVersion) return;
                for (var i = 0; i < chunk.Length; i++) _history.TryAdd(chunk[i], results[i]);
                Notify();
            }
        }
        catch (Exception ex) when (version == _historyVersion)
        {
            HistoryError = Fail(ex);
        }
        finally
        {
            if (version == _historyVersion)
            {
                IsHistoryLoading = false;
                Notify();
            }
        }
        // The range may have grown while this load ran.
        if (version == _historyVersion && HistoryError is null && !HasHistory(TrendMonths)) await EnsureHistoryAsync(TrendMonths);
    }

    private void RememberMonth(DateTime month, IReadOnlyList<SpendingWallet> wallets, IReadOnlyList<SpendingEntry> activity)
    {
        var signature = string.Join(",", wallets.Select(x => x.Id).Order());
        if (signature != _historyWallets)
        {
            _historyWallets = signature;
            ClearHistory();
        }
        _history[month] = activity;
    }

    private void ClearHistory()
    {
        _historyVersion++;
        _history.Clear();
        IsHistoryLoading = false;
        HistoryError = null;
    }

    // ── Data ───────────────────────────────────────────────────────────────────────────────────

    public async Task RefreshAsync()
    {
        if (_backend is not { } backend) return;
        var version = ++_loadVersion;
        var token = _lifetime.Token;
        IsLoading = true;
        LoadError = null;
        Notify();
        try
        {
            var profileTask = backend.GetCustomizationAsync(token);
            var (wallets, walletOptions) = await backend.GetWalletsAsync(token);
            var profile = await profileTask;
            var activity = await backend.GetActivityAsync(Month, wallets, token);
            if (version != _loadVersion) return;
            ApplyCustomization(profile);
            Wallets = wallets;
            WalletOptions = walletOptions;
            Activity = activity;
            RememberMonth(Month, wallets, activity);
            HasLoaded = true;
            LastRefreshed = clock.GetUtcNow();
            if (SelectedCurrency is null || !Currencies.Contains(SelectedCurrency))
                SelectedCurrency = Currencies.Contains(Preferences.MainCurrency) ? Preferences.MainCurrency : Currencies.FirstOrDefault();
        }
        catch (Exception ex) when (version == _loadVersion)
        {
            LoadError = Fail(ex);
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
                Notify();
            }
        }
    }

    /// <summary>Reloads everything, including cached past months.</summary>
    public Task RefreshAllAsync()
    {
        ClearHistory();
        return RefreshAsync();
    }

    public Task CreateWalletAsync(Guid walletTypeId)
        => ExecuteAsync((backend, ct) => backend.CreateWalletAsync(walletTypeId, ct));

    /// <summary>Records an income or expense, now or on an earlier effective date. On success the month shows where it landed.</summary>
    /// <summary>Records an entry; returns its ID so photos can be attached right after (empty if unknown).</summary>
    public async Task<Guid> RecordAsync(EntryCommand command)
    {
        var wallet = FindWallet(command.WalletId) ?? throw new SpendingException("Choose a wallet.");
        var id = Guid.Empty;
        await ExecuteAsync(async (backend, ct) => id = await backend.RecordAsync(command, wallet, ct), command.EffectiveAt);
        return id;
    }

    // ── Receipt photos ────────────────────────────────────────────────────────────────────────
    // Photos are metadata on an entry: attaching or removing one never changes amounts or balances. View URLs are
    // short-lived (live) and cached here until shortly before they expire.

    private readonly Dictionary<Guid, SpendingPhotoUrl> _photoUrls = [];

    /// <summary>The photo viewer, when open: which entry and which of its photos. Rendered at the app root.</summary>
    public (Guid EntryId, int Index)? PhotoViewer { get; private set; }

    /// <summary>Raised when the viewer closes, so the thumbnail that opened it can take focus back.</summary>
    public event Action<Guid, int>? PhotoViewerClosed;

    public void OpenPhotoViewer(Guid entryId, int index)
    {
        PhotoViewer = (entryId, index);
        Notify();
    }

    public void StepPhotoViewer(int step)
    {
        if (PhotoViewer is not { } v || FindEntry(v.EntryId) is not { Photos.Count: > 0 } entry) return;
        PhotoViewer = (v.EntryId, (v.Index + step + entry.Photos.Count) % entry.Photos.Count);
        Notify();
    }

    public void ClosePhotoViewer()
    {
        if (PhotoViewer is not { } v) return;
        PhotoViewer = null;
        Notify();
        PhotoViewerClosed?.Invoke(v.EntryId, v.Index);
    }

    /// <summary>
    /// A sheet, dialog or the photo viewer is open. The tab views and tab bar are then inert, so Tab and taps can't
    /// reach money actions behind the overlay (focus stays in the overlay and the browser chrome).
    /// </summary>
    public bool IsOverlayOpen => EntryDialogKind is not null || TransferDialogOpen || CreateWalletDialogOpen || PendingConfirm is not null || PhotoViewer is not null;

    /// <summary>Drops a cached view URL (e.g. the image failed to load), so the next request asks again.</summary>
    public void ForgetPhotoUrl(Guid photoId) => _photoUrls.Remove(photoId);

    /// <summary>Attaches a photo. With <paramref name="refresh"/> off, the caller refreshes after a batch.</summary>
    public async Task<SpendingPhoto> AttachPhotoAsync(Guid entryId, byte[] bytes, string contentType, bool refresh = true)
    {
        var backend = _backend ?? throw new SpendingException("Sign in or open the demo to continue.");
        SpendingPhoto photo;
        try { photo = await backend.AttachPhotoAsync(entryId, bytes, contentType, _lifetime.Token); }
        catch (Exception ex) { throw new SpendingException(Fail(ex)); }
        if (refresh) await RefreshPhotosOfAsync(entryId);
        return photo;
    }

    public async Task RemovePhotoAsync(Guid entryId, Guid photoId)
    {
        var backend = _backend ?? throw new SpendingException("Sign in or open the demo to continue.");
        try { await backend.RemovePhotoAsync(entryId, photoId, _lifetime.Token); }
        catch (Exception ex) { throw new SpendingException(Fail(ex)); }
        _photoUrls.Remove(photoId);
        if (PhotoViewer is { } v && v.EntryId == entryId) PhotoViewer = null;
        await RefreshPhotosOfAsync(entryId);
    }

    public async Task<string> PhotoUrlAsync(Guid entryId, Guid photoId)
    {
        if (_photoUrls.TryGetValue(photoId, out var cached) && cached.ExpiresAt > clock.GetUtcNow().UtcDateTime.AddMinutes(1))
            return cached.Url;
        var backend = _backend ?? throw new SpendingException("Sign in or open the demo to continue.");
        try
        {
            var url = await backend.GetPhotoUrlAsync(entryId, photoId, _lifetime.Token);
            _photoUrls[photoId] = url;
            return url.Url;
        }
        catch (Exception ex) { throw new SpendingException(Describe(ex)); }
    }

    /// <summary>Reloads the month the entry belongs to, so its photo list (and the entry page) are current.</summary>
    public async Task RefreshPhotosOfAsync(Guid entryId)
    {
        if (FindEntry(entryId) is { } entry) Month = FirstOfMonth(entry.Date.UtcDateTime);
        await RefreshAllAsync();
    }

    public Task TransferAsync(TransferCommand command)
    {
        var source = FindWallet(command.SourceWalletId) ?? throw new SpendingException("Choose the wallet to move money from.");
        var target = FindWallet(command.TargetWalletId) ?? throw new SpendingException("Choose the wallet to move money to.");
        return ExecuteAsync((backend, ct) => backend.TransferAsync(command, source, target, ct));
    }

    /// <summary>
    /// Runs a write. A failure is rethrown as a readable <see cref="SpendingException"/> so the dialog can keep
    /// its idempotency key for a retry. On success the month jumps to the current one, where the new entry lands.
    /// A refresh failure after a successful write is reported on the page, not as a failed write.
    /// </summary>
    private async Task ExecuteAsync(Func<ISpendingBackend, CancellationToken, Task> write, DateTime? month = null)
    {
        var backend = _backend ?? throw new SpendingException("Sign in or open the demo to continue.");
        try
        {
            await write(backend, _lifetime.Token);
        }
        catch (Exception ex)
        {
            throw new SpendingException(Fail(ex));
        }
        Month = month is { } m ? FirstOfMonth(m) : CurrentMonth;
        ClearHistory(); // entries can land in past months (effective dates), so every cached month may have changed
        await RefreshAsync();
    }

    private string Fail(Exception ex)
    {
        var message = Describe(ex);
        if (Mode == SpendingMode.Live && api.Session is null)
        {
            EndMode("Your session has ended. Sign in again to continue.");
            Notify();
        }
        return message;
    }

    /// <summary>Maps any failure to a message that is safe to show: never a stack trace or raw server text.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        SpendingException spending => spending.Message,
        HttpRequestException => "We couldn't reach the Spending service. Check your connection and try again.",
        OperationCanceledException => "The request took too long. Check your connection and try again.",
        JsonException or NotSupportedException => "The service sent a response this app couldn't read. Please try again later.",
        _ => "Something went wrong. Please try again."
    };

    private void StartMode(SpendingMode mode, ISpendingBackend backend)
    {
        ResetData();
        Mode = mode;
        _backend = backend;
        View = SpendingView.Overview;
        Month = CurrentMonth;
    }

    private void EndMode(string? notice)
    {
        ResetData();
        Mode = SpendingMode.SignedOut;
        _backend = null;
        SignedOutNotice = notice;
    }

    private void ResetData()
    {
        _loadVersion++;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _lifetime = new CancellationTokenSource();
        Wallets = [];
        WalletOptions = [];
        Activity = [];
        HasLoaded = false;
        IsLoading = false;
        LoadError = null;
        LastRefreshed = null;
        SelectedCurrency = null;
        Customization = null;
        IsSaving = false;
        _amountsRevealed = false;
        _photoUrls.Clear();
        PhotoViewer = null;
        EntryDialogKind = null;
        EntryDialogWalletId = null;
        TransferDialogOpen = false;
        CreateWalletDialogOpen = false;
        _stacks.Clear();
        Transition = null;
        ClearHistory();
        _historyWallets = string.Empty;
        if (_confirm is { } pending) { _confirm = null; PendingConfirm = null; pending.TrySetResult(false); }
    }

    private void Notify() => Changed?.Invoke();

    private static DateTime FirstOfMonth(DateTime value) => new(value.Year, value.Month, 1, 0, 0, 0, DateTimeKind.Utc);
}
