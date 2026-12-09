using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MonitorSwitcher;

internal partial class ProfileWindow : Window
{
    private readonly Action<Guid?, string, string[], string, bool, bool> saveProfile;
    private readonly Action<Guid> deleteProfile;
    private readonly Action refresh;
    private readonly Action restore;
    private readonly List<Window> overlays = [];
    private readonly DispatcherTimer overlayTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private IReadOnlyList<MonitorInfo> monitors = [];
    private IReadOnlyList<MonitorInfo> active = [];
    private MonitorChoice[] choices = [];
    private Guid? quickId;
    private bool updating = true;
    private bool canEditMonitors;
    private bool profileStorageReady;

    internal ProfileWindow(Action<Guid?, string, string[], string, bool, bool> saveProfile,
        Action<Guid> deleteProfile, Action refresh, Action restore)
    {
        this.saveProfile = saveProfile;
        this.deleteProfile = deleteProfile;
        this.refresh = refresh;
        this.restore = restore;
        InitializeComponent();
        updating = false;
        overlayTimer.Tick += (_, _) => ClearOverlays();
        Closed += (_, _) => ClearOverlays();
        SourceInitialized += (_, _) =>
        {
            const int immersiveDarkMode = 20;
            const int captionColorAttribute = 35;
            int dark = 1;
            int captionColor = 0x00251815; // COLORREF uses BGR byte order.
            IntPtr handle = new WindowInteropHelper(this).Handle;
            DwmSetWindowAttribute(handle, immersiveDarkMode, ref dark, sizeof(int));
            DwmSetWindowAttribute(handle, captionColorAttribute, ref captionColor, sizeof(int));
        };
        UpdateActions();
    }

    internal void ShowProfiles(ProfileSettings settings, Guid? preferredId)
    {
        updating = true;
        quickId = settings.QuickProfileId;
        var rows = settings.Profiles.Select(profile => new ProfileRow(profile)).ToArray();
        ProfilesList.ItemsSource = rows;
        ProfilesList.SelectedItem = rows.FirstOrDefault(row => row.Profile.Id == preferredId) ?? rows.FirstOrDefault();
        QuickProfileLabel.Text = rows.FirstOrDefault(row => row.Profile.Id == quickId)?.Name ?? "Open profile manager";
        QuickProfileLabel.ToolTip = QuickProfileLabel.Text;
        updating = false;
        LoadEditor();
    }

    internal void ShowMonitors(IReadOnlyList<MonitorInfo> available, IReadOnlyList<MonitorInfo> activeMonitors,
        string layoutName, bool canRestore)
    {
        ClearOverlays();
        bool initialList = monitors.Count == 0;
        string[] selectedIds = initialList ? SelectedProfile?.MonitorIds ?? activeMonitors.Select(m => m.Id).ToArray()
            : SelectedIds();
        string? primaryId = initialList ? SelectedProfile?.PrimaryMonitorId : PrimaryChoice?.Id;
        monitors = available;
        canEditMonitors = true;

        var numbers = monitors.ToDictionary(monitor => monitor.Id, monitor => monitor.Number,
            StringComparer.OrdinalIgnoreCase);
        active = activeMonitors.Where(monitor => numbers.ContainsKey(monitor.Id))
            .Select(monitor => monitor with { Number = numbers[monitor.Id] }).ToArray();
        IdentifyButton.IsEnabled = active.Any(monitor => monitor.Bounds.HasValue);
        ActiveLayoutLabel.Text = $"Active layout · {layoutName}";
        ActiveLayoutLabel.ToolTip = layoutName;
        RestoreButton.Visibility = canRestore ? Visibility.Visible : Visibility.Collapsed;
        UpdateMonitorRows(selectedIds, primaryId);
        ShowProfileStatus();
    }

    internal void ShowReadError(string message)
    {
        ClearOverlays();
        canEditMonitors = false;
        IdentifyButton.IsEnabled = false;
        UpdateActions();
        SetStatus(message, error: true);
    }

    internal void SetProfileStorageReady(bool ready)
    {
        profileStorageReady = ready;
        UpdateActions();
    }

