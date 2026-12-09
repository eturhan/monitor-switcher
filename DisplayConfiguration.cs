using System.ComponentModel;
using System.Drawing;
using static MonitorSwitcher.DisplayConfigNative;

namespace MonitorSwitcher;

internal sealed record MonitorInfo(string Id, string Name, int Number, Rectangle? Bounds)
{
    internal bool IsPrimary => Bounds is { X: 0, Y: 0 };
}

internal sealed class DisplayException(string message, int error)
    : Exception($"{message} (Windows error {error}).", new Win32Exception(error));

internal sealed class DisplayConfiguration
{
    private readonly PathInfo[] paths;
    private readonly ModeInfo[] modes;

    private DisplayConfiguration(PathInfo[] paths, ModeInfo[] modes)
    {
        this.paths = paths;
        this.modes = modes;
        Monitors = Array.AsReadOnly(paths.Select(ReadMonitor).ToArray());
        if (Monitors.Select(monitor => monitor.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Monitors.Count)
            throw new InvalidOperationException("Windows reported the same device ID for more than one monitor.");
    }

    internal IReadOnlyList<MonitorInfo> Monitors { get; }

    internal static DisplayConfiguration Capture()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            int error = GetDisplayConfigBufferSizes(ActivePaths, out uint pathCount, out uint modeCount);
            if (error != 0)
                throw new DisplayException("Could not read the display layout", error);

            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            error = QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (error == InsufficientBuffer)
                continue;
            if (error != 0)
                throw new DisplayException("Could not read the display layout", error);

            Array.Resize(ref paths, (int)pathCount);
            Array.Resize(ref modes, (int)modeCount);
            return new DisplayConfiguration(paths, modes);
        }

