using System.Diagnostics;
using System.Globalization;
using System.Security;
using Win32Exception = System.ComponentModel.Win32Exception;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;
using static Microsoft.UI.Reactor.Factories;

namespace DeskContainer.Settings;

internal sealed class SettingsApp : Component
{
    private readonly SettingsSession _session;

    public SettingsApp(SettingsSession session)
    {
        _session = session;
    }

    public override Element Render()
    {
        var window = UseWindow();
        var rootRef = this.UseElementRef<FrameworkElement>();
        var isMountedRef = UseRef(true);

        var initialSettings = _session.InitialSettings;
        var initialAppearance = initialSettings.ResolveAppearance();
        var initialSnap = initialSettings.GroupSnap;

        var (settings, setSettings) = UseState(initialSettings);
        var (page, setPage) = UseState(_session.ShowGeneral
            ? SettingsHelpers.GeneralPageIndex
            : SettingsHelpers.AppearancePageIndex);
        var (isPaneOpen, setIsPaneOpen) = UseState(true);
        var (searchQuery, setSearchQuery) = UseState(string.Empty);
        var (focusRequest, setFocusRequest) = UseState<FocusRequest?>(null);
        var (transparencyPercent, setTransparencyPercent) = UseState(
            GroupAppearanceSettings.ClampBackgroundTransparency(initialAppearance.BackgroundTransparency));
        var (snapGap, setSnapGap) = UseState(initialSnap.GapDip);
        var (snapDistance, setSnapDistance) = UseState(initialSnap.SnapDistanceDip);
        var (releaseDistance, setReleaseDistance) = UseState(initialSnap.ReleaseDistanceDip);
        var (snapExpanded, setSnapExpanded) = UseState(false);
        var (collapseExpanded, setCollapseExpanded) = UseState(false);
        var initialGroupsState = UseMemo(() => new GroupsUiState([], Strings.Get("GroupsLabel"), Loaded: false));
        var initialStartupState = UseMemo(ReadStartupState);
        var initialDiagnosticsState = UseMemo(() => ReadDiagnosticsState(isBusy: false));
        var initialStatusBanner = UseMemo(() => _session.InitialNotice is not null
            ? new StatusBannerState(true, Strings.Get("ReadFailed"), Strings.Get("DefaultNotice"), StatusSeverity.Warning)
            : new StatusBannerState(false, string.Empty, string.Empty, StatusSeverity.Informational));
        var initialActualTheme = UseMemo(() => initialAppearance.IsLight(DesktopAppearance.IsSystemLight)
            ? ElementTheme.Light
            : ElementTheme.Dark);
        var initialHighContrast = UseMemo(ReadHighContrast);

        var (groupsState, setGroupsState) = UseState(initialGroupsState);
        var (startupState, setStartupState) = UseState(initialStartupState);
        var (diagnosticsState, setDiagnosticsState) = UseState(initialDiagnosticsState);
        var (statusBanner, setStatusBanner) = UseState(initialStatusBanner);
        var (resetDialogOpen, setResetDialogOpen) = UseState(false);
        var (actualTheme, setActualTheme) = UseState(initialActualTheme);
        var (isHighContrast, setIsHighContrast) = UseState(initialHighContrast);

        var searchEntries = UseMemo(SettingsHelpers.CreateSearchEntries);

        var settingsRef = UseRef(settings);
        settingsRef.Current = settings;
        var pageRef = UseRef(page);
        pageRef.Current = page;
        var transparencyRef = UseRef(transparencyPercent);
        transparencyRef.Current = transparencyPercent;
        var transparencyDirtyRef = UseRef(false);
        var snapRef = UseRef((Gap: snapGap, SnapDistance: snapDistance, ReleaseDistance: releaseDistance));
        snapRef.Current = (snapGap, snapDistance, releaseDistance);
        var snapDirtyRef = UseRef(false);
        var groupInitialsRef = UseRef(new Dictionary<Guid, string>());
        var groupDraftsRef = UseRef(new Dictionary<Guid, string>());
        var groupsStateRef = UseRef(groupsState);
        groupsStateRef.Current = groupsState;
        var focusNonceRef = UseRef(0);
        var transparencyTimerRef = UseRef<DispatcherQueueTimer?>(null);
        var snapTimerRef = UseRef<DispatcherQueueTimer?>(null);
        var statusTimerRef = UseRef<DispatcherQueueTimer?>(null);

        void PostPreview(nuint value)
        {
            if (_session.DesktopOwner != 0)
            {
                Win32.PostMessage(
                    _session.DesktopOwner,
                    DesktopAppearance.TransparencyPreviewMessage,
                    value,
                    Environment.ProcessId);
            }
        }

        void HideStatus()
        {
            if (!isMountedRef.Current)
            {
                return;
            }

            setStatusBanner(new StatusBannerState(false, string.Empty, string.Empty, StatusSeverity.Informational));
        }

        void ShowStatus(string title, string message, StatusSeverity severity, bool autoHide = true)
        {
            statusTimerRef.Current?.Stop();
            if (!isMountedRef.Current)
            {
                return;
            }

            setStatusBanner(new StatusBannerState(true, title, message, severity));
            if (autoHide && severity != StatusSeverity.Error)
            {
                statusTimerRef.Current?.Start();
            }
        }

        void ShowHud(string message) => ShowStatus(message, string.Empty, StatusSeverity.Success);

        bool TryPersist(
            Func<AppSettings, AppSettings> updater,
            Func<AppSettings, AppSettings, Action?>? externalChange = null)
        {
            try
            {
                var updated = AppSettingsStore.Update(_session.ConfigPath, updater, externalChange);
                settingsRef.Current = updated;
                if (isMountedRef.Current)
                {
                    setSettings(updated);
                }

                PostPreview(0);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or SecurityException)
            {
                ShowStatus(Strings.Get("SaveFailed"), exception.Message, StatusSeverity.Error, autoHide: false);
                return false;
            }
        }

        int TakePendingTransparencyValue()
        {
            transparencyTimerRef.Current?.Stop();
            transparencyDirtyRef.Current = false;
            return GroupAppearanceSettings.ClampBackgroundTransparency(transparencyRef.Current);
        }

        void FlushPendingTransparency()
        {
            transparencyTimerRef.Current?.Stop();
            if (!transparencyDirtyRef.Current)
            {
                return;
            }

            int target = GroupAppearanceSettings.ClampBackgroundTransparency(transparencyRef.Current);
            transparencyDirtyRef.Current = false;
            int previous = settingsRef.Current.ResolveAppearance().BackgroundTransparency;
            if (target == previous)
            {
                PostPreview(0);
                return;
            }

            if (!TryPersist(current => SettingsHelpers.WithAppearance(current, transparency: target)))
            {
                transparencyRef.Current = previous;
                if (isMountedRef.Current)
                {
                    setTransparencyPercent(previous);
                }

                PostPreview(0);
            }
        }

        void FlushPendingSnap()
        {
            snapTimerRef.Current?.Stop();
            if (!snapDirtyRef.Current)
            {
                return;
            }

            snapDirtyRef.Current = false;
            var (gap, snapDistanceValue, releaseDistanceValue) = snapRef.Current;
            int clampedGap = SettingsHelpers.ClampToInt(gap, 0, 10_000);
            int clampedSnap = SettingsHelpers.ClampToInt(snapDistanceValue, 0, 10_000);
            int clampedRelease = SettingsHelpers.ClampToInt(releaseDistanceValue, clampedSnap, 10_000);

            var previous = settingsRef.Current.GroupSnap;
            if (clampedGap == previous.GapDip &&
                clampedSnap == previous.SnapDistanceDip &&
                clampedRelease == previous.ReleaseDistanceDip)
            {
                return;
            }

            if (!TryPersist(current => SettingsHelpers.WithGroupSnap(
                current,
                gap: clampedGap,
                snapDistance: clampedSnap,
                releaseDistance: clampedRelease)))
            {
                snapRef.Current = (previous.GapDip, previous.SnapDistanceDip, previous.ReleaseDistanceDip);
                if (isMountedRef.Current)
                {
                    setSnapGap(previous.GapDip);
                    setSnapDistance(previous.SnapDistanceDip);
                    setReleaseDistance(previous.ReleaseDistanceDip);
                }
            }
        }

        bool CommitGroupEditor(Guid groupId, string? rawTitle, bool showSavedFeedback)
        {
            string? trimmed = rawTitle?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return false;
            }

            if (!groupInitialsRef.Current.TryGetValue(groupId, out string? initialTitle))
            {
                return false;
            }

            if (trimmed == initialTitle)
            {
                groupDraftsRef.Current[groupId] = trimmed;
                return true;
            }

            if (TryPersist(current => current.WithGroupTitle(groupId, trimmed)))
            {
                groupInitialsRef.Current[groupId] = trimmed;
                groupDraftsRef.Current[groupId] = trimmed;
                if (isMountedRef.Current)
                {
                    var current = groupsStateRef.Current;
                    var updatedItems = current.Items
                        .Select(item => item.Id == groupId ? item with { Title = trimmed } : item)
                        .ToArray();
                    var nextGroupsState = current with { Items = updatedItems };
                    groupsStateRef.Current = nextGroupsState;
                    setGroupsState(nextGroupsState);
                }

                if (showSavedFeedback)
                {
                    ShowHud(Strings.Format("Renamed", trimmed));
                }

                return true;
            }

            groupDraftsRef.Current[groupId] = initialTitle;
            return false;
        }

