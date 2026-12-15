using mRemoteNG.App;
using mRemoteNG.Connection;
using System;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Tools;
using mRemoteNG.Tools.CustomCollections;
using mRemoteNG.UI.Window;
using NUnit.Framework;
using WeifenLuo.WinFormsUI.Docking;

namespace mRemoteNGTests.Connection.Protocol;

public class IntegratedProgramTests
{
    private readonly ExternalTool _extTool = new()
    {
        DisplayName = "notepad",
        FileName = @"%windir%\system32\notepad.exe",
        Arguments = "",
        TryIntegrate = true
    };


    [TestCase("\"cmd.exe\"")]
    [TestCase("cmd.exe\"")]
    [TestCase("\"cmd.exe")]
    [TestCase("cmd\".exe")]
    [TestCase("\"C:\\Program Files\\Example Tool\\tool.exe\"")]
    public void IntegratedExecutableQuotesAreRejectedBeforeStart(string fileName)
    {
        var tool = new ExternalTool { FileName = fileName };
        var error = Assert.Throws<ArgumentException>(() => IntegratedProgram.BuildStartInfo(tool));
        Assert.That(error!.Message, Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolQuotedExecutablePath));
    }

    [TestCase("%DESCRIPTION%")]
    [TestCase("%!DESCRIPTION%")]
    public void IntegratedExecutableQuotesIntroducedBySubstitutionAreRejected(string template)
    {
        var tool = new ExternalTool { FileName = template,
            ConnectionInfo = new ConnectionInfo { Description = "\"cmd.exe\"" } };
        var error = Assert.Throws<ArgumentException>(() => IntegratedProgram.BuildStartInfo(tool));
        Assert.That(error!.Message, Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolQuotedExecutablePath));
    }

    [TestCase(" cmd.exe")]
    [TestCase("cmd.exe ")]
    [TestCase("\u00A0cmd.exe")]
    [TestCase("cmd.exe\u3000")]
    [TestCase("cmd.exe.")]
    public void IntegratedExecutableBoundaryAmbiguityIsRejectedBeforeStart(string fileName)
    {
        var tool = new ExternalTool { FileName = fileName };
        var error = Assert.Throws<ArgumentException>(() => IntegratedProgram.BuildStartInfo(tool));
        Assert.That(error!.Message, Is.EqualTo(mRemoteNG.Resources.Language.Language.ExternalToolAmbiguousExecutablePath));
    }

    [Test]
    public void IntegratedExecutablePreservesInternalSpacesAndLiteralOperands()
    {
        const string fileName = @"C:\Program Files\Example Tool\tool.exe";
        var tool = new ExternalTool
        {
            FileName = fileName,
            Arguments = "%USERFIELD% /x %!USERFIELD%",
            RunElevated = true,
            WorkingDir = @"C:\Ignored",
            ConnectionInfo = new ConnectionInfo { UserField = "literal&value" }
        };

        var startInfo = IntegratedProgram.BuildStartInfo(tool);
        Assert.That(startInfo.FileName, Is.EqualTo(fileName));
        Assert.That(startInfo.Arguments, Is.Empty);
        Assert.That(startInfo.ArgumentList, Is.EqualTo(new[] { "literal&value", "/x", "literal&value" }));
        Assert.That(startInfo.UseShellExecute, Is.False);
        Assert.That(startInfo.WorkingDirectory, Is.Empty);
    }

    [Test]
    public void IntegratedExecutableValidSubstitutionUsesFinalFilename()
    {
        var tool = new ExternalTool { FileName = "%DESCRIPTION%",
            ConnectionInfo = new ConnectionInfo { Description = "ordinary.exe" } };
        var startInfo = IntegratedProgram.BuildStartInfo(tool);
        Assert.That(startInfo.FileName, Is.EqualTo("ordinary.exe"));
    }

    [Test]
    public void CanStartExternalApp()
    {
        SetExternalToolList(_extTool);
        var sut = new IntegratedProgram();
        sut.InterfaceControl = BuildInterfaceControl("notepad", sut);
        sut.Initialize();
        var appStarted = sut.Connect();
        sut.Disconnect();
        Assert.That(appStarted);
    }

    [Test]
    public void ConnectingToExternalAppThatDoesntExistDoesNothing()
    {
        SetExternalToolList(_extTool);
        var sut = new IntegratedProgram();
        sut.InterfaceControl = BuildInterfaceControl("doesntExist", sut);
        var appInitialized = sut.Initialize();
        Assert.That(appInitialized, Is.False);
    }

    private void SetExternalToolList(ExternalTool externalTool)
    {
        Runtime.ExternalToolsService.ExternalTools = new FullyObservableCollection<ExternalTool> { externalTool };
    }

    private InterfaceControl BuildInterfaceControl(string extAppName, ProtocolBase sut)
    {
        var connectionWindow = new ConnectionWindow(new DockContent());
        var connectionInfo = new ConnectionInfo { ExtApp = extAppName, Protocol = ProtocolType.IntApp };
        return new InterfaceControl(connectionWindow, sut, connectionInfo);
    }
}
