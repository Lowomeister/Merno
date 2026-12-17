// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Merno.Core;

internal sealed class SmartData
{
    public int? Temperature { get; init; }
    public int? Wear { get; init; }
    public long? Errors { get; init; }
    public int? PowerOnHours { get; init; }
    public bool HasAny => Temperature.HasValue || Wear.HasValue || (Errors is > 0) || PowerOnHours.HasValue;
}

/// <summary>
/// Direct WinAPI SMART reader for NVMe (IOCTL_STORAGE_QUERY_PROPERTY) and SATA/ATA (SMART_RCV_DRIVE_DATA).
/// Requires administrator privileges to open \\.\PhysicalDriveN.
/// </summary>
internal static class SmartReader
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint SMART_RCV_DRIVE_DATA = 0x0007C088;

    private const uint StorageDeviceProtocolSpecificProperty = 49;
    private const uint PropertyStandardQuery = 0;
    private const uint ProtocolTypeNvme = 3;
    private const uint NVMeDataTypeLogPage = 2;
    private const uint NVME_LOG_PAGE_HEALTH_INFO = 2;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        int nInBufferSize,
        byte[] lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    public static SmartData? TryReadPhysicalDrive(int driveIndex)
    {
        if (driveIndex < 0) return null;
        string path = $@"\\.\PhysicalDrive{driveIndex}";

        using var handle = OpenDrive(path);
        if (handle == null || handle.IsInvalid) return null;

        var nvme = TryReadNvme(handle);
        if (nvme != null && nvme.HasAny) return nvme;

        var ata = TryReadAta(handle, driveIndex);
        if (ata != null && ata.HasAny) return ata;

        return null;
    }

    private static SafeFileHandle? OpenDrive(string path)
    {
        // Try READ|WRITE first (required by some SATA/RAID miniports for SMART_RCV_DRIVE_DATA),
        // then fall back to READ-only (sufficient for IOCTL_STORAGE_QUERY_PROPERTY on NVMe).
        var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();

        h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    private static SmartData? TryReadNvme(SafeFileHandle handle)
    {
        const int headerSize = 8 + 40; // STORAGE_PROPERTY_QUERY (8) + STORAGE_PROTOCOL_SPECIFIC_DATA (40)
        const int logSize = 512;
        var buf = new byte[headerSize + logSize];

        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), StorageDeviceProtocolSpecificProperty);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), PropertyStandardQuery);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), ProtocolTypeNvme);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), NVMeDataTypeLogPage);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), NVME_LOG_PAGE_HEALTH_INFO);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), 0); // SubValue
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), 40); // ProtocolDataOffset
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(28, 4), logSize); // ProtocolDataLength

        if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, buf, buf.Length, buf, buf.Length, out int returned, IntPtr.Zero))
            return null;
        if (returned < headerSize + 200) return null;

        uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
        uint dataLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(28, 4));
        int logStart = 8 + (int)dataOffset;
        if (dataOffset < 40 || logStart < 0 || dataLen < 200 || logStart + dataLen > buf.Length)
            return null;

        return ParseNvmeHealthLog(buf.AsSpan(logStart, (int)Math.Min(dataLen, logSize)));
    }

    private static SmartData? TryReadAta(SafeFileHandle handle, int driveIndex)
    {
        // SENDCMDINPARAMS (#pragma pack(1)): 33 bytes
        var inBuf = new byte[33];
        BinaryPrimitives.WriteUInt32LittleEndian(inBuf.AsSpan(0, 4), 512);
        inBuf[4] = 0xD0; // bFeaturesReg = READ_ATTRIBUTES
        inBuf[5] = 1;    // bSectorCountReg
        inBuf[6] = 1;    // bSectorNumberReg
        inBuf[7] = 0x4F; // bCylLowReg
        inBuf[8] = 0xC2; // bCylHighReg
        inBuf[9] = 0xA0; // bDriveHeadReg
        inBuf[10] = 0xB0; // bCommandReg = SMART_CMD
        inBuf[12] = (byte)(driveIndex & 0xFF);

        // SENDCMDOUTPARAMS (#pragma pack(1)): 16-byte header + 512-byte SMART data
        var outBuf = new byte[16 + 512];
        if (!DeviceIoControl(handle, SMART_RCV_DRIVE_DATA, inBuf, inBuf.Length, outBuf, outBuf.Length, out int returned, IntPtr.Zero))
            return null;
        if (returned < 16 + 362) return null;
        if (outBuf[4] != 0) return null; // DriverStatus.bDriverError != 0

        return ParseAtaSmartAttributes(outBuf.AsSpan(16, 512));
    }

    internal static SmartData? ParseNvmeHealthLog(ReadOnlySpan<byte> log)
    {
        if (log.Length < 192) return null;

        // Composite Temperature at offset 1..2 in Kelvin
        ushort tempK = BinaryPrimitives.ReadUInt16LittleEndian(log.Slice(1, 2));
        int? tempC = tempK > 273 ? tempK - 273 : null;
        if (tempC is not (> 0 and < 100)) tempC = null;

        // Percentage Used at offset 5 (0..100+)
        byte used = log[5];
        int? wear = used <= 100 ? used : 100;

        // Power On Hours (128-bit little-endian at offset 128..143)
        ulong pohRaw = BinaryPrimitives.ReadUInt64LittleEndian(log.Slice(128, 8));
        ulong pohHigh = BinaryPrimitives.ReadUInt64LittleEndian(log.Slice(136, 8));
        int? poh = pohHigh == 0 && pohRaw > 0 && pohRaw <= int.MaxValue ? (int)pohRaw : null;

        // Media and Data Integrity Errors at offset 160..175
        ulong mediaErr = BinaryPrimitives.ReadUInt64LittleEndian(log.Slice(160, 8));
        long? errors = mediaErr > 0 && mediaErr <= long.MaxValue ? (long)mediaErr : null;

        return new SmartData
        {
            Temperature = tempC,
            Wear = wear,
            PowerOnHours = poh,
            Errors = errors
        };
    }

    internal static SmartData? ParseAtaSmartAttributes(ReadOnlySpan<byte> data)
    {
        if (data.Length < 362) return null;

        int? tempC = null;
        int? wear = null;
        int? poh = null;
        long errorSum = 0;

        // 30 attribute entries of 12 bytes starting at offset 2
        for (int i = 0; i < 30; i++)
        {
            int off = 2 + i * 12;
            byte id = data[off];
            if (id == 0) continue;

            byte current = data[off + 3];
            uint rawLow = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 5, 4));
            byte raw0 = data[off + 5];

            switch (id)
            {
                case 0xC2: // Temperature Celsius
                    if (raw0 is > 0 and < 100) tempC = raw0;
                    break;
                case 0xBE: // Airflow Temperature
                    if (!tempC.HasValue && raw0 is > 0 and < 100) tempC = raw0;
                    break;
                case 0x09: // Power-On Hours
                    if (rawLow is > 0 and <= int.MaxValue) poh = (int)rawLow;
                    break;
                case 0xE7: // SSD Life Left (100 = new, 0 = worn)
                case 0xE9: // Media Wearout Indicator
                case 0xCA: // Percent Lifetime Remaining
                case 0xB1: // Wear Leveling Count
                    if (!wear.HasValue && current is >= 0 and <= 100)
                        wear = 100 - current;
                    break;
                case 0x05: // Reallocated Sectors Count
                case 0xC5: // Current Pending Sector Count
                case 0xC6: // Uncorrectable Sector Count
                    ushort cnt = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(off + 5, 2));
                    if (cnt > 0 && cnt < 100_000) errorSum += cnt;
                    break;
            }
        }

        var result = new SmartData
        {
            Temperature = tempC,
            Wear = wear,
            PowerOnHours = poh,
            Errors = errorSum > 0 ? errorSum : null
        };
        return result.HasAny ? result : null;
    }
}
