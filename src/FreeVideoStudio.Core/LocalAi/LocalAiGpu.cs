using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FreeVideoStudio.Core.Infrastructure;

namespace FreeVideoStudio.Core.LocalAi;

public sealed record GpuAdapterInfo(uint Index, string Name, uint VendorId, ulong DedicatedVideoBytes, bool IsSoftware);

public sealed record LocalAiGpuStatus(bool IsSuitable, GpuAdapterInfo? Adapter, string Reason)
{
    public uint DeviceId => Adapter?.Index ?? 0;
}

public static partial class LocalAiGpu
{
    public const string FixTag = "LOCALAIGPU_01";
    public const ulong MinDedicatedBytes = 3584UL * 1024 * 1024;
    public const string NoGpuReason = "This PC has no dedicated graphics card with 4 GB of video memory, so the free PC AI is not offered.";

    private const uint VendorNvidia = 0x10DE;
    private const uint VendorAmd = 0x1002;
    private const uint VendorIntel = 0x8086;
    private const uint AdapterFlagSoftware = 2;

    private static readonly object Gate = new();
    private static LocalAiGpuStatus? s_cached;
    private static LocalAiGpuStatus? s_override;

    public static LocalAiGpuStatus Current
    {
        get
        {
            lock (Gate)
            {
                if (s_override != null) return s_override;
                return s_cached ??= Detect();
            }
        }
    }

    internal static void OverrideForTests(LocalAiGpuStatus? status)
    {
        lock (Gate) s_override = status;
    }

    public static LocalAiGpuStatus Pick(IReadOnlyList<GpuAdapterInfo> adapters)
    {
        GpuAdapterInfo? best = null;
        foreach (var a in adapters)
        {
            if (a.IsSoftware) continue;
            if (a.VendorId is not (VendorNvidia or VendorAmd or VendorIntel)) continue;
            if (a.DedicatedVideoBytes < MinDedicatedBytes) continue;
            if (best == null || a.DedicatedVideoBytes > best.DedicatedVideoBytes) best = a;
        }
        return best == null
            ? new LocalAiGpuStatus(false, null, NoGpuReason)
            : new LocalAiGpuStatus(true, best, $"{best.Name} ({best.DedicatedVideoBytes / 1048576} MB video memory)");
    }

    private static LocalAiGpuStatus Detect()
    {
        LocalAiGpuStatus result;
        try
        {
            result = OperatingSystem.IsWindows() ? Pick(EnumerateAdapters()) : new LocalAiGpuStatus(false, null, NoGpuReason);
        }
        catch (Exception ex)
        {
            CoreLogger.Info("LocalAi", $"{FixTag}: graphics card check failed ({ex.Message}); the free PC AI is not offered.");
            result = new LocalAiGpuStatus(false, null, NoGpuReason);
        }
        CoreLogger.Info("LocalAi", $"{FixTag}: suitable={result.IsSuitable} {result.Reason}");
        return result;
    }

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    private static unsafe List<GpuAdapterInfo> EnumerateAdapters()
    {
        var list = new List<GpuAdapterInfo>();
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref iid, out IntPtr factory) < 0 || factory == IntPtr.Zero) return list;
        nint desc = Marshal.AllocHGlobal(320);
        try
        {
            nint factoryVtbl = Marshal.ReadIntPtr(factory);
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size);
            for (uint i = 0; i < 16; i++)
            {
                if (enumAdapters1(factory, i, out IntPtr adapter) < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    nint adapterVtbl = Marshal.ReadIntPtr(adapter);
                    var getDesc1 = (delegate* unmanaged[Stdcall]<nint, nint, int>)Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size);
                    if (getDesc1(adapter, desc) < 0) continue;
                    string name = (Marshal.PtrToStringUni(desc) ?? string.Empty).Trim();
                    uint vendor = (uint)Marshal.ReadInt32(desc, 256);
                    ulong dedicated = (ulong)Marshal.ReadInt64(desc, 272);
                    uint flags = (uint)Marshal.ReadInt32(desc, 304);
                    list.Add(new GpuAdapterInfo(i, name, vendor, dedicated, (flags & AdapterFlagSoftware) != 0));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(desc);
            Marshal.Release(factory);
        }
        return list;
    }
}
