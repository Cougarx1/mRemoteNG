using System;
using System.Collections.Generic;
using System.IO;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Tools;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

[TestFixture, NonParallelizable]
public class IntegratedArgumentPreservationTests
{
    private static ExternalTool DirectTool(string template, string value) => new()
    {
        FileName = @"C:\Program Files\Example Tool\tool.exe",
        Arguments = template,
        ConnectionInfo = new ConnectionInfo { UserField = value }
    };

    [TestCase("literal&value")]
    [TestCase("literal^value")]
    [TestCase("two words")]
    [TestCase("comma,+apostrophe's")]
    [TestCase("say\"hello")]
    [TestCase("C:\\trailing\\")]
    [TestCase("-v -X")]
    [TestCase("tab\tvalue")]
    public void IntegratedLiteralSubstitutionRemainsOneUnchangedOperand(string value)
    {
        var start = IntegratedProgram.BuildStartInfo(DirectTool("%USERFIELD%", value));
        Assert.That(start.ArgumentList, Is.EqualTo(new[] { value }));
        Assert.That(start.Arguments, Is.Empty);
        Assert.That(start.UseShellExecute, Is.False);
    }

    [TestCase("%USERFIELD%")]
    [TestCase("%-USERFIELD%")]
    [TestCase("%!USERFIELD%")]
    public void IntegratedDirectTokenModesDoNotSpliceOperandsOrApplyShellEscapes(string token)
    {
        var start = IntegratedProgram.BuildStartInfo(DirectTool("--before " + token + " --after", "a&b ^ -v -X"));
        Assert.That(start.ArgumentList, Is.EqualTo(new[] { "--before", "a&b ^ -v -X", "--after" }));
    }

    private static IEnumerable<TestCaseData> QuotingCases()
    {
        yield return new TestCaseData("\"%USERFIELD%\"", "two words", new[] { "two words" });
        yield return new TestCaseData("--name=\"%USERFIELD%\"", "two words", new[] { "--name=two words" });
        yield return new TestCaseData("prefix\"two words\"suffix", "", new[] { "prefixtwo wordssuffix" });
        yield return new TestCaseData("\"say \\\"hello\\\"\"", "", new[] { "say \"hello\"" });
        yield return new TestCaseData("\"C:\\trailing\\\\\"", "", new[] { "C:\\trailing\\" });
        yield return new TestCaseData("\"a\"\"b\"", "", new[] { "a\"b" });
        yield return new TestCaseData("one\ttwo", "", new[] { "one", "two" });
        yield return new TestCaseData("\"\"", "", new[] { "" });
        yield return new TestCaseData("\"%USERFIELD%\"", "", new[] { "" });
        yield return new TestCaseData("%USERFIELD% --value=%USERFIELD% --end", "", new[] { "--value=", "--end" });
        yield return new TestCaseData("%USERFIELD%\"\"", "", new[] { "" });
        yield return new TestCaseData("\"%USERFIELD%\"", "say\"hello\\", new[] { "say\"hello\\" });
    }

    [TestCaseSource(nameof(QuotingCases))]
    public void IntegratedTemplateQuotingIsParsedBeforeSubstitution(string template, string value, string[] expected)
    {
        var start = IntegratedProgram.BuildStartInfo(DirectTool(template, value));
        Assert.That(start.ArgumentList, Is.EqualTo(expected));
        Assert.That(start.Arguments, Is.Empty);
    }

    [Test]
    public void IntegratedEnvironmentSubstitutionPreservesLiteralData()
    {
        string name = "MREMOTENG_MB04_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, "literal&value with spaces");
        try
        {
            var start = IntegratedProgram.BuildStartInfo(DirectTool("%" + name + "%", ""));
            Assert.That(start.ArgumentList, Is.EqualTo(new[] { "literal&value with spaces" }));
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [TestCase("cmd.exe\nother")]
    [TestCase("cmd\0.exe")]
    [TestCase("cmd\t.exe")]
    [TestCase("\"cmd.exe\"")]
    [TestCase("cmd.exe ")]
    [TestCase("cmd.exe.")]
    public void IntegratedExpandedExecutableIsValidatedBeforeLaunch(string filename)
    {
        var tool = DirectTool("", "");
        tool.FileName = "%DESCRIPTION%";
        tool.ConnectionInfo.Description = filename;
        Assert.Throws<ArgumentException>(() => IntegratedProgram.BuildStartInfo(tool));
    }

    [TestCase("%USERFIELD%", "host&echo.INJECTED")]
    [TestCase("%-USERFIELD%", "host&echo.INJECTED")]
    [TestCase("%USERFIELD%", "literal^value")]
    [TestCase("%USERFIELD%", "a\"&echo.INJECTED&\"")]
    [TestCase("%USERFIELD%", "line\r\necho.INJECTED")]
    [TestCase("%USERFIELD%", "%PATH%")]
    [TestCase("%USERFIELD%", "!value!")]
    public void IntegratedKnownShellTargetsUseR9GuardBeforeAnyLaunch(string token, string value)
    {
        foreach (string target in new[] { "cmd.exe", "cmd", "%ComSpec%", @"C:\fixture.cmd", @"C:\fixture.BAT" })
        {
            var tool = DirectTool("/d /c echo " + token, value);
            tool.FileName = "%DESCRIPTION%";
            tool.ConnectionInfo.Description = target == "%ComSpec%" ? Environment.GetEnvironmentVariable("ComSpec")! : target;
            var error = Assert.Throws<ArgumentException>(() => IntegratedProgram.BuildStartInfo(tool), target);
            Assert.That(error!.Message, Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolUnsafeShellValue));
        }
    }

    [Test]
    public void IntegratedShellStaticSyntaxAndExplicitRawOptOutStayIntentional()
    {
        var tool = DirectTool("/d /c echo %USERFIELD% & echo %!USERFIELD%", "literal-host");
        tool.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var start = IntegratedProgram.BuildStartInfo(tool);
        Assert.That(start.Arguments, Is.EqualTo("/d /c echo literal-host & echo literal-host"));
        Assert.That(start.ArgumentList, Is.Empty);
        Assert.That(start.UseShellExecute, Is.False);
        tool.Arguments = "/d /c echo %!USERFIELD%";
        tool.ConnectionInfo.UserField = "explicit&operator";
        start = IntegratedProgram.BuildStartInfo(tool);
        Assert.That(start.Arguments, Is.EqualTo("/d /c echo explicit&operator"));
    }

    [Test]
    public void IntegratedUnquotedUnknownTokenRetainsLiteralTemplateText()
    {
        var start = IntegratedProgram.BuildStartInfo(DirectTool("--name=%UNKNOWN_MB04_TOKEN%", ""));
        Assert.That(start.ArgumentList, Is.EqualTo(new[] { "--name=%UNKNOWN_MB04_TOKEN%" }));
    }
}
