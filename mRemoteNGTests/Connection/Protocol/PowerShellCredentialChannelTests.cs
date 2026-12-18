using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using mRemoteNG.Connection.Protocol.PowerShell;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

public class PowerShellCredentialChannelTests
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [Test]
    public void RemoteLaunchContainsOnlyFixedBootstrapAndNonsecretRendezvous()
    {
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("# static bootstrap"));
        var start = ProtocolPowerShell.BuildStartInfo(false,
            "mb02-0123456789abcdef0123456789abcdef", encoded);
        Assert.Multiple(() =>
        {
            Assert.That(start.FileName, Is.EqualTo(@"C:\Program Files\PowerShell\7\pwsh.exe"));
            Assert.That(start.UseShellExecute, Is.False);
            Assert.That(start.Arguments, Is.Empty);
            Assert.That(start.ArgumentList, Is.EqualTo(new[] { "-NoExit", "-EncodedCommand", encoded }));
            Assert.That(start.Environment["MREMOTE_POWERSHELL_PIPE"], Is.EqualTo("mb02-0123456789abcdef0123456789abcdef"));
            Assert.That(start.Environment["MREMOTE_POWERSHELL_PARENT_PID"], Is.EqualTo(Environment.ProcessId.ToString()));
        });
    }

    [Test]
    public void LocalLaunchRemainsFixedInteractivePowerShell()
    {
        var start = ProtocolPowerShell.BuildStartInfo(true, null, null);
        Assert.That(start.ArgumentList, Is.EqualTo(new[] { "-NoExit" }));
        Assert.That(start.Arguments, Is.Empty);
        Assert.That(start.Environment.ContainsKey("MREMOTE_POWERSHELL_PIPE"), Is.False);
    }

    [Test]
    public void MetadataPreservesRawHostAndUserAsStrictUtf8()
    {
        const string host = " host-例.invalid ";
        const string user = "ACME\\O'Brien & Dana";
        byte[] frame = PowerShellCredentialChannel.EncodeMetadata(host, user);
        int hostBytes = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(0, 4));
        int userBytes = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(4, 4));
        Assert.Multiple(() =>
        {
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(8, 2)), Is.EqualTo(3));
            Assert.That(frame.Length, Is.EqualTo(10 + hostBytes + userBytes));
            Assert.That(StrictUtf8.GetString(frame, 10, hostBytes), Is.EqualTo(host));
            Assert.That(StrictUtf8.GetString(frame, 10 + hostBytes, userBytes), Is.EqualTo(user));
        });
    }

    [TestCase("bad\0host")]
    public void InvalidHostTextIsRejectedBeforeLaunch(string host)
    {
        Assert.Throws<InvalidDataException>(() => PowerShellCredentialChannel.EncodeMetadata(host, "user"));
    }

    [TestCase(0xD800)]
    [TestCase(0xDC00)]
    public void UnpairedHostCodeUnitIsRejectedBeforeLaunch(int codeUnit)
    {
        string host = new string((char)codeUnit, 1);
        Assert.That(host.Length, Is.EqualTo(1));
        Assert.That((int)host[0], Is.EqualTo(codeUnit));
        Assert.Throws<InvalidDataException>(() => PowerShellCredentialChannel.EncodeMetadata(host, "user"));
    }

    [TestCase(0x1F600)]
    [TestCase(0xFFFD)]
    public void ValidUnicodeScalarSurvivesHostMetadataEncoding(int scalar)
    {
        string host = char.ConvertFromUtf32(scalar);
        Assert.That(char.ConvertToUtf32(host, 0), Is.EqualTo(scalar));
        byte[] frame = PowerShellCredentialChannel.EncodeMetadata(host, "user");
        int hostBytes = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(0, 4));
        Assert.That(StrictUtf8.GetString(frame, 10, hostBytes), Is.EqualTo(host));
    }

    [Test]
    public void ExactBoundsRejectRatherThanTruncate()
    {
        Assert.That(PowerShellCredentialChannel.EncodeMetadata(new string('h', 4096), "u").Length,
            Is.EqualTo(4107));
        Assert.Throws<InvalidDataException>(() => PowerShellCredentialChannel.EncodeMetadata(new string('h', 4097), "u"));
        Assert.Throws<InvalidDataException>(() => PowerShellCredentialChannel.EncodeMetadata("h", new string('u', 8193)));
        Assert.Throws<InvalidDataException>(() => PowerShellCredentialChannel.EncodePassword(new string('p', 16385)));
        Assert.Throws<InvalidDataException>(() => PowerShellCredentialChannel.EncodeMessages(
            ["okay", "okay", new string('m', 1025), "okay"]));
    }

    [Test]
    public void EmptyAndUnpairedPasswordCodeUnitsArePreserved()
    {
        Assert.That(PowerShellCredentialChannel.EncodePassword(string.Empty), Is.Empty);
        byte[] result = PowerShellCredentialChannel.EncodePassword("A\ud800");
        Assert.That(result, Is.EqualTo(new byte[] { 65, 0, 0, 216 }));
    }

    [Test]
    public void MessagesRejectControlCharactersAndKeepExactOrder()
    {
        byte[] result = PowerShellCredentialChannel.EncodeMessages(["cancel", "connection", "failed", "attempts"]);
        Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(0, 4)), Is.EqualTo(6));
        Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(4, 4)), Is.EqualTo(10));
        Assert.That(StrictUtf8.GetString(result, 16, 6), Is.EqualTo("cancel"));
        Assert.Throws<InvalidDataException>(() => PowerShellCredentialChannel.EncodeMessages(
            ["okay", "bad\u0001", "okay", "okay"]));
    }

    [Test]
    public async Task FrameHeaderIsTypedVersionedAndLittleEndian()
    {
        using var stream = new MemoryStream();
        await PowerShellCredentialChannel.WriteFrameAsync(stream,
            PowerShellCredentialChannel.Password, new byte[] { 65, 0 }, CancellationToken.None);
        byte[] bytes = stream.ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo(Encoding.ASCII.GetBytes("MB02")));
            Assert.That(bytes[4], Is.EqualTo(2));
            Assert.That(bytes[5], Is.EqualTo(PowerShellCredentialChannel.Password));
            Assert.That(bytes[6], Is.Zero);
            Assert.That(bytes[7], Is.Zero);
            Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4)), Is.EqualTo(2));
            Assert.That(bytes.AsSpan(12).ToArray(), Is.EqualTo(new byte[] { 65, 0 }));
        });
    }

    [Test]
    public void MaximumFieldsRemainWithinAggregateBudget()
    {
        // The configured per-field maxima are below the aggregate ceiling;
        // this checks that the path accepts their exact combined size.
        var payload = new PowerShellConnectionPayload(new string('h', 4096),
            new string('u', 8192), new string('p', 16384),
            [new string('m', 1024), new string('m', 1024), new string('m', 1024), new string('m', 1024)]);
        Assert.DoesNotThrow(() => PowerShellCredentialChannel.ValidatePayload(payload));
    }
}
