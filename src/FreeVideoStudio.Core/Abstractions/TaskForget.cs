using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace FreeVideoStudio.Core.Abstractions;

public static class TaskForget
{
    public static void Forget(
        this Task? task,
        string? userMessage = null,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (task is null || task.IsCompletedSuccessfully || task.IsCanceled) return;
        var origin = new Origin(userMessage, $"{Path.GetFileName(file)}:{line} {member}()");
        if (task.IsCompleted)
        {
            Route(task, origin);
            return;
        }
        task.ContinueWith(
            static (t, state) => Route(t, (Origin)state!),
            origin,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public static void Forget(
        this ValueTask task,
        string? userMessage = null,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (task.IsCompletedSuccessfully) return;
        task.AsTask().Forget(userMessage, member, file, line);
    }

    internal static void Route(Task task, Origin origin)
    {
        if (!task.IsFaulted) return;
        Exception? ex = task.Exception?.GetBaseException();
        if (ex is null or OperationCanceledException) return;
        string detail = $"{origin.Where} — {ex.GetType().Name}: {ex.Message}";
        if (string.IsNullOrWhiteSpace(origin.UserMessage)) Faults.Recoverable("BACKGROUND TASK", detail, ex);
        else Faults.Degraded("BACKGROUND TASK", origin.UserMessage!, ex, detail);
    }

    internal sealed record Origin(string? UserMessage, string Where);
}
