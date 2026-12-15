using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using mRemoteNG.Connection;
using mRemoteNG.Tools;
using NUnit.Framework;

namespace mRemoteNGTests.Tools;

[TestFixture]
public class ExternalToolShellTests
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static string[] DecodeWindowsArguments(string arguments)
    {
        IntPtr native = CommandLineToArgvW("test.exe " + arguments, out int count);
        if (native == IntPtr.Zero) throw new InvalidOperationException("CommandLineToArgvW failed.");
        try
        {
            var values = new string[count - 1];
            for (int index = 1; index < count; index++)
                values[index - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(native, index * IntPtr.Size)) ?? "";
            return values;
        }
        finally { LocalFree(native); }
    }

    private sealed class RecordingTool : ExternalTool
    {
        public int Starts { get; private set; }
        public string Output { get; private set; } = "";
        public bool SuppressStart { get; set; }
        protected override void StartProcess(Process process)
        {
            Starts++;
            // Rejection tests must never start a process if validation regresses.
            if (SuppressStart) return;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            base.StartProcess(process);
            Output = process.StandardOutput.ReadToEnd();
            Assert.That(process.WaitForExit(10000), Is.True);
            Assert.That(process.ExitCode, Is.Zero, process.StandardError.ReadToEnd());
        }
    }

    private static void Launch(ExternalTool tool) => typeof(ExternalTool)
        .GetMethod("StartExternalProcess", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(tool, null);

    private static void Configure(ExternalTool tool, Process process, ConnectionInfo connection) => typeof(ExternalTool)
        .GetMethod("SetProcessProperties", BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(tool, new object[] { process, connection });

    [Test]
    public void CommandShellRunsSafeSubstitutionThroughProductionLaunch()
    {
        var tool = new RecordingTool { FileName = "cmd.exe", Arguments = "/d /c echo %USERFIELD%",
            ConnectionInfo = new ConnectionInfo { UserField = "literal-host" } };
        Launch(tool);
        Assert.That(tool.Starts, Is.EqualTo(1));
        Assert.That(tool.Output.Trim(), Is.EqualTo("literal-host"));
        TestContext.Out.WriteLine("cmd.exe production launch: " + tool.Output.Trim());
    }

    [TestCase("host&echo.INJECTED")]
    [TestCase("a\"&echo.INJECTED&\"")]
    [TestCase("x|echo.INJECTED")]
    [TestCase("%PATH%")]
    [TestCase("!x!")]
    [TestCase("^")]
    [TestCase("()")]
    [TestCase("line\r\necho.INJECTED")]
    public void ShellTargetsRefuseUnsafeValuesBeforeStartingAnyProcess(string value)
    {
        string batch = Path.Combine(Path.GetTempPath(), "mremoteng-audit-" + Guid.NewGuid().ToString("N") + ".cmd");
        File.WriteAllText(batch, "@echo %1\r\n");
        try
        {
            string systemCmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            foreach (var target in new[] { "cmd.exe", "cmd", "%ComSpec%", batch, Path.ChangeExtension(batch, null), "wrapper.BAT",
                systemCmd + ".", systemCmd + " ", batch + ".", batch + " ", "cmd.exe.", "cmd.exe ",
                systemCmd + "\u00A0", systemCmd + "\u2002", systemCmd + "\u3000",
                batch + "\u00A0", batch + "\u3000", " cmd.exe", " cmd", "\u00A0cmd.exe",
                systemCmd + ". \u00A0", batch + ". \u00A0" })
            {
                var tool = new RecordingTool { FileName = target, Arguments = "/d /c echo %USERFIELD%",
                    ConnectionInfo = new ConnectionInfo { UserField = value } };
                var error = Assert.Throws<TargetInvocationException>(() => Launch(tool));
                Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
                Assert.That(tool.Starts, Is.Zero, target);
                Assert.That(tool.Output, Is.Empty);
                TestContext.Out.WriteLine($"Refused shell target <{VisibleTarget(target)}> before Process.Start.");
            }
        }
        finally { File.Delete(batch); }
    }

    [TestCase(". \u00A0", false)]
    [TestCase(". \u00A0", true)]
    [TestCase(".", false)]
    [TestCase(" ", false)]
    [TestCase(". ", false)]
    [TestCase(".", true)]
    [TestCase(" ", true)]
    [TestCase(". ", true)]
    public void AmbiguousExecutableSpellingsAreRefusedEvenWithSafeValues(string suffix, bool elevated)
    {
        string batch = Path.Combine(Path.GetTempPath(), "mremoteng-r1-" + Guid.NewGuid().ToString("N") + ".cmd");
        File.WriteAllText(batch, "@echo %1\r\n");
        try
        {
            foreach (var target in new[] { Path.Combine(Environment.SystemDirectory, "cmd.exe") + suffix,
                "cmd.exe" + suffix, batch + suffix, "ordinary.exe" + suffix })
            {
                var tool = new RecordingTool { FileName = target, Arguments = "/d /c echo %USERFIELD%",
                    RunElevated = elevated, ConnectionInfo = new ConnectionInfo { UserField = "literal-host" } };
                var error = Assert.Throws<TargetInvocationException>(() => Launch(tool));
                Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
                Assert.That(error.InnerException!.Message,
                    Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolAmbiguousExecutablePath));
                Assert.That(tool.Starts, Is.Zero);
                Assert.That(tool.Output, Is.Empty);
                TestContext.Out.WriteLine($"Refused ambiguous target <{VisibleTarget(target)}>, elevated={elevated}, starts={tool.Starts}.");
            }
        }
        finally { File.Delete(batch); }
    }

    [TestCase("literal-host", false)]
    [TestCase("literal-host", true)]
    [TestCase("host&echo.INJECTED", false)]
    [TestCase("host&echo.INJECTED", true)]
    [TestCase("a\"&echo.INJECTED&\"", false)]
    [TestCase("a\"&echo.INJECTED&\"", true)]
    [TestCase("x|echo.INJECTED", false)]
    [TestCase("x|echo.INJECTED", true)]
    [TestCase("%PATH%", false)]
    [TestCase("%PATH%", true)]
    [TestCase("!x!", false)]
    [TestCase("!x!", true)]
    [TestCase("^", false)]
    [TestCase("^", true)]
    [TestCase("()", false)]
    [TestCase("()", true)]
    [TestCase("line\r\necho.INJECTED", false)]
    [TestCase("line\r\necho.INJECTED", true)]
    public void QuotedExecutableSpellingsAreRefusedBeforeStart(string value, bool elevated)
    {
        string batch = Path.Combine(Path.GetTempPath(), "mremoteng-r9-" + Guid.NewGuid().ToString("N") + ".cmd");
        string bat = Path.ChangeExtension(batch, ".bat");
        File.WriteAllText(batch, "@echo %1\r\n");
        File.WriteAllText(bat, "@echo %1\r\n");
        try
        {
            string systemCmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            foreach (var target in new[] { "\"" + systemCmd + "\"", "\"cmd.exe\"", "\"cmd\"",
                "\"" + batch + "\"", "\"" + bat + "\"", systemCmd + "\"", "\"" + systemCmd,
                "cmd.exe\" \"x", "\"\"cmd.exe\"\"", "\"ordinary.exe\"",
                "\"C:\\Program Files\\Example Tool\\tool.exe\"", "\"cmd.exe \"", "\"cmd.exe.\"",
                "\" cmd.exe\"", "\"%ComSpec%\"" })
            {
                var tool = new RecordingTool { FileName = target, RunElevated = elevated, SuppressStart = true,
                    Arguments = "/d /c echo %USERFIELD%", ConnectionInfo = new ConnectionInfo { UserField = value } };
                var error = Assert.Throws<TargetInvocationException>(() => Launch(tool));
                Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
                Assert.That(error.InnerException!.Message,
                    Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolQuotedExecutablePath));
                Assert.That(tool.Starts, Is.Zero);
                Assert.That(tool.Output, Is.Empty);
                TestContext.Out.WriteLine($"Refused quoted target <{VisibleTarget(target)}>, elevated={elevated}, starts={tool.Starts}.");
            }
        }
        finally { File.Delete(batch); File.Delete(bat); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void QuotesIntroducedByFilenameSubstitutionAreRefused(bool elevated)
    {
        string variable = "MREMOTENG_R9_" + Guid.NewGuid().ToString("N");
        var original = Environment.GetEnvironmentVariable(variable);
        string quotedCmd = "\"" + Path.Combine(Environment.SystemDirectory, "cmd.exe") + "\"";
        Environment.SetEnvironmentVariable(variable, quotedCmd);
        try
        {
            foreach (string template in new[] { "%DESCRIPTION%", "%!DESCRIPTION%", "%-DESCRIPTION%",
                "%" + variable + "%", "\\%" + variable + "\\%" })
            {
                var tool = new RecordingTool { FileName = template, RunElevated = elevated, SuppressStart = true,
                    Arguments = "/d /c echo %USERFIELD%", ConnectionInfo = new ConnectionInfo
                    { Description = quotedCmd, UserField = "host&echo.INJECTED" } };
                var error = Assert.Throws<TargetInvocationException>(() => Launch(tool));
                Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
                Assert.That(error.InnerException!.Message,
                    Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolQuotedExecutablePath));
                Assert.That(tool.Starts, Is.Zero);
                Assert.That(tool.Output, Is.Empty);
                TestContext.Out.WriteLine($"Refused expanded filename from <{template}>, elevated={elevated}, starts={tool.Starts}.");
            }
        }
        finally { Environment.SetEnvironmentVariable(variable, original); }
    }

    private static string VisibleTarget(string target) => string.Concat(target.Select(c =>
        char.IsWhiteSpace(c) ? $"\\u{(int)c:X4}" : c.ToString()));

    private static IEnumerable<TestCaseData> BoundaryWhitespaceCases()
    {
        // Exercise the complete runtime whitespace set, including Unicode spaces,
        // separators and controls, rather than just the reported examples.
        for (int value = char.MinValue; value <= char.MaxValue; value++)
        {
            char whitespace = (char)value;
            if (!char.IsWhiteSpace(whitespace)) continue;
            foreach (bool leading in new[] { true, false })
            foreach (bool elevated in new[] { true, false })
                yield return new TestCaseData(whitespace, leading, elevated).SetName(
                    $"BoundaryWhitespace_U{value:X4}_{(leading ? "Leading" : "Trailing")}_{(elevated ? "Elevated" : "Normal")}");
        }
    }

    [TestCaseSource(nameof(BoundaryWhitespaceCases))]
    public void BoundaryWhitespaceIsRefusedWithSafeValues(char whitespace, bool leading, bool elevated)
    {
        string batch = Path.Combine(Path.GetTempPath(), "mremoteng-r1b-" + Guid.NewGuid().ToString("N") + ".cmd");
        File.WriteAllText(batch, "@echo %1\r\n");
        try
        {
            foreach (var cleanTarget in new[] { Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "cmd.exe", "cmd", batch, "ordinary.exe" })
            {
                string target = leading ? whitespace + cleanTarget : cleanTarget + whitespace;
                var tool = new RecordingTool { FileName = target, RunElevated = elevated,
                    Arguments = "/d /c echo %USERFIELD%", ConnectionInfo = new ConnectionInfo { UserField = "literal-host" } };
                var error = Assert.Throws<TargetInvocationException>(() => Launch(tool));
                Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
                Assert.That(error.InnerException!.Message,
                    Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolAmbiguousExecutablePath));
                Assert.That(tool.Starts, Is.Zero);
                Assert.That(tool.Output, Is.Empty);
                TestContext.Out.WriteLine($"Refused <{VisibleTarget(target)}>, elevated={elevated}, starts={tool.Starts}.");
            }
        }
        finally { File.Delete(batch); }
    }

    [Test]
    public void InternalWhitespaceInExecutablePathIsPreserved()
    {
        const string target = @"C:\Program Files\Example Tool\tool.exe";
        using var process = new Process();
        Configure(new ExternalTool { FileName = target, Arguments = "%USERFIELD%" }, process,
            new ConnectionInfo { UserField = "literal value" });
        Assert.That(process.StartInfo.FileName, Is.EqualTo(target));
        Assert.That(process.StartInfo.ArgumentList, Is.EqualTo(new[] { "literal value" }));
    }

    [Test]
    public void MissingShellSubstitutionFailsClosedWithStaticError()
    {
        var tool = new RecordingTool { FileName = "cmd.exe", Arguments = "/d /c echo %DESCRIPTION%",
            ConnectionInfo = new ConnectionInfo { Description = null } };
        var error = Assert.Throws<TargetInvocationException>(() => Launch(tool));
        Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
        Assert.That(error.InnerException!.Message,
            Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolMissingShellValue));
        Assert.That(tool.Starts, Is.Zero);
        Assert.That(tool.Output, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MinusPrefixKeepsShellProtection(bool elevated)
    {
        using var process = new Process();
        var tool = new ExternalTool { FileName = "cmd.exe", Arguments = "/c echo %-USERFIELD%", RunElevated = elevated };
        var error = Assert.Throws<TargetInvocationException>(() => Configure(tool, process,
            new ConnectionInfo { UserField = "host&echo.INJECTED" }));
        Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
    }

    [Test]
    public void ExplicitExclamationOptOutRemainsRaw()
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "cmd.exe", Arguments = "/c echo %!USERFIELD%" }, process,
            new ConnectionInfo { UserField = "explicit&operator" });
        Assert.That(process.StartInfo.ArgumentList[2], Is.EqualTo("explicit&operator"));
    }

    [Test]
    public void ElevatedOrdinaryExecutablePreservesLiteralPunctuation()
    {
        using var process = new Process();
        var connection = new ConnectionInfo { UserField = "value&other" };
        Configure(new ExternalTool { FileName = "test.exe", Arguments = "%USERFIELD%", RunElevated = true }, process, connection);
        Assert.That(process.StartInfo.UseShellExecute, Is.True);
        Assert.That(process.StartInfo.Verb, Is.EqualTo("runas"));
        Assert.That(DecodeWindowsArguments(process.StartInfo.Arguments), Is.EqualTo(new[] { "value&other" }));
        Assert.That(process.StartInfo.Arguments, Does.Not.Contain("^&"));
    }

    [Test]
    public void ElevatedOrdinaryExecutablePreservesRawSimpleOperandSpelling()
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "test.exe",
            Arguments = "/select,x --end %USERFIELD%", RunElevated = true },
            process, new ConnectionInfo { UserField = "plain&literal" });
        Assert.That(process.StartInfo.Arguments, Is.EqualTo("/select,x --end plain&literal"));
        Assert.That(DecodeWindowsArguments(process.StartInfo.Arguments),
            Is.EqualTo(new[] { "/select,x", "--end", "plain&literal" }));
    }

    [Test]
    public void ElevatedOrdinaryExecutableKeepsEmbeddedDoubleQuoteInTemplateOperand()
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "test.exe",
            Arguments = "\"a\"\"b\" --end", RunElevated = true }, process, new ConnectionInfo());
        Assert.That(DecodeWindowsArguments(process.StartInfo.Arguments),
            Is.EqualTo(new[] { "a\"b", "--end" }));
    }

    [TestCase("a -b \"c\"")]
    [TestCase(@"C:\folder\with spaces\")]
    [TestCase("two\twords")]
    [TestCase("%!^<>&|()")]
    public void ElevatedOrdinaryExecutableKeepsSubstitutedValueInOneOperand(string value)
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "test.exe", Arguments = "--value %USERFIELD% --end", RunElevated = true },
            process, new ConnectionInfo { UserField = value });
        Assert.That(DecodeWindowsArguments(process.StartInfo.Arguments),
            Is.EqualTo(new[] { "--value", value, "--end" }));
    }

    [Test]
    public void ElevatedOrdinaryExecutablePreservesTemplateQuotesAndEmptyOperands()
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "test.exe",
            Arguments = "--name=\"two words\" \"\" --data=%!USERFIELD%", RunElevated = true },
            process, new ConnectionInfo { UserField = "say \"hello\"" });
        Assert.That(DecodeWindowsArguments(process.StartInfo.Arguments),
            Is.EqualTo(new[] { "--name=two words", "", "--data=say \"hello\"" }));
    }

    [Test]
    public void ElevatedOrdinaryExecutableOmitsEmptyVariableOnlyOperand()
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "test.exe",
            Arguments = "%USERFIELD% --value=%USERFIELD% \"\"", RunElevated = true },
            process, new ConnectionInfo { UserField = "" });
        Assert.That(DecodeWindowsArguments(process.StartInfo.Arguments),
            Is.EqualTo(new[] { "--value=", "" }));
    }

    [Test]
    public void ElevatedShellTargetRejectsUnsafeSubstitutionBeforeArgumentConstruction()
    {
        using var process = new Process();
        var error = Assert.Throws<TargetInvocationException>(() => Configure(
            new ExternalTool { FileName = "cmd.exe", Arguments = "/d /c echo %USERFIELD%", RunElevated = true },
            process, new ConnectionInfo { UserField = "host&echo.INJECTED" }));
        Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
        Assert.That(error.InnerException!.Message,
            Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolUnsafeShellValue));
        Assert.That(process.StartInfo.Arguments, Is.Empty);
    }

    [TestCase("cmd.exe")]
    [TestCase("test.bat")]
    public void ElevatedShellTargetKeepsSafeSubstitution(string target)
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = target,
            Arguments = "safe=%USERFIELD%", RunElevated = true },
            process, new ConnectionInfo { UserField = "safe-value" });
        Assert.That(process.StartInfo.Arguments, Is.EqualTo("safe=safe-value"));
        Assert.That(process.StartInfo.UseShellExecute, Is.True);
        Assert.That(process.StartInfo.Verb, Is.EqualTo("runas"));
    }

    [TestCase("cmd.exe")]
    [TestCase("test.bat")]
    public void ElevatedShellTargetRetainsExplicitRawOptOut(string target)
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = target,
            Arguments = "safe=%!USERFIELD%", RunElevated = true },
            process, new ConnectionInfo { UserField = "explicit&operator" });
        Assert.That(process.StartInfo.Arguments, Is.EqualTo("safe=explicit&operator"));
    }

    [Test]
    public void ElevatedOrdinaryExecutableRejectsNullInSubstitution()
    {
        using var process = new Process();
        var error = Assert.Throws<TargetInvocationException>(() => Configure(
            new ExternalTool { FileName = "test.exe", Arguments = "%USERFIELD%", RunElevated = true },
            process, new ConnectionInfo { UserField = "value\0suffix" }));
        Assert.That(error!.InnerException, Is.TypeOf<ArgumentException>());
        Assert.That(error.InnerException!.Message,
            Is.EqualTo("External tool argument contains a null character."));
    }

    [Test]
    public void EmptyVariableTokenIsOmittedButLiteralPrefixRemains()
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "test.exe", Arguments = "%USERFIELD% --value=%USERFIELD% --end" }, process,
            new ConnectionInfo { UserField = "" });
        Assert.That(process.StartInfo.ArgumentList, Is.EqualTo(new[] { "--value=", "--end" }));
    }

    [Test]
    public void MultipleSwitchesInAValueRemainOneArgument()
    {
        using var process = new Process();
        Configure(new ExternalTool { FileName = "test.exe", Arguments = "%USERFIELD%" }, process,
            new ConnectionInfo { UserField = "-v -X" });
        Assert.That(process.StartInfo.ArgumentList, Is.EqualTo(new[] { "-v -X" }));
    }
}
