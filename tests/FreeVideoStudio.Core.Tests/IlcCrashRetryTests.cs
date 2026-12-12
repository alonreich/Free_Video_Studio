using FvsBuild;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class IlcCrashRetryTests
{
    [Theory]
    [InlineData("ILC: error IL1013: Unhandled exception while scanning: System.NullReferenceException at System.Xml.XPath.XNodeNavigator.MoveToFirstAttribute()")]
    [InlineData("Unhandled exception. ILCompiler.NativeAotFatalErrorException: Fatal error")]
    [InlineData("ILCompiler.CodeGenerationFailedException: Code generation failed for method '[S.P.CoreLib]System.Xml.Foo.Bar()'")]
    public void TheKnownIlcInternalCrashIsRetried(string line)
        => Assert.True(Staging.IsIlcInternalCrash(line));

    [Theory]
    [InlineData("LINK : fatal error LNK1181: cannot open input file 'missing.obj'")]
    [InlineData("libSkiaSharp.lib(x.obj) : error LNK2001: unresolved external symbol sk_canvas_draw")]
    [InlineData("error MSB3073: The command \"link.exe @link.rsp\" exited with code 1120.")]
    [InlineData("Program.cs(10,5): error CS0103: The name 'x' does not exist in the current context")]
    [InlineData("ILC : Trim analysis error IL2026: Foo.Bar(): Using member 'Baz' which has 'RequiresUnreferencedCodeAttribute'")]
    [InlineData("ILC : AOT analysis error IL3050: Foo.Bar(): Using member 'Baz' which has 'RequiresDynamicCodeAttribute'")]
    public void UnrelatedCompilerAndLinkerFailuresAreNotRetried(string line)
        => Assert.False(Staging.IsIlcInternalCrash(line));
}
