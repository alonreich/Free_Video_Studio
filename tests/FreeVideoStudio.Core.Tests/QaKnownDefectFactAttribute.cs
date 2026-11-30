using System;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class QaKnownDefectFactAttribute : FactAttribute
{
    public const string RunVariable = "FVS_QA_RUN_KNOWN_DEFECTS";

    public QaKnownDefectFactAttribute(int rank, string defect)
    {
        if (Environment.GetEnvironmentVariable(RunVariable) != "1")
            Skip = $"QA #{rank}: {defect}";
    }
}
