using System;
using Xunit;

namespace FreeVideoStudio.App.Tests;

internal static class QaKnownDefect
{
    public const string RunVariable = "FVS_QA_RUN_KNOWN_DEFECTS";

    public static string? SkipReason(int rank, string defect)
        => Environment.GetEnvironmentVariable(RunVariable) == "1" ? null : $"QA #{rank}: {defect}";
}

public sealed class QaKnownDefectFactAttribute : FactAttribute
{
    public QaKnownDefectFactAttribute(int rank, string defect)
    {
        if (QaKnownDefect.SkipReason(rank, defect) is { } reason) Skip = reason;
    }
}

[Xunit.Sdk.XunitTestCaseDiscoverer("Avalonia.Headless.XUnit.AvaloniaUIFactDiscoverer", "Avalonia.Headless.XUnit")]
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class QaKnownDefectAvaloniaFactAttribute : FactAttribute
{
    public QaKnownDefectAvaloniaFactAttribute(int rank, string defect)
    {
        if (QaKnownDefect.SkipReason(rank, defect) is { } reason) Skip = reason;
    }
}
