using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using mRemoteNG.Connection.Protocol.PowerShell;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

public class PowerShellBootstrapTests
{
    private const string ResourceName = "mRemoteNG.Connection.Protocol.PowerShell.PowerShellCredentialBootstrap.ps1";
    private const string ExpectedSha256 = "4F5F17F398137FE927B6129EAA4ADD6BC8C1B65B1C35CA7043F85EEDC763A8F8";
    private const string PowerShellExecutable = @"C:\Program Files\PowerShell\7\pwsh.exe";

    private static byte[] LoadResourceBytes()
    {
        using Stream stream = typeof(ProtocolPowerShell).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new AssertionException("Fixed PowerShell bootstrap resource is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static string LoadScript() => new UTF8Encoding(false, true).GetString(LoadResourceBytes());

    [Test]
    public void BootstrapResourceHasReviewedIdentityAndNoDynamicCredentialSource()
    {
        byte[] rawResource = LoadResourceBytes();
        string script = new UTF8Encoding(false, true).GetString(rawResource);
        string sha = Convert.ToHexString(SHA256.HashData(rawResource));
        string encoded = ProtocolPowerShell.GetVerifiedBootstrap();
        byte[] launchedSource = Convert.FromBase64String(encoded);
        Assert.Multiple(() =>
        {
            Assert.That(sha, Is.EqualTo(ExpectedSha256));
            Assert.That(sha, Is.EqualTo(ProtocolPowerShell.BootstrapSha256));
            Assert.That(launchedSource, Is.EqualTo(Encoding.Unicode.GetBytes(script)));
            Assert.That(encoded.Length, Is.EqualTo(4 * ((launchedSource.Length + 2) / 3)));
            Assert.That(script, Does.Contain("NamedPipeClientStream"));
            Assert.That(script, Does.Contain("PipeOptions]::CurrentUserOnly"));
            Assert.That(script, Does.Contain("LanguageMode -ne 'FullLanguage'"));
            Assert.That(script, Does.Not.Contain("ConvertTo-SecureString"));
            Assert.That(script, Does.Not.Contain("-AsPlainText"));
        });
    }

    [Test]
    public async Task BootstrapRejectsOutOfOrderSyntheticFrameWithoutCredentialTransfer()
    {
        if (!File.Exists(PowerShellExecutable))
            Assert.Ignore("PowerShell 7 is not installed at the application's fixed executable path.");

        string name = "mb02-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var start = new ProcessStartInfo
        {
            FileName = PowerShellExecutable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("-NoProfile"); // Test isolation only; production retains profile loading.
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(LoadScript())));
        start.Environment["MREMOTE_POWERSHELL_PIPE"] = name;
        start.Environment["MREMOTE_POWERSHELL_PARENT_PID"] = Environment.ProcessId.ToString();

        using Process child = Process.Start(start) ?? throw new AssertionException("Synthetic PowerShell child did not start.");
        try
        {
            using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
            await server.WaitForConnectionAsync(deadline.Token);
            byte[] hello = new byte[12];
            await server.ReadExactlyAsync(hello, deadline.Token);
            Assert.That(hello, Is.EqualTo(new byte[] { 77, 66, 48, 50, 2, 1, 0, 0, 0, 0, 0, 0 }));

            // The child expects METADATA (2). MESSAGES (3) is a fatal state error.
            byte[] wrongOrder = { 77, 66, 48, 50, 2, 3, 0, 0, 0, 0, 0, 0 };
            await server.WriteAsync(wrongOrder, deadline.Token);
            await server.FlushAsync(deadline.Token);
            await child.WaitForExitAsync(deadline.Token);

            string output = await child.StandardOutput.ReadToEndAsync(deadline.Token);
            string errors = await child.StandardError.ReadToEndAsync(deadline.Token);
            Assert.Multiple(() =>
            {
                Assert.That(child.ExitCode, Is.EqualTo(72));
                Assert.That(output, Does.Contain("The protected PowerShell credential channel failed."));
                // Redirected Write-Host can also emit a CLIXML information
                // record on stderr; it must still contain only static text.
                Assert.That(string.IsNullOrEmpty(errors) ||
                    errors.Contains("The protected PowerShell credential channel failed.", StringComparison.Ordinal), Is.True);
                Assert.That(output, Does.Not.Contain(name));
                Assert.That(errors, Does.Not.Contain(name));
            });
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }

    [Test]
    public async Task EmptySavedPasswordCanCreateDomainOnlySyntheticCredential()
    {
        if (!File.Exists(PowerShellExecutable))
            Assert.Ignore("PowerShell 7 is not installed at the application's fixed executable path.");

        const string script =
            "$s=[System.Security.SecureString]::new();" +
            "$s.MakeReadOnly();" +
            "$c=[System.Management.Automation.PSCredential]::new('SYNTHETIC\\',$s);" +
            "if($c.UserName -ceq 'SYNTHETIC\\' -and $c.Password.Length -eq 0){exit 0}else{exit 1}";
        var start = new ProcessStartInfo
        {
            FileName = PowerShellExecutable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using Process child = Process.Start(start) ?? throw new AssertionException("Synthetic PowerShell child did not start.");
        using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await child.WaitForExitAsync(deadline.Token);
            Assert.That(child.ExitCode, Is.Zero,
                "A synthetic domain-only username with an empty SecureString must remain constructible.");
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }
}
