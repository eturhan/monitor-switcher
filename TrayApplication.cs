using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;
using WindowState = System.Windows.WindowState;

namespace MonitorSwitcher;

internal sealed class TrayApplication(ProfileStore profileStore) : IDisposable
{
    private readonly Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
    private readonly NotifyIcon tray = new();
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem profilesItem = new("Profiles");
    private readonly ToolStripMenuItem restoreItem = new("Restore previous Windows layout");
    private readonly ToolStripMenuItem startupItem = new("Start with Windows");
    private readonly ToolStripMenuItem exitWithoutRestoring = new("Exit without restoring");
    private ProfileSettings Profiles => profileStore.Settings ?? ProfileSettings.Empty;
    private DisplayConfiguration? originalLayout;
    private Guid? activeProfileId;
    private ProfileWindow? settings;
    private bool exitRestoreFailed;

    internal void Initialize(bool startInTray)
    {
        menu.Items.Add(profilesItem);
        restoreItem.Click += (_, _) => RunDisplayAction(Restore);
        menu.Items.Add(restoreItem);
        menu.Items.Add("Manage profiles…", null, (_, _) => OpenSettings());
        startupItem.Click += (_, _) => ToggleStartup();
        menu.Items.Add(startupItem);
        menu.Opening += (_, _) => UpdateStartupItem();
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Quit());
        exitWithoutRestoring.Click += (_, _) => QuitWithoutRestoring();
        menu.Items.Add(exitWithoutRestoring);
        tray.ContextMenuStrip = menu;
        tray.Icon = icon;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleFromTray();
        };

        TryLoadProfiles();
        UpdateTray();
        tray.Visible = true;
        if (!startInTray)
            OpenSettings();
    }

    private void UpdateStartupItem()
    {
        try
        {
            startupItem.Checked = StartupRegistration.IsEnabled();
            startupItem.Enabled = true;
        }
        catch (Exception ex) when (StartupRegistration.IsRegistryError(ex))
        {
            startupItem.Checked = false;
            startupItem.Enabled = false;
        }
    }

    private void ToggleStartup()
    {
        try
        {
            StartupRegistration.SetEnabled(!StartupRegistration.IsEnabled());
        }
        catch (InvalidOperationException ex)
        {
            ReportError(ex.Message);
        }
        catch (Exception ex) when (StartupRegistration.IsRegistryError(ex))
        {
            ReportError("Could not change the Windows startup setting.");
        }

        UpdateStartupItem();
    }

    private bool TryLoadProfiles()
    {
        try
        {
            profileStore.Load(() => DisplayConfiguration.Capture().Monitors);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DisplayException
                                      or InvalidOperationException)
        {
            return false;
        }
    }

    private void ToggleFromTray()
    {
        MonitorProfile? quick = Profiles.Profiles.FirstOrDefault(profile =>
            profile.Id == Profiles.QuickProfileId);
        if (originalLayout is not null)
            RunDisplayAction(Restore);
        else if (quick is not null)
            RunDisplayAction(() => Apply(quick));
        else
            OpenSettings();
    }

    private void Apply(MonitorProfile profile)
    {
        DisplayConfiguration before = DisplayConfiguration.Capture();
        DisplayConfiguration baseline = originalLayout ?? before;
        if (!before.Matches(profile))
        {
            baseline.ApplyProfile(profile);
            originalLayout = baseline;
            try
            {
                if (!DisplayConfiguration.Capture().Matches(profile))
                    throw new InvalidOperationException("Windows did not apply the monitors or primary monitor specified in the profile.");
            }
            catch (Exception ex) when (IsDisplayError(ex))
            {
                try
                {
                    before.Restore();
                }
                catch (DisplayException rollbackError)
                {
                    activeProfileId = null;
                    throw new InvalidOperationException(
                        "Could not apply the profile. Try restoring the previous Windows layout from the tray menu.", rollbackError);
                }

                if (activeProfileId is null && ReferenceEquals(baseline, before))
                    originalLayout = null;

                throw;
            }
        }

        originalLayout = baseline;
        activeProfileId = profile.Id;
    }

    private void Restore()
    {
        originalLayout?.Restore();
        originalLayout = null;
        activeProfileId = null;
        exitRestoreFailed = false;
    }

    internal void OpenSettings()
    {
        if (settings is { IsVisible: true })
        {
            if (settings.WindowState == WindowState.Minimized)
                settings.WindowState = WindowState.Normal;
            settings.Activate();
            return;
        }

        settings = new ProfileWindow(SaveProfile, DeleteProfile, RefreshFromEditor, () => RunDisplayAction(Restore));
        settings.Closed += (_, _) => settings = null;
        settings.ShowProfiles(Profiles, activeProfileId ?? Profiles.QuickProfileId);
        RefreshSettings();
        settings.Show();
        settings.Activate();
    }

    private void RefreshFromEditor()
    {
        if (profileStore.Settings is null && TryLoadProfiles())
        {
            settings?.ShowProfiles(Profiles, Profiles.QuickProfileId);
            UpdateTray();
        }

        RefreshSettings();
    }

    private void RefreshSettings(string? message = null, bool error = false)
    {
        if (settings is not { } window)
            return;

        window.SetProfileStorageReady(profileStore.Settings is not null);
        try
        {
            var active = DisplayConfiguration.Capture();
            window.ShowMonitors((originalLayout ?? active).Monitors, active.Monitors, ActiveLayoutName(),
                originalLayout is not null);
            if (message is not null)
                window.SetStatus(message, error);
        }
        catch (Exception ex) when (IsDisplayError(ex))
        {
            window.ShowReadError(ex.Message);
        }
    }

    private void SaveProfile(Guid? existingId, string name, string[] monitorIds,
        string primaryMonitorId, bool useForQuickSwitch, bool apply)
    {
        RunDisplayAction(() =>
        {
            ProfileSettings current = RequireProfiles();
            MonitorProfile? existing = current.Profiles.FirstOrDefault(profile => profile.Id == existingId);
            if (existingId is not null && existing is null)
                throw new InvalidOperationException("This profile no longer exists. Click Refresh and try again.");

            var available = (originalLayout ?? DisplayConfiguration.Capture()).Monitors;
            var ids = new HashSet<string>(monitorIds, StringComparer.OrdinalIgnoreCase);
            var availableIds = new HashSet<string>(available.Select(monitor => monitor.Id), StringComparer.OrdinalIgnoreCase);
            var unavailableIds = ids.Where(id => !availableIds.Contains(id)).ToArray();
            if (!ids.Contains(primaryMonitorId) || unavailableIds.Any(id =>
                    existing?.MonitorIds.Contains(id, StringComparer.OrdinalIgnoreCase) != true))
                throw new InvalidOperationException("Select which monitors stay on, then choose one as the primary monitor.");
            if (apply && unavailableIds.Length > 0)
                throw new InvalidOperationException("Reconnect the unavailable monitors before applying this profile.");

            name = name.Trim();
            Guid id = existingId ?? Guid.NewGuid();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 48)
                throw new InvalidOperationException("Enter a profile name between 1 and 48 characters.");
            if (current.Profiles.Any(profile => profile.Id != id &&
                    StringComparer.CurrentCultureIgnoreCase.Equals(profile.Name, name)))
                throw new InvalidOperationException("A profile with this name already exists.");

            var profile = new MonitorProfile(id, name, monitorIds, primaryMonitorId);
            var profiles = existingId is null ? [.. current.Profiles, profile]
                : current.Profiles.Select(item => item.Id == id ? profile : item).ToArray();
            Guid? quickId = useForQuickSwitch ? id : current.QuickProfileId == id ? null : current.QuickProfileId;
            profileStore.Save(new ProfileSettings(profiles, quickId));
            settings?.ShowProfiles(Profiles, id);

            if (activeProfileId == id && !DisplayConfiguration.Capture().Matches(profile))
                activeProfileId = null;
            if (apply)
                Apply(profile);
        }, apply ? "Profile saved and applied." : "Profile saved.");
    }

    private void DeleteProfile(Guid id)
    {
        RunDisplayAction(() =>
        {
            ProfileSettings current = RequireProfiles();
            MonitorProfile[] remaining = current.Profiles.Where(profile => profile.Id != id).ToArray();
            profileStore.Save(new ProfileSettings(remaining, current.QuickProfileId == id
                ? null : current.QuickProfileId));
            if (activeProfileId == id)
                activeProfileId = null;
            settings?.ShowProfiles(Profiles, null);
        }, "Profile deleted.");
    }

    private void RunDisplayAction(Action action, string? success = null)
    {
        try
        {
            action();
            RefreshSettings(success);
        }
        catch (Exception ex) when (IsDisplayError(ex))
        {
            ReportError(ex.Message);
        }
        finally
        {
            UpdateTray();
        }
    }

    private void ReportError(string message)
    {
        if (settings is { IsVisible: true, WindowState: not WindowState.Minimized })
            RefreshSettings(message, error: true);
        else
            tray.ShowBalloonTip(3500, "Monitor Switcher", message, ToolTipIcon.Warning);
    }

    private ProfileSettings RequireProfiles() => profileStore.Settings ??
        throw new InvalidOperationException("Load the saved profiles before making changes. Click Refresh to retry.");

    private string ActiveLayoutName() => originalLayout is null ? "Windows layout"
        : Profiles.Profiles.FirstOrDefault(profile => profile.Id == activeProfileId)?.Name ?? "Custom layout";

    private void UpdateTray()
    {
        foreach (ToolStripItem item in profilesItem.DropDownItems.Cast<ToolStripItem>().ToArray())
            item.Dispose();

        foreach (var profile in Profiles.Profiles)
        {
            var item = new ToolStripMenuItem(profile.Name.Replace("&", "&&")) { Checked = profile.Id == activeProfileId };
            item.Click += (_, _) => RunDisplayAction(() => Apply(profile));
            profilesItem.DropDownItems.Add(item);
        }

        profilesItem.Enabled = Profiles.Profiles.Length > 0;
        restoreItem.Enabled = originalLayout is not null;
        exitWithoutRestoring.Available = exitRestoreFailed;
        var quick = Profiles.Profiles.FirstOrDefault(profile => profile.Id == Profiles.QuickProfileId);
        tray.Text = originalLayout is not null ? "Monitor Switcher · Restore previous layout"
            : quick is not null ? $"Monitor Switcher · {quick.Name}" : "Monitor Switcher · Manage profiles";
    }

    private void Quit()
    {
        try
        {
            Restore();
        }
        catch (Exception ex) when (IsDisplayError(ex))
        {
            exitRestoreFailed = true;
            UpdateTray();
            ReportError($"{ex.Message} To keep the current layout and close the app, choose Exit without restoring in the tray menu.");
            return;
        }

        QuitWithoutRestoring();
    }

    private static void QuitWithoutRestoring() => System.Windows.Application.Current.Shutdown();

    private static bool IsDisplayError(Exception error) => error is DisplayException or InvalidOperationException;

    public void Dispose()
    {
        tray.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}
