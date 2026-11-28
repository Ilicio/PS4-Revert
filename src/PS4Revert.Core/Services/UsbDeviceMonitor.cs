using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PS4Revert.Core.Abstractions;
using PS4Revert.Core.Models;

namespace PS4Revert.Core.Services;

/// <summary>
/// Queries Windows SetupAPI and serial port registry entries to detect Teensy USB devices without external dependencies.
/// </summary>
public sealed partial class UsbDeviceMonitor : IDeviceMonitor
{
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const uint SPDRP_HARDWAREID = 0x00000001;
    private const uint SPDRP_FRIENDLYNAME = 0x0000000C;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [GeneratedRegex(@"\((COM\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex ComPortRegex();

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        IntPtr classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr deviceInfoSet,
        uint memberIndex,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryProperty(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[]? propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    /// <summary>
    /// Scans currently attached USB devices and active COM ports. Never throws on Win32 access issues.
    /// </summary>
    public UsbHardwareStatus Scan()
    {
        var ports = ReadSerialCommRegistry();
        var teensyDetected = false;
        var mode = "Teensy desconectado";
        string? teensyComPort = null;

        try
        {
            var devInfoSet = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (devInfoSet != IntPtr.Zero && devInfoSet != InvalidHandleValue)
            {
                try
                {
                    var devInfo = new SP_DEVINFO_DATA
                    {
                        cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>()
                    };

                    for (uint idx = 0; SetupDiEnumDeviceInfo(devInfoSet, idx, ref devInfo); idx++)
                    {
                        var hwIds = ReadDevicePropertyString(devInfoSet, ref devInfo, SPDRP_HARDWAREID);
                        if (string.IsNullOrEmpty(hwIds) || !hwIds.Contains("VID_16C0", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var friendly = ReadDevicePropertyString(devInfoSet, ref devInfo, SPDRP_FRIENDLYNAME);
                        var match = ComPortRegex().Match(friendly);
                        if (match.Success)
                            teensyComPort = match.Groups[1].Value.ToUpperInvariant();

                        if (hwIds.Contains("PID_0478", StringComparison.OrdinalIgnoreCase))
                        {
                            teensyDetected = true;
                            mode = "Teensy HalfKay Bootloader";
                            break;
                        }

                        if (hwIds.Contains("PID_0483", StringComparison.OrdinalIgnoreCase))
                        {
                            teensyDetected = true;
                            mode = teensyComPort is not null
                                ? $"Teensy USB Serial ({teensyComPort})"
                                : "Teensy USB Serial";
                            break;
                        }

                        teensyDetected = true;
                        mode = teensyComPort is not null
                            ? $"Teensy USB ({teensyComPort})"
                            : "Teensy USB Detectado";
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(devInfoSet);
                }
            }
        }
        catch
        {
            // Return graceful non-throwing status if SetupAPI fails in restricted environments.
        }

        return new UsbHardwareStatus(
            TeensyDetected: teensyDetected,
            Mode: mode,
            ComPort: teensyComPort,
            DetectedPorts: ports,
            CheckedAt: DateTimeOffset.Now);
    }

    private static string ReadDevicePropertyString(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfo, uint property)
    {
        SetupDiGetDeviceRegistryProperty(devInfoSet, ref devInfo, property, out _, null, 0, out var requiredSize);
        if (requiredSize == 0 || requiredSize > 16384)
            return string.Empty;

        var buffer = new byte[requiredSize];
        if (!SetupDiGetDeviceRegistryProperty(devInfoSet, ref devInfo, property, out _, buffer, requiredSize, out _))
            return string.Empty;

        return Encoding.Unicode.GetString(buffer).TrimEnd('\0').Replace('\0', ' ');
    }

    private static IReadOnlyList<string> ReadSerialCommRegistry()
    {
        var list = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key is null)
                return list;

            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is string port && !string.IsNullOrWhiteSpace(port))
                    list.Add(port.Trim());
            }
        }
        catch
        {
            // Ignore registry permissions errors.
        }

        return list
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
