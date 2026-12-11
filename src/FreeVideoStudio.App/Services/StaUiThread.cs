using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace FreeVideoStudio.App.Services;

public static class StaUiThread
{
    internal const string Tag = "UISTA_01";

    public static int Run(Func<int> ui)
    {
        if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return ui();

        int result = 0;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { result = ui(); }
            catch (Exception ex)
            {
                RuntimeLog.Fail("RUN UI", $"{Tag}: the UI thread ended with {ex.GetType().Name}; passing it to the caller.");
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            Name = "Avalonia UI (STA)",
            IsBackground = false,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }
}
