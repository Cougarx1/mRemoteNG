using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using mRemoteNG.App;
using mRemoteNG.Connection;
using mRemoteNG.Messages;
using mRemoteNG.Resources.Language;
using mRemoteNG.Tools;
using NUnit.Framework;

namespace mRemoteNGTests.Tools;

[TestFixture]
[NonParallelizable]
public class ExternalToolNotificationTests
{
    private sealed class StartProbeTool : ExternalTool
    {
        public int Starts { get; private set; }

        protected override void StartProcess(Process process)
        {
            Starts++;
            // A test failure must never start a real external process.
            throw new InvalidOperationException("Synthetic unrelated start failure.");
        }
    }

    private static IMessage[] StartAndCapture(ExternalTool tool, ConnectionInfo connection)
    {
        List<IMessage> messages = new();
        NotifyCollectionChangedEventHandler handler = (_, args) =>
        {
            if (args.NewItems == null) return;
            messages.AddRange(args.NewItems.Cast<IMessage>());
        };

        Runtime.MessageCollector.CollectionChanged += handler;
        try { tool.Start(connection); }
        finally { Runtime.MessageCollector.CollectionChanged -= handler; }
        return messages.ToArray();
    }

    [Test]
    public void ShellMetacharacterRefusalReachesNotificationsWithoutLaunching()
    {
        const string marker = "host&echo.UNEXPECTED";
        StartProbeTool tool = new()
        {
            FileName = "cmd.exe",
            Arguments = "/d /c echo %USERFIELD%"
        };

        IMessage[] messages = StartAndCapture(tool, new ConnectionInfo { UserField = marker });

        Assert.That(tool.Starts, Is.Zero);
        Assert.That(messages, Has.Length.EqualTo(1));
        Assert.That(messages[0].Class, Is.EqualTo(MessageClass.ErrorMsg));
        Assert.That(messages[0].OnlyLog, Is.False);
        Assert.That(messages[0].Text, Is.EqualTo("ExternalApp.Start() failed." +
            Environment.NewLine + Language.ExternalToolUnsafeShellValue));
        Assert.That(messages[0].Text, Does.Not.Contain(marker));
    }

    [Test]
    public void QuotedExecutableRefusalReachesNotificationsWithoutLaunching()
    {
        StartProbeTool tool = new()
        {
            FileName = "\"cmd.exe\"",
            Arguments = "/d /c echo benign"
        };

        IMessage[] messages = StartAndCapture(tool, new ConnectionInfo());

        Assert.That(tool.Starts, Is.Zero);
        Assert.That(messages, Has.Length.EqualTo(1));
        Assert.That(messages[0].Class, Is.EqualTo(MessageClass.ErrorMsg));
        Assert.That(messages[0].OnlyLog, Is.False);
        Assert.That(messages[0].Text, Is.EqualTo("ExternalApp.Start() failed." +
            Environment.NewLine + Language.ExternalToolQuotedExecutablePath));
    }

    [Test]
    public void UnrelatedStartFailureStaysLogOnly()
    {
        StartProbeTool tool = new()
        {
            FileName = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/d /c exit"
        };

        IMessage[] messages = StartAndCapture(tool, new ConnectionInfo());

        Assert.That(tool.Starts, Is.EqualTo(1));
        Assert.That(messages, Has.Length.EqualTo(1));
        Assert.That(messages[0].OnlyLog, Is.True);
        Assert.That(messages[0].Text, Does.Contain("Synthetic unrelated start failure."));
    }
}
