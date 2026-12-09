using System.Runtime.InteropServices;

namespace MonitorSwitcher;

internal static class DisplayConfigNative
{
    internal const uint ActivePaths = 0x2;
    internal const uint UseSuppliedConfig = 0x20;
    internal const uint Validate = 0x40;
    internal const uint Apply = 0x80;
    internal const uint AllowChanges = 0x400;
    internal const uint SourceModeType = 1;
    internal const uint InvalidModeIndex = uint.MaxValue;
    internal const int InsufficientBuffer = 122;

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int GetDisplayConfigBufferSizes(
        uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int QueryDisplayConfig(
        uint flags, ref uint pathCount, [Out] PathInfo[] paths,
        ref uint modeCount, [Out] ModeInfo[] modes, IntPtr topologyId);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int SetDisplayConfig(
        uint pathCount, [In] PathInfo[] paths,
        uint modeCount, [In] ModeInfo[]? modes, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName name);

    internal static TargetDeviceName ReadTargetName(PathTarget target)
    {
        var request = new TargetDeviceName
        {
            Header = new DeviceInfoHeader
            {
                Type = 2, // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
                Size = (uint)Marshal.SizeOf<TargetDeviceName>(),
                AdapterId = target.AdapterId,
                Id = target.Id
            }
        };
        int error = DisplayConfigGetDeviceInfo(ref request);
        if (error != 0)
            throw new DisplayException("Could not read the monitor ID", error);

        return request;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        internal uint LowPart;
        internal int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathSource
    {
        internal Luid AdapterId;
        internal uint Id;
        internal uint ModeIndex;
        internal uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rational
    {
        internal uint Numerator;
        internal uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathTarget
    {
        internal Luid AdapterId;
        internal uint Id;
        internal uint ModeIndex;
        internal uint OutputTechnology;
        internal uint Rotation;
        internal uint Scaling;
        internal Rational RefreshRate;
        internal uint ScanLineOrdering;
        internal int Available;
        internal uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathInfo
    {
        internal PathSource Source;
        internal PathTarget Target;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SourceMode
    {
        internal uint Width;
        internal uint Height;
        internal uint PixelFormat;
        internal int X;
        internal int Y;
    }

    // The native union starts at offset 16 and its largest member is 48 bytes.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct ModeInfo
    {
        [FieldOffset(0)] internal uint Type;
        [FieldOffset(4)] internal uint Id;
        [FieldOffset(8)] internal Luid AdapterId;
        [FieldOffset(16)] internal SourceMode Source;
        [FieldOffset(16)] private ulong alignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceInfoHeader
    {
        internal uint Type;
        internal uint Size;
        internal Luid AdapterId;
        internal uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct TargetDeviceName
    {
        internal DeviceInfoHeader Header;
        internal uint Flags;
        internal uint OutputTechnology;
        internal ushort EdidManufacturerId;
        internal ushort EdidProductCodeId;
        internal uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string DevicePath;
    }
}
