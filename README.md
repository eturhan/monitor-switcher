# Monitor Switcher

A Windows 11 system tray app built with .NET 10 and WPF. Each profile specifies which monitors stay on and which one Windows uses as the primary monitor.

![Monitor Switcher showing a two-monitor profile, with the center display selected as primary](docs/monitor-switcher.png)

## Usage

1. Enable all the monitors you want to use in Windows, then open `MonitorSwitcher.exe`.
2. Click **Identify monitors** to see the list numbers on the physical screens.
3. Click **New profile** and enter a name. Select the monitor cards you want to keep on, then choose a **Primary monitor**. You can also create a profile with all monitors enabled.
4. Click **Save profile** or **Save and apply**. Use the **Profiles** sidebar to edit or delete a saved profile.
5. Right-click the tray icon next to the clock and choose a profile under **Profiles**. To set up one-click switching, enable **Use this profile on left-click** and save the profile. A left-click applies that profile or returns from an active profile to the previous Windows layout.

If the icon is hidden, drag it from the overflow area onto the taskbar. The app keeps running in the tray after you close the window. Double-click `MonitorSwitcher.exe` again or choose **Manage profiles** from the tray menu to reopen it. **Restore previous Windows layout** and **Exit** both restore the layout that was active before you switched profiles.

To launch Monitor Switcher when you sign in, right-click the tray icon and enable **Start with Windows**. It opens in the tray and waits for you to choose a profile. Use the same menu item to turn startup off.

If an earlier monitor is disconnected and **Exit** cannot restore the layout, choose **Exit without restoring** from the tray to keep the current layout and close the app. Unavailable monitors stay selected in saved profiles until you clear their cards. If the app cannot load its profile file, use **Refresh** to retry before editing profiles.

Windows disables video output to monitors that are turned off. Depending on their settings, those monitors may enter standby when the signal stops. If the app is force-closed, you can re-enable your monitors in Windows display settings. [Windows display configuration API](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig)

## Build

Run this command in the project directory with the .NET 10 SDK.

```powershell
dotnet publish -c Release --self-contained false -o bin/publish
```

Run `MonitorSwitcher.exe` from `bin/publish` and keep the published files together. If you move the app to another Windows PC, copy the entire folder. The app requires the .NET 10 Desktop Runtime. [.NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