        throw new DisplayException("The display layout is changing. Try again", InsufficientBuffer);
    }

    internal void ApplyProfile(MonitorProfile profile)
    {
        var (selectedPaths, selectedModes) = CreateProfileLayout(profile);
        ApplyConfiguration(selectedPaths, selectedModes, allowModeChanges: true);
    }

    internal (PathInfo[] Paths, ModeInfo[] Modes) CreateProfileLayout(MonitorProfile profile)
    {
        var selectedIds = new HashSet<string>(profile.MonitorIds, StringComparer.OrdinalIgnoreCase);
        int primaryIndex = Monitors.ToList().FindIndex(monitor =>
            StringComparer.OrdinalIgnoreCase.Equals(monitor.Id, profile.PrimaryMonitorId));
        var selectedPaths = paths.Where((_, index) => selectedIds.Contains(Monitors[index].Id)).ToArray();
        if (primaryIndex < 0 || !selectedIds.Contains(profile.PrimaryMonitorId) ||
            selectedPaths.Length != selectedIds.Count)
        {
            throw new InvalidOperationException("The monitors in this profile are unavailable. Check the monitor selection.");
        }

        // Copy only referenced modes so the original snapshot remains intact for restoring.
        var selectedModes = new List<ModeInfo>();
        var modeIndexes = new Dictionary<uint, uint>();
        for (int i = 0; i < selectedPaths.Length; i++)
        {
            selectedPaths[i].Source.ModeIndex = CopyMode(selectedPaths[i].Source.ModeIndex);
            selectedPaths[i].Target.ModeIndex = CopyMode(selectedPaths[i].Target.ModeIndex);
        }

        uint primaryModeIndex = CopyMode(paths[primaryIndex].Source.ModeIndex);
        if (primaryModeIndex == InvalidModeIndex || selectedPaths.Any(path => path.Source.ModeIndex == InvalidModeIndex))
            throw new InvalidOperationException("Windows did not report desktop positions for the selected monitors.");

        // Shift the chosen primary source to (0, 0), retaining the relative positions.
        SourceMode origin = selectedModes[(int)primaryModeIndex].Source;
        var sourceIndexes = selectedPaths.Select(path => (int)path.Source.ModeIndex).Distinct().ToArray();
        if (!SourcesAreAdjacent(sourceIndexes.Select(index => selectedModes[index].Source).ToArray()))
        {
            // Removing an intermediate display can leave a gap. Close it in left-to-right order.
            int x = 0;
            foreach (int index in sourceIndexes.OrderBy(i => selectedModes[i].Source.X)
                         .ThenBy(i => selectedModes[i].Source.Y).ToArray())
            {
                ModeInfo mode = selectedModes[index];
                mode.Source.X = x;
                mode.Source.Y = 0;
                selectedModes[index] = mode;
                x += (int)mode.Source.Width;
            }

            origin = selectedModes[(int)primaryModeIndex].Source;
        }

        foreach (int index in sourceIndexes)
        {
            ModeInfo mode = selectedModes[index];
            mode.Source.X -= origin.X;
            mode.Source.Y -= origin.Y;
            selectedModes[index] = mode;
        }

        return (selectedPaths, selectedModes.ToArray());

        uint CopyMode(uint index)
        {
            if (index == InvalidModeIndex)
                return index;
            if (modeIndexes.TryGetValue(index, out uint newIndex))
                return newIndex;

            newIndex = (uint)selectedModes.Count;
            selectedModes.Add(modes[index]);
            modeIndexes.Add(index, newIndex);
            return newIndex;
        }
    }

    internal bool Matches(MonitorProfile profile) =>
        new HashSet<string>(profile.MonitorIds, StringComparer.OrdinalIgnoreCase)
            .SetEquals(Monitors.Select(monitor => monitor.Id)) &&
        Monitors.Any(monitor => monitor.IsPrimary &&
            StringComparer.OrdinalIgnoreCase.Equals(monitor.Id, profile.PrimaryMonitorId));

    internal void Restore() => ApplyConfiguration(paths, modes, allowModeChanges: false);

    private static bool SourcesAreAdjacent(SourceMode[] sources)
    {
        var bounds = sources.Select(mode =>
            new Rectangle(mode.X, mode.Y, (int)mode.Width, (int)mode.Height)).ToArray();
        var connected = new HashSet<Rectangle> { bounds[0] };
        var pending = new Queue<Rectangle>(connected);
        while (pending.TryDequeue(out Rectangle current))
        {
            foreach (Rectangle other in bounds)
            {
                bool horizontal = (current.Right == other.Left || current.Left == other.Right) &&
                    current.Top < other.Bottom && other.Top < current.Bottom;
                bool vertical = (current.Bottom == other.Top || current.Top == other.Bottom) &&
                    current.Left < other.Right && other.Left < current.Right;
                if ((horizontal || vertical) && connected.Add(other))
                    pending.Enqueue(other);
            }
        }

        return connected.Count == bounds.Length;
    }

    private MonitorInfo ReadMonitor(PathInfo path, int index)
    {
        TargetDeviceName targetName = ReadTargetName(path.Target);
        if (string.IsNullOrWhiteSpace(targetName.DevicePath))
            throw new InvalidOperationException("Windows did not report a unique device ID for a monitor.");

        Rectangle? bounds = null;
        uint modeIndex = path.Source.ModeIndex;
        if (modeIndex < modes.Length && modes[modeIndex].Type == SourceModeType)
        {
            SourceMode mode = modes[modeIndex].Source;
            bounds = new Rectangle(mode.X, mode.Y, (int)mode.Width, (int)mode.Height);
        }

        return new MonitorInfo(targetName.DevicePath,
            string.IsNullOrWhiteSpace(targetName.FriendlyName) ? "Monitor" : targetName.FriendlyName,
            index + 1, bounds);
    }

    private static void ApplyConfiguration(PathInfo[] paths, ModeInfo[]? modes, bool allowModeChanges)
    {
        uint flags = UseSuppliedConfig;
        if (modes is { Length: 0 })
            modes = null;

        int error = SetDisplayConfig((uint)paths.Length, paths, (uint)(modes?.Length ?? 0), modes, flags | Validate);
        if (error != 0 && allowModeChanges)
        {
            flags |= AllowChanges;
            error = SetDisplayConfig((uint)paths.Length, paths, (uint)(modes?.Length ?? 0), modes, flags | Validate);
            if (error != 0 && modes is not null)
            {
                // Let Windows choose signal modes while keeping the requested source positions.
                var sourceModes = new List<ModeInfo>();
                var newIndexes = new uint[modes.Length];
                for (int i = 0; i < modes.Length; i++)
                {
                    if (modes[i].Type != SourceModeType)
                        continue;
                    newIndexes[i] = (uint)sourceModes.Count;
                    sourceModes.Add(modes[i]);
                }

                for (int i = 0; i < paths.Length; i++)
                {
                    paths[i].Source.ModeIndex = newIndexes[paths[i].Source.ModeIndex];
                    paths[i].Target.ModeIndex = InvalidModeIndex;
                    paths[i].Target.RefreshRate = default;
                    paths[i].Target.ScanLineOrdering = 0;
                }

                modes = sourceModes.ToArray();
                error = SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, flags | Validate);
            }
        }

        if (error != 0)
            throw new DisplayException("Windows could not validate this display layout", error);

        error = SetDisplayConfig((uint)paths.Length, paths, (uint)(modes?.Length ?? 0), modes, flags | Apply);
        if (error != 0)
            throw new DisplayException("Could not change the display layout", error);
    }
}
