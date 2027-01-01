// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Merno.Core;

// GDI возвращает открытый дескриптор для каждого адаптера, в том числе на гибридных ноутбуках.
internal static class GamingCapabilities
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Adapter
    {
        public uint Handle, LuidLow, LuidHigh, Sources, PrecisePresentRegions;
    }

    [InlineArray(16)]
    private struct AdapterArray { private Adapter _first; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Adapters { public uint Count; public AdapterArray Items; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public uint Handle, Type; public IntPtr Data; public uint Size; }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters(out Adapters adapters);
    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref Info info);
    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref uint adapter);

    internal static bool SupportsHags(int status, int flags) => status == 0 && (flags & 1) != 0;

    // У гибридной системы один драйвер может не поддерживать запрос, а другой — поддерживать HAGS.
    internal static bool AnyAdapterSupportsHags(int count, Func<int, (int Status, int Flags)> read)
    {
        for (int i = 0; i < count; i++)
        {
            var (status, flags) = read(i);
            if (SupportsHags(status, flags)) return true;
        }
        return false;
    }

    internal static bool DetectHags()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return false;
        try
        {
            if (D3DKMTEnumAdapters(out var list) != 0) return false;
            int count = (int)Math.Min(16u, list.Count);
            IntPtr data = IntPtr.Zero;
            try
            {
                data = Marshal.AllocHGlobal(sizeof(int));
                return AnyAdapterSupportsHags(count, i =>
                {
                    Marshal.WriteInt32(data, 0);
                    // KMTQAITYPE_WDDM_2_7_CAPS, D3DKMT_WDDM_2_7_CAPS.HwSchSupported
                    var info = new Info { Handle = list.Items[i].Handle, Type = 70, Data = data, Size = sizeof(int) };
                    int status = D3DKMTQueryAdapterInfo(ref info);
                    return (status, Marshal.ReadInt32(data));
                });
            }
            finally
            {
                Marshal.FreeHGlobal(data);
                for (int i = 0; i < count; i++)
                    if (D3DKMTCloseAdapter(ref list.Items[i].Handle) != 0)
                        Log.Skip("Не удалось закрыть дескриптор графического адаптера.");
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Skip("Проверка аппаратного планирования недоступна.");
        }
        return false;
    }
}
