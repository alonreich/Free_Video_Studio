using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
namespace FreeVideoStudio.App.Controls;
internal static unsafe partial class VideoBrowserShell
{
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid iid, out nint item);
    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);
    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint flags);
    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
    private static nint Slot(nint item, int index) => (*(nint**)item)[index];
    private static void Release(nint item)
    {
        if (item != 0) ((delegate* unmanaged<nint, uint>)Slot(item, 2))(item);
    }
    private static nint ShellItem(string path)
    {
        Guid iid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, iid, out var item));
        return item;
    }
    internal static Task<T> OnSta<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                Marshal.ThrowExceptionForHR(CoInitializeEx(0, 2));
                try { result.SetResult(action()); }
                finally { CoUninitialize(); }
            }
            catch (Exception ex)
            {
                RuntimeLog.Swallowed(ex);
                result.TrySetException(ex);
            }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }
    internal static string[] QuickAccess()
    {
        nint home = ShellItem("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}");
        nint items = 0;
        try
        {
            Guid handler = new("94f60519-2850-4924-aa5a-d15e84868039");
            Guid iid = new("70629033-e363-4a28-a567-0db78006e6d7");
            var bind = (delegate* unmanaged<nint, nint, Guid*, Guid*, nint*, int>)Slot(home, 3);
            Marshal.ThrowExceptionForHR(bind(home, 0, &handler, &iid, &items));
            var next = (delegate* unmanaged<nint, uint, nint*, uint*, int>)Slot(items, 3);
            List<string> paths = [];
            nint item;
            while (next(items, 1, &item, null) == 0)
            {
                try
                {
                    uint attributes;
                    const uint folder = 0x20000000;
                    var getAttributes = (delegate* unmanaged<nint, uint, uint*, int>)Slot(item, 6);
                    if (getAttributes(item, folder, &attributes) < 0 || (attributes & folder) == 0) continue;
                    nint name;
                    var display = (delegate* unmanaged<nint, uint, nint*, int>)Slot(item, 5);
                    if (display(item, 0x80058000, &name) < 0) continue;
                    try
                    {
                        if (Marshal.PtrToStringUni(name) is { } path && Path.IsPathFullyQualified(path)) paths.Add(path);
                    }
                    finally { Marshal.FreeCoTaskMem(name); }
                }
                finally { Release(item); }
            }
            return paths.ToArray();
        }
        finally { Release(items); Release(home); }
    }
    internal static bool Recycle(VideoBrowserEntry[] entries, nint owner)
    {
        Guid clsid = new("3ad05575-8857-4850-9277-11b85bdb8e09");
        Guid iid = new("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8");
        Marshal.ThrowExceptionForHR(CoCreateInstance(clsid, 0, 1, iid, out var operation));
        try
        {
            const uint recycleOnDelete = 0x00080000;
            const uint allowUndo = 0x40;
            const uint warnBeforePermanentDelete = 0x4000;
            const uint noConfirmation = 0x10;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, uint, int>)Slot(operation, 5))(operation, recycleOnDelete | allowUndo | warnBeforePermanentDelete | noConfirmation));
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, nint, int>)Slot(operation, 9))(operation, owner));
            foreach (var entry in entries)
            {
                string path = entry.Path;
                var file = new FileInfo(path);
                if (entry.Folder || !file.Exists || file.LastWriteTimeUtc != entry.Modified || file.Length != entry.Size ||
                    file.CreationTimeUtc != entry.Created || new DriveInfo(file.Directory!.Root.FullName).DriveType != DriveType.Fixed)
                    throw new IOException("Cannot safely recycle this selection.");
                nint item = ShellItem(path);
                try { Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, nint, nint, int>)Slot(operation, 18))(operation, item, 0)); }
                finally { Release(item); }
            }
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, int>)Slot(operation, 21))(operation));
            int aborted;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, int*, int>)Slot(operation, 22))(operation, &aborted));
            return aborted == 0;
        }
        finally { Release(operation); }
    }
}
