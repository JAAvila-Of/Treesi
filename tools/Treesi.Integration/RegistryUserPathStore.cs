using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Treesi.Integration;

/// <summary>Reads and writes only HKCU\Environment\Path. HKLM is never opened.</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryUserPathStore : IUserPathStore
{
    private const string ValueName = "Path";
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private static readonly nint HwndBroadcast = 0xFFFF;

    public PathValue? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", false);
        if (key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } raw) return null;
        return UserPathValues.FromRegistry(raw, (int)key.GetValueKind(ValueName));
    }

    public void Write(PathValue value)
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", true) ?? throw new InvalidDataException("The user environment key is missing.");
        key.SetValue(ValueName, value.Text, value.Kind == PathValueKind.ExpandString ? RegistryValueKind.ExpandString : RegistryValueKind.String);
    }

    public void Delete()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", true);
        key?.DeleteValue(ValueName, false);
    }

    public void NotifyChanged() => _ = SendMessageTimeout(HwndBroadcast, WmSettingChange, 0, "Environment", SmtoAbortIfHung, 1000, out _);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint wParam, string lParam, uint flags, uint timeout, out nuint result);
}