        void CommitPendingGroupEdits()
        {
            foreach (var (id, initialTitle) in groupInitialsRef.Current.ToArray())
            {
                if (groupDraftsRef.Current.TryGetValue(id, out string? draft) && draft != initialTitle)
                {
                    _ = CommitGroupEditor(id, draft, showSavedFeedback: false);
                }
            }
        }

        void FlushAll()
        {
            statusTimerRef.Current?.Stop();
            FlushPendingTransparency();
            FlushPendingSnap();
            CommitPendingGroupEdits();
            PostPreview(0);
        }

        void LoadGroups(AppSettings currentSettings)
        {
            try
            {
                var groups = AppSettingsStore.ReadGroups(_session.LayoutPath);
                var items = new List<GroupRowItem>(groups.Count);
                var initials = new Dictionary<Guid, string>(groups.Count);
                var drafts = new Dictionary<Guid, string>(groups.Count);

                foreach (var group in groups)
                {
                    currentSettings.Groups.TryGetValue(group.Id, out var preferences);
                    string title = preferences?.Title ?? group.Title;
                    items.Add(new GroupRowItem(group.Id, title, group.Members.Count));
                    initials[group.Id] = title;
                    drafts[group.Id] = title;
                }

                groupInitialsRef.Current = initials;
                groupDraftsRef.Current = drafts;

                string headerText = items.Count > 0
                    ? Strings.Format("GroupCount", items.Count)
                    : Strings.Get("GroupsLabel");
                if (isMountedRef.Current)
                {
                    var nextGroupsState = new GroupsUiState(items, headerText, Loaded: true);
                    groupsStateRef.Current = nextGroupsState;
                    setGroupsState(nextGroupsState);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                ShowStatus(Strings.Get("GroupsFailed"), error.Message, StatusSeverity.Warning, autoHide: false);
            }
        }

        void RefreshStartupRegistration()
        {
            if (isMountedRef.Current)
            {
                setStartupState(ReadStartupState());
            }
        }

        void Navigate(int targetPage)
        {
            if (pageRef.Current == targetPage)
            {
                return;
            }

            CommitPendingGroupEdits();
            FlushPendingTransparency();
            FlushPendingSnap();
            pageRef.Current = targetPage;
            setPage(targetPage);

            if (targetPage == SettingsHelpers.GroupsPageIndex)
            {
                LoadGroups(settingsRef.Current);
            }
            else if (targetPage == SettingsHelpers.GeneralPageIndex)
            {
                RefreshStartupRegistration();
            }
        }

        void RestartSettings()
        {
            FlushAll();
            Environment.ExitCode = DesktopAppearance.RestartSettingsExitCode;
            var dispatcher = ReactorApp.UIDispatcher ?? DispatcherQueue.GetForCurrentThread();
            dispatcher.TryEnqueue(() => ReactorApp.Exit(DesktopAppearance.RestartSettingsExitCode));
        }

        void SyncDisplayedState(AppSettings updated)
        {
            var appearance = updated.ResolveAppearance();
            int nextTransparency = GroupAppearanceSettings.ClampBackgroundTransparency(appearance.BackgroundTransparency);
            transparencyTimerRef.Current?.Stop();
            transparencyDirtyRef.Current = false;
            transparencyRef.Current = nextTransparency;
            setTransparencyPercent(nextTransparency);

            var snap = updated.GroupSnap;
            snapTimerRef.Current?.Stop();
            snapDirtyRef.Current = false;
            snapRef.Current = (snap.GapDip, snap.SnapDistanceDip, snap.ReleaseDistanceDip);
            setSnapGap(snap.GapDip);
            setSnapDistance(snap.SnapDistanceDip);
            setReleaseDistance(snap.ReleaseDistanceDip);
            if (!snap.Enabled)
            {
                setSnapExpanded(false);
            }
        }

        UseEffect(() =>
        {
            var dispatcher = ReactorApp.UIDispatcher ?? DispatcherQueue.GetForCurrentThread();
            transparencyTimerRef.Current = CreateTimer(dispatcher, 220, FlushPendingTransparency);
            snapTimerRef.Current = CreateTimer(dispatcher, 220, FlushPendingSnap);
            statusTimerRef.Current = CreateTimer(dispatcher, 3500, HideStatus);
            _session.FlushBeforeClose = FlushAll;

            if (pageRef.Current == SettingsHelpers.GroupsPageIndex)
            {
                LoadGroups(settingsRef.Current);
            }
            else if (pageRef.Current == SettingsHelpers.GeneralPageIndex)
            {
                RefreshStartupRegistration();
            }

            return () =>
            {
                isMountedRef.Current = false;
                _session.FlushBeforeClose = null;
                transparencyTimerRef.Current?.Stop();
                snapTimerRef.Current?.Stop();
                statusTimerRef.Current?.Stop();
                FlushPendingTransparency();
                FlushPendingSnap();
                CommitPendingGroupEdits();
                PostPreview(0);
            };
        });

        var currentTheme = settings.ResolveAppearance().Theme;
        UseEffect(() =>
        {
            if (window is not null)
            {
                var desired = SettingsHelpers.ToTitleBarTheme(currentTheme);
                if (window.Spec.TitleBarTheme != desired)
                {
                    window.Update(window.Spec with { TitleBarTheme = desired });
                }
            }
        }, currentTheme);

        UseEffect(() =>
        {
            var element = rootRef.Current;
            if (element is null)
            {
                return static () => { };
            }

            void SyncTheme()
            {
                if (!isMountedRef.Current)
                {
                    return;
                }

                setActualTheme(element.ActualTheme);
                setIsHighContrast(ReadHighContrast());
            }

            void OnActualThemeChanged(FrameworkElement sender, object args) => SyncTheme();

            element.ActualThemeChanged += OnActualThemeChanged;
            SyncTheme();

            return () =>
            {
                element.ActualThemeChanged -= OnActualThemeChanged;
            };
        });

        void SubmitSearch(string query)
        {
            var entry = searchEntries.FirstOrDefault(item => item.Title == query)
                ?? SettingsHelpers.Search(searchEntries, query).FirstOrDefault();
            if (entry is null)
            {
                return;
            }

            Navigate(entry.PageIndex);
            if (entry.Id == SettingId.Distances && settingsRef.Current.GroupSnap.Enabled)
            {
                setSnapExpanded(true);
            }
            else if (entry.Id == SettingId.Collapse)
            {
                setCollapseExpanded(true);
            }

            int nextNonce = ++focusNonceRef.Current;
            setFocusRequest(new FocusRequest(entry.Id, nextNonce));
        }

        async void ToggleCrashDiagnosticsAsync(bool enabled)
        {
            if (diagnosticsState.IsBusy)
            {
                return;
            }

            setDiagnosticsState(ReadDiagnosticsState(isBusy: true));
            try
            {
                if (enabled)
                {
                    Directory.CreateDirectory(CrashDiagnostics.Folder);
                }

                using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = enabled ? "--enable-local-dumps" : "--disable-local-dumps",
                }) ?? throw new InvalidOperationException(Strings.Get("DumpLaunchFailed"));

                await helper.WaitForExitAsync();
                if (helper.ExitCode != 0 || LocalDumps.Enabled != enabled)
                {
                    throw new InvalidOperationException(Strings.Get("DumpUpdateFailed"));
                }

                if (enabled)
                {
                    ShowStatus(Strings.Get("DumpEnabled"), CrashDiagnostics.Folder, StatusSeverity.Success);
                }
                else
                {
                    ShowHud(Strings.Get("DumpDisabled"));
                }
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                ShowHud(Strings.Get("Cancelled"));
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                ShowStatus(Strings.Get("DumpFailed"), error.Message, StatusSeverity.Error, autoHide: false);
            }
            finally
            {
                if (isMountedRef.Current)
                {
                    setDiagnosticsState(ReadDiagnosticsState(isBusy: false));
                }
            }
        }

        void ExecuteReset()
        {
            FlushPendingTransparency();
            FlushPendingSnap();
            bool resetLanguage = settingsRef.Current.SettingsLanguage is not null;
            if (TryPersist(
                    current => new AppSettings { Groups = new Dictionary<Guid, GroupPreferences>(current.Groups) },
                    (current, updated) => current.LaunchAtSignIn != updated.LaunchAtSignIn
                        ? SignInStartup.Apply(_session.StartupExecutable, updated.LaunchAtSignIn)
                        : null))
            {
                SyncDisplayedState(settingsRef.Current);
                RefreshStartupRegistration();
                ShowHud(Strings.Get("Restored"));
                if (resetLanguage)
                {
                    RestartSettings();
                }
            }
        }

        string[] suggestions = string.IsNullOrWhiteSpace(searchQuery)
            ? []
            : SettingsHelpers.Search(searchEntries, searchQuery).Select(entry => entry.Title).ToArray();

        var searchBox = AutoSuggestBox(
            text: searchQuery,
            onTextChanged: setSearchQuery,
            onQuerySubmitted: SubmitSearch)
            .AutomationName(Strings.Get("Search/PlaceholderText")) with
        {
            PlaceholderText = Strings.Get("Search/PlaceholderText"),
            QueryIcon = SymbolIcon("Find"),
            Suggestions = suggestions,
        };

        NavigationViewItemData[] navItems =
        [
            NavItem(Strings.Get("AppearanceNav/Content"), tag: "0") with { IconElement = FontIcon("\uE790") },
            NavItem(Strings.Get("LayoutNav/Content"), tag: "1") with { IconElement = FontIcon("\uE8FD") },
            NavItem(Strings.Get("GroupsNav/Content"), tag: "2") with { IconElement = FontIcon("\uE8B7") },
            NavItem(Strings.Get("GeneralNav/Content"), tag: "3") with { IconElement = FontIcon("\uE713") },
        ];

        Element pageContent = page switch
        {
            SettingsHelpers.AppearancePageIndex => Component<AppearancePage, AppearancePageProps>(
                new AppearancePageProps(
                    Settings: settings,
                    TransparencyPercent: transparencyPercent,
                    ActualTheme: actualTheme,
                    IsHighContrast: isHighContrast,
                    FocusRequest: focusRequest,
                    OnTransparencyChanging: value =>
                    {
                        int clamped = GroupAppearanceSettings.ClampBackgroundTransparency(value);
                        transparencyRef.Current = clamped;
                        setTransparencyPercent(clamped);
                        transparencyDirtyRef.Current = true;
                        PostPreview((nuint)clamped + 1);
                        transparencyTimerRef.Current?.Stop();
                        transparencyTimerRef.Current?.Start();
                    },
                    OnTransparencyCommit: FlushPendingTransparency,
                    OnThemeChanged: nextTheme =>
                    {
                        int transparency = TakePendingTransparencyValue();
                        if (nextTheme != settingsRef.Current.ResolveAppearance().Theme)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithAppearance(
                                current,
                                theme: nextTheme,
                                transparency: transparency));
                        }
                    },
                    OnIconStyleChanged: nextStyle =>
                    {
                        int transparency = TakePendingTransparencyValue();
                        if (nextStyle != settingsRef.Current.ResolveAppearance().IconStyle)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithAppearance(
                                current,
                                iconStyle: nextStyle,
                                transparency: transparency));
                        }
                    },
                    OnCornerStyleChanged: nextCorner =>
                    {
                        int transparency = TakePendingTransparencyValue();
                        if (nextCorner != settingsRef.Current.ResolveAppearance().CornerStyle)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithAppearance(
                                current,
                                cornerStyle: nextCorner,
                                transparency: transparency));
                        }
                    })),

            SettingsHelpers.LayoutPageIndex => Component<LayoutPage, LayoutPageProps>(
                new LayoutPageProps(
                    Settings: settings,
                    SnapGap: snapGap,
                    SnapDistance: snapDistance,
                    ReleaseDistance: releaseDistance,
                    SnapExpanded: snapExpanded,
                    CollapseExpanded: collapseExpanded,
                    FocusRequest: focusRequest,
                    OnSnapExpandedChanged: setSnapExpanded,
                    OnCollapseExpandedChanged: setCollapseExpanded,
                    OnSnapEnabledChanged: enabled =>
                    {
                        if (!enabled)
                        {
                            setSnapExpanded(false);
                        }

                        if (enabled != settingsRef.Current.GroupSnap.Enabled)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithGroupSnap(current, enabled: enabled));
                        }
                    },
                    OnScreenEdgeChanged: enabled =>
                    {
                        if (enabled != settingsRef.Current.GroupSnap.ScreenEdgeEnabled)
                            _ = TryPersist(current => SettingsHelpers.WithGroupSnap(current, screenEdgeEnabled: enabled));
                    },
                    OnKeepScreenGapChanged: keep =>
                    {
                        if (keep != settingsRef.Current.GroupSnap.KeepScreenGap)
                            _ = TryPersist(current => SettingsHelpers.WithGroupSnap(current, keepScreenGap: keep));
                    },
                    OnGlowEnabledChanged: enabled =>
                    {
                        if (enabled != settingsRef.Current.GroupSnap.GlowEnabled)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithGroupSnap(current, glowEnabled: enabled));
                        }
                    },
                    OnSnapNumbersChanging: (gap, snapDist, releaseDist) =>
                    {
                        int clampedGap = SettingsHelpers.ClampToInt(gap, 0, 10_000);
                        int clampedSnap = SettingsHelpers.ClampToInt(snapDist, 0, 10_000);
                        int clampedRelease = SettingsHelpers.ClampToInt(releaseDist, clampedSnap, 10_000);
                        snapRef.Current = (clampedGap, clampedSnap, clampedRelease);
                        setSnapGap(clampedGap);
                        setSnapDistance(clampedSnap);
                        setReleaseDistance(clampedRelease);
                        snapDirtyRef.Current = true;
                        snapTimerRef.Current?.Stop();
                        snapTimerRef.Current?.Start();
                    },
                    OnSnapNumbersCommit: FlushPendingSnap,
                    OnCollapseEnabledChanged: enabled =>
                    {
                        if (enabled != settingsRef.Current.EnableCollapse)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithCollapse(
                                current,
                                enabled,
                                current.CollapseAnimationSpeed));
                        }
                    },
                    OnCollapseSpeedChanged: speed =>
                    {
                        if (speed != settingsRef.Current.CollapseAnimationSpeed)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithCollapse(
                                current,
                                current.EnableCollapse,
                                speed));
                        }
                    },
                    OnNewGroupSizeChanged: (width, height) =>
                    {
                        int clampedWidth = SettingsHelpers.ClampToInt(width, 140, 10_000);
                        int clampedHeight = SettingsHelpers.ClampToInt(height, 100, 10_000);
                        var previous = settingsRef.Current.NewGroup;
                        if (clampedWidth != previous.WidthDip || clampedHeight != previous.HeightDip)
                        {
                            _ = TryPersist(current => SettingsHelpers.WithNewGroup(
                                current,
                                width: clampedWidth,
                                height: clampedHeight));
                        }
                    })),

            SettingsHelpers.GroupsPageIndex => Component<GroupsPage, GroupsPageProps>(
                new GroupsPageProps(
                    GroupsState: groupsState,
                    FocusRequest: focusRequest,
                    OnRefresh: () =>
                    {
                        CommitPendingGroupEdits();
                        LoadGroups(settingsRef.Current);
                        ShowHud(Strings.Get("Synced"));
                    },
                    OnDraftChanged: (id, text) => groupDraftsRef.Current[id] = text,
                    OnCommit: CommitGroupEditor)),

            _ => Component<GeneralPage, GeneralPageProps>(
                new GeneralPageProps(
                    Settings: settings,
                    ConfigPath: _session.ConfigPath,
                    Startup: startupState,
                    Diagnostics: diagnosticsState,
                    FocusRequest: focusRequest,
                    OnLanguageChanged: index =>
                    {
                        if (index < 0 || index == SettingsLanguages.IndexOf(settingsRef.Current.SettingsLanguage))
                        {
                            return;
                        }

                        if (TryPersist(current => SettingsHelpers.WithLanguage(current, SettingsLanguages.At(index))))
                        {
                            RestartSettings();
                        }
                    },
                    OnLaunchAtSignInChanged: enabled =>
                    {
                        if (enabled == settingsRef.Current.LaunchAtSignIn)
                        {
                            return;
                        }

                        bool saved = false;
                        try
                        {
                            saved = TryPersist(
                                current => SettingsHelpers.WithLaunchAtSignIn(current, enabled),
                                (_, updated) => SignInStartup.Apply(_session.StartupExecutable, updated.LaunchAtSignIn));
                        }
                        finally
                        {
                            RefreshStartupRegistration();
                        }

                        if (saved)
                        {
                            ShowHud(enabled ? Strings.Get("StartupEnabled") : Strings.Get("StartupDisabled"));
                        }
                    },
                    OnRepairStartup: () =>
                    {
                        if (TryPersist(
                                current => SettingsHelpers.WithLaunchAtSignIn(current, true),
                                (_, _) => SignInStartup.Apply(_session.StartupExecutable, true)))
                        {
                            ShowHud(Strings.Get("StartupUpdated"));
                        }

                        RefreshStartupRegistration();
                    },
                    OnCrashDiagnosticsChanged: ToggleCrashDiagnosticsAsync,
                    OnOpenConfigFolder: () =>
                    {
                        try
                        {
                            if (File.Exists(_session.ConfigPath))
                            {
                                Process.Start(new ProcessStartInfo("explorer.exe")
                                {
                                    Arguments = $"/select,\"{_session.ConfigPath}\"",
                                })?.Dispose();
                            }
                            else
                            {
                                string directory = Path.GetDirectoryName(_session.ConfigPath) ?? AppContext.BaseDirectory;
                                Process.Start(new ProcessStartInfo("explorer.exe")
                                {
                                    Arguments = $"\"{directory}\"",
                                })?.Dispose();
                            }

                            ShowHud(Strings.Get("Located"));
                        }
                        catch (Exception exception) when (exception is Win32Exception or IOException)
                        {
                            ShowStatus(Strings.Get("OpenFailed"), exception.Message, StatusSeverity.Error, autoHide: false);
                        }
                    },
                    OnResetRequested: () => setResetDialogOpen(true))),
        };

        var statusElement = InfoBar(statusBanner.Title, statusBanner.Message)
            .Severity(SettingsHelpers.ToInfoBarSeverity(statusBanner.Severity))
            .Closed(HideStatus)
            .Margin(24, 8, 24, 0) with
        {
            IsOpen = statusBanner.IsOpen,
        };

        var scrollContent = ScrollView(
            Border(pageContent)
                .MaxWidth(920)
                .HAlign(HorizontalAlignment.Stretch)
                .Padding(24, 24, 24, 32))
            .HorizontalScrollMode(ScrollingScrollMode.Disabled)
            .Set(sv => sv.HorizontalContentAlignment = HorizontalAlignment.Stretch)
            .WithKey($"settings-page-{page}");

        var navContent = Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Auto, GridSize.Star()],
            statusElement.Grid(row: 0),
            scrollContent.Grid(row: 1));

        var navigation = (NavigationView(navItems, content: navContent) with
        {
            SelectedTag = page.ToString(CultureInfo.InvariantCulture),
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            OpenPaneLength = 220,
            CompactModeThresholdWidth = 700,
            ExpandedModeThresholdWidth = 840,
            IsPaneOpen = isPaneOpen,
            OnPaneOpenChanged = setIsPaneOpen,
            AutoSuggestBox = searchBox,
            OnItemInvoked = tag =>
            {
                if (tag is not null && int.TryParse(tag, CultureInfo.InvariantCulture, out int targetPage))
                {
                    Navigate(targetPage);
                }
            },
        });

        var resetDialog = ContentDialog(
            Strings.Get("ConfirmReset"),
            TextBlock(Strings.Get("ResetDetails")).TextWrapping(TextWrapping.Wrap),
            primaryButtonText: Strings.Get("Reset/Text")) with
        {
            IsOpen = resetDialogOpen,
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            OnClosed = result =>
            {
                setResetDialogOpen(false);
                if (result == ContentDialogResult.Primary)
                {
                    ExecuteReset();
                }
            },
        };

        var root = Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Star()],
            navigation,
            resetDialog)
            .Ref(rootRef)
            .RequestedTheme(SettingsHelpers.ToElementTheme(currentTheme))
            .Backdrop(BackdropKind.Mica);

        return root;
    }

    private StartupUiState ReadStartupState()
    {
        try
        {
            var registration = SignInStartup.Read(_session.StartupExecutable);
            return registration switch
            {
                StartupRegistration.CurrentExecutable => new StartupUiState(
                    Strings.Get("StartupRegistered"),
                    new StartupBannerState(false, string.Empty, string.Empty, StatusSeverity.Informational, null)),
                StartupRegistration.Missing => new StartupUiState(
                    Strings.Get("StartupDescription"),
                    new StartupBannerState(false, string.Empty, string.Empty, StatusSeverity.Informational, null)),
                StartupRegistration.LegacyRegistration => new StartupUiState(
                    Strings.Get("StartupDescription"),
                    new StartupBannerState(
                        true,
                        Strings.Get("LegacyStartup"),
                        Strings.Get("LegacyDescription"),
                        StatusSeverity.Informational,
                        Strings.Get("Migrate"))),
                StartupRegistration.OtherExecutable => new StartupUiState(
                    Strings.Get("StartupDescription"),
                    new StartupBannerState(
                        true,
                        Strings.Get("OtherStartup"),
                        Strings.Get("OtherDescription"),
                        StatusSeverity.Warning,
                        Strings.Get("UseFolder"))),
                StartupRegistration.NeedsRepair => new StartupUiState(
                    Strings.Get("StartupDescription"),
                    new StartupBannerState(
                        true,
                        Strings.Get("RepairTitle"),
                        Strings.Get("RepairDescription"),
                        StatusSeverity.Warning,
                        Strings.Get("Repair"))),
                _ => new StartupUiState(
                    Strings.Get("StartupDescription"),
                    new StartupBannerState(false, string.Empty, string.Empty, StatusSeverity.Informational, null)),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new StartupUiState(
                Strings.Get("StartupDescription"),
                new StartupBannerState(true, Strings.Get("QueryFailed"), exception.Message, StatusSeverity.Error, null));
        }
    }

    private static DiagnosticsUiState ReadDiagnosticsState(bool isBusy)
    {
        bool? enabled = LocalDumps.Enabled;
        return new DiagnosticsUiState(
            enabled,
            isBusy,
            enabled.HasValue ? Strings.Get("DumpDescription") : Strings.Get("DumpUnavailable"));
    }

    private static bool ReadHighContrast()
    {
        try
        {
            return new AccessibilitySettings().HighContrast;
        }
        catch
        {
            return false;
        }
    }

    private static DispatcherQueueTimer CreateTimer(DispatcherQueue dispatcher, int milliseconds, Action callback)
    {
        var timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => callback();
        return timer;
    }
}