    internal void SetStatus(string message, bool error = false)
    {
        StatusLabel.Foreground = new SolidColorBrush(error ? Color.FromRgb(255, 172, 184) : Color.FromRgb(121, 219, 192));
        StatusLabel.Text = message;
        StatusLabel.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        updating = true;
        ProfilesList.SelectedItem = null;
        updating = false;
        LoadEditor();
        ProfileName.Focus();
    }

    private void Profile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updating)
            LoadEditor();
    }

    private void ProfileName_TextChanged(object sender, TextChangedEventArgs e) => UpdateActions();
    private void Primary_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateActions();
    private void Refresh_Click(object sender, RoutedEventArgs e) => refresh();
    private void Restore_Click(object sender, RoutedEventArgs e) => restore();
    private void Identify_Click(object sender, RoutedEventArgs e) => IdentifyDisplays();
    private void Save_Click(object sender, RoutedEventArgs e) => Save(apply: false);
    private void Apply_Click(object sender, RoutedEventArgs e) => Save(apply: true);

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } profile)
            deleteProfile(profile.Id);
    }

    private void Save(bool apply)
    {
        if (PrimaryChoice is not { } primary || !(apply ? ApplyButton : SaveButton).IsEnabled)
            return;

        ClearOverlays();
        saveProfile(SelectedProfile?.Id, ProfileName.Text, SelectedIds(), primary.Id, QuickSwitch.IsChecked == true, apply);
    }

    private void LoadEditor()
    {
        MonitorProfile? profile = SelectedProfile;
        ProfileName.Text = profile?.Name ?? "";
        QuickSwitch.IsChecked = profile is not null ? profile.Id == quickId : quickId is null;
        UpdateMonitorRows(profile?.MonitorIds ?? active.Select(monitor => monitor.Id).ToArray(), profile?.PrimaryMonitorId);
        ShowProfileStatus();
    }

    private void ShowProfileStatus()
    {
        if (!profileStorageReady)
        {
            SetStatus("Could not load saved profiles. Click Refresh to retry. The saved profiles are protected from changes.",
                error: true);
            return;
        }

        if (!canEditMonitors)
            return;

        bool missing = choices.Any(choice => choice.IsSelected && !choice.IsAvailable);
        SetStatus(missing ? "Unavailable monitors stay in the profile until you uncheck them. Reconnect them to apply this selection."
            : "", error: missing);
    }

    private void UpdateMonitorRows(string[] selectedIds, string? primaryId)
    {
        var ids = new HashSet<string>(selectedIds, StringComparer.OrdinalIgnoreCase);
        var activeById = active.ToDictionary(monitor => monitor.Id, StringComparer.OrdinalIgnoreCase);
        var availableIds = new HashSet<string>(monitors.Select(monitor => monitor.Id), StringComparer.OrdinalIgnoreCase);
        var previouslyKnownNames = choices.ToDictionary(choice => choice.Id, choice => choice.Name,
            StringComparer.OrdinalIgnoreCase);
        var missingChoices = (SelectedProfile?.MonitorIds ?? []).Concat(selectedIds)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(id => !availableIds.Contains(id))
            .Select(id => new MonitorChoice(new MonitorInfo(id,
                previouslyKnownNames.GetValueOrDefault(id) ?? "Unavailable monitor", 0, null),
                null, ids.Contains(id), available: false));

        foreach (MonitorChoice choice in choices)
            choice.PropertyChanged -= Choice_PropertyChanged;

        choices = [.. monitors.Select(monitor => new MonitorChoice(monitor,
            activeById.GetValueOrDefault(monitor.Id), ids.Contains(monitor.Id), available: true)), .. missingChoices];
        foreach (MonitorChoice choice in choices)
            choice.PropertyChanged += Choice_PropertyChanged;

        MonitorCards.ItemsSource = choices;
        UpdatePrimary(primaryId);
    }

    private void Choice_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdatePrimary(PrimaryChoice?.Id);
        ShowProfileStatus();
    }

    private void UpdatePrimary(string? preferredId)
    {
        var selected = choices.Where(choice => choice.IsSelected).ToArray();
        updating = true;
        PrimaryMonitor.ItemsSource = selected;
        PrimaryMonitor.SelectedItem = selected.FirstOrDefault(choice =>
            StringComparer.OrdinalIgnoreCase.Equals(choice.Id, preferredId))
            ?? selected.FirstOrDefault(choice => choice.IsCurrentlyPrimary)
            ?? selected.FirstOrDefault();
        SelectionCount.Text = $"{selected.Length} of {choices.Length} selected";
        updating = false;
        UpdateActions();
    }

    private void UpdateActions()
    {
        if (updating)
            return;

        NewProfileButton.IsEnabled = ProfileName.IsEnabled = QuickSwitch.IsEnabled = profileStorageReady;
        MonitorCards.IsEnabled = profileStorageReady && canEditMonitors;
        PrimaryMonitor.IsEnabled = MonitorCards.IsEnabled && PrimaryMonitor.HasItems;
        SaveButton.IsEnabled = MonitorCards.IsEnabled && PrimaryChoice is not null &&
            !string.IsNullOrWhiteSpace(ProfileName.Text);
        ApplyButton.IsEnabled = SaveButton.IsEnabled && choices.All(choice => !choice.IsSelected || choice.IsAvailable);
        DeleteButton.IsEnabled = profileStorageReady && SelectedProfile is not null;
    }

    private MonitorProfile? SelectedProfile => (ProfilesList.SelectedItem as ProfileRow)?.Profile;
    private MonitorChoice? PrimaryChoice => PrimaryMonitor.SelectedItem as MonitorChoice;
    private string[] SelectedIds() => choices.Where(choice => choice.IsSelected).Select(choice => choice.Id).ToArray();

    private void IdentifyDisplays()
    {
        ClearOverlays();
        foreach (var group in active.Where(monitor => monitor.Bounds.HasValue).GroupBy(monitor => monitor.Bounds!.Value))
        {
            var bounds = group.Key;
            var overlay = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowActivated = false,
                ShowInTaskbar = false,
                Topmost = true,
                Width = 166,
                Height = 101,
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(38, 35, 68)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(146, 134, 246)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(13),
                    Child = new TextBlock
                    {
                        Text = string.Join(" / ", group.Select(monitor => monitor.Number)),
                        Foreground = Brushes.White,
                        FontSize = 38,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                }
            };
            overlay.SourceInitialized += (_, _) => MoveOverlay(overlay, bounds.Left, bounds.Top);
            overlays.Add(overlay);
            overlay.Show();
            MoveOverlay(overlay, bounds.Left, bounds.Top);
        }

        overlayTimer.Start();
    }

    private static void MoveOverlay(Window window, int monitorLeft, int monitorTop)
    {
        const uint noSizeNoZOrderNoActivate = 0x0001 | 0x0004 | 0x0010;
        SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero,
            monitorLeft + 26, monitorTop + 26, 0, 0, noSizeNoZOrderNoActivate);
    }

    private void ClearOverlays()
    {
        overlayTimer.Stop();
        foreach (Window overlay in overlays)
            overlay.Close();
        overlays.Clear();
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    private sealed record ProfileRow(MonitorProfile Profile)
    {
        public string Name => Profile.Name;
        public string Details => Profile.MonitorIds.Length == 1 ? "1 monitor" : $"{Profile.MonitorIds.Length} monitors";
        public override string ToString() => Name;
    }

    private sealed class MonitorChoice(MonitorInfo monitor, MonitorInfo? current, bool selected, bool available)
        : INotifyPropertyChanged
    {
        private bool isSelected = selected;

        public event PropertyChangedEventHandler? PropertyChanged;
        public string Id => monitor.Id;
        public string Name => monitor.Name;
        public string Number => available ? monitor.Number.ToString() : "—";
        public string DisplayName => available ? $"{Number}. {Name}" : $"{Name} (unavailable)";
        public bool IsAvailable => available;
        public bool IsActive => current is not null;
        public bool IsCurrentlyPrimary => current?.IsPrimary == true;
        public string Status => !available ? "Unavailable" : IsCurrentlyPrimary ? "On · Primary" : IsActive ? "On" : "Off";
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (isSelected == value)
                    return;
                isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public override string ToString() => DisplayName;
    }
}
