using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace mRemoteNG.Connection.Protocol.PowerShell;

// Connection data is sent only to the exact child started for this attempt.
// The pipe name and parent PID are rendezvous data; neither is a credential.
internal sealed class PowerShellCredentialChannel : IDisposable
{
    internal const int HostLimit = 4096;
    internal const int UserLimit = 8192;
    internal const int MessageLimit = 1024;
    internal const int PasswordLimit = 32768;
    internal const int AggregateLimit = 65536;
    internal const byte Hello = 1;
    internal const byte Metadata = 2;
    internal const byte Messages = 3;
    internal const byte Password = 4;
    internal const byte Ack = 5;

    private const uint PipeAccessDuplex = 3;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeRejectRemoteClients = 8;
    private const uint DuplicateSameAccess = 2;
    private const uint WaitTimeout = 0x102;
    private const uint WaitObject0 = 0;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly TimeSpan HelloDeadline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReceiptDeadline = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly NamedPipeServerStream? _pipe;
    private SafeProcessHandle? _child;
    private uint _childPid;
    private bool _disposed;

    internal string Name { get; }
    internal bool HasHeldChild
    {
        get { lock (_gate) return _child is { IsInvalid: false, IsClosed: false }; }
    }

    internal PowerShellCredentialChannel(bool createPipe = true)
    {
        Name = "mb02-" + Guid.NewGuid().ToString("N");
        if (!createPipe) return; // Local mode still owns a held child handle.
        SafePipeHandle handle = CreateFirstPipe(Name);
        try { _pipe = new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
        catch { handle.Dispose(); throw; }
    }

    internal void HoldChild(Process process)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_child != null) throw new InvalidOperationException("PowerShell child is already held.");
            int pid = process.Id;
            if (pid <= 0 || process.HasExited) throw new InvalidOperationException("PowerShell child exited before channel setup.");
            IntPtr self = GetCurrentProcess();
            if (!DuplicateHandle(self, process.Handle, self, out SafeProcessHandle duplicate,
                    0, false, DuplicateSameAccess))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            uint heldPid = GetProcessId(duplicate);
            if (heldPid != (uint)pid || WaitForSingleObject(duplicate, 0) != WaitTimeout)
            {
                duplicate.Dispose();
                throw new InvalidOperationException("PowerShell child ownership could not be verified.");
            }
            _child = duplicate;
            _childPid = heldPid;
        }
    }

    internal async Task TransferAsync(PowerShellConnectionPayload payload, DateTime childStartUtc,
        CancellationToken cancellation)
    {
        NamedPipeServerStream pipe = _pipe ?? throw new InvalidOperationException("Local PowerShell has no credential pipe.");
        SafeProcessHandle child;
        uint childPid;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            child = _child ?? throw new InvalidOperationException("PowerShell child is not held.");
            childPid = _childPid;
        }

        byte[]? metadata = null, messages = null, password = null;
        try
        {
            using (var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                TimeSpan remaining = HelloDeadline - (DateTime.UtcNow - childStartUtc);
                if (remaining <= TimeSpan.Zero)
                    throw new TimeoutException("PowerShell child did not complete channel hello.");
                helloTimeout.CancelAfter(remaining);
                await pipe.WaitForConnectionAsync(helloTimeout.Token).ConfigureAwait(false);
                // A same-user wrong process may connect first. Reject it once
                // and never re-listen; no credential data has been sent.
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peerPid) ||
                    peerPid != childPid || GetProcessId(child) != childPid ||
                    WaitForSingleObject(child, 0) != WaitTimeout)
                    throw new InvalidDataException("PowerShell channel peer was rejected.");
                await RequireFrameAsync(pipe, Hello, helloTimeout.Token).ConfigureAwait(false);
            }

            // Create the transient UTF-16LE credential bytes only after the
            // exact live child has been admitted and sent its valid HELLO.
            metadata = EncodeMetadata(payload.Host, payload.User);
            messages = EncodeMessages(payload.Messages);
            password = EncodePassword(payload.Password);
            if (metadata.Length + messages.Length + password.Length > AggregateLimit)
                throw new InvalidDataException("PowerShell channel aggregate limit exceeded.");
            using (var receiptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                receiptTimeout.CancelAfter(ReceiptDeadline);
                await WriteFrameAsync(pipe, Metadata, metadata, receiptTimeout.Token).ConfigureAwait(false);
                await WriteFrameAsync(pipe, Messages, messages, receiptTimeout.Token).ConfigureAwait(false);
                await WriteFrameAsync(pipe, Password, password, receiptTimeout.Token).ConfigureAwait(false);
                await RequireFrameAsync(pipe, Ack, receiptTimeout.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            if (metadata != null) CryptographicOperations.ZeroMemory(metadata);
            if (messages != null) CryptographicOperations.ZeroMemory(messages);
            if (password != null) CryptographicOperations.ZeroMemory(password);
            pipe.Dispose();
        }
    }

    internal static byte[] EncodeMetadata(string host, string user)
    {
        byte[] hostBytes = EncodeStrict(host, HostLimit);
        byte[]? userBytes = null;
        try
        {
            userBytes = EncodeStrict(user, UserLimit);
            byte[] frame = new byte[10 + hostBytes.Length + userBytes.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(0, 4), (uint)hostBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), (uint)userBytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8, 2), 3);
            hostBytes.CopyTo(frame, 10);
            userBytes.CopyTo(frame, 10 + hostBytes.Length);
            return frame;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hostBytes);
            if (userBytes != null) CryptographicOperations.ZeroMemory(userBytes);
        }
    }

    internal static byte[] EncodeMessages(string[] source)
    {
        if (source.Length != 4) throw new ArgumentException("Four PowerShell messages are required.");
        byte[][] encoded = new byte[4][];
        try
        {
            for (int i = 0; i < 4; i++)
                encoded[i] = EncodeStrict(source[i], MessageLimit, rejectControls: true);
            byte[] frame = new byte[16 + encoded.Sum(value => value.Length)];
            int offset = 16;
            for (int i = 0; i < 4; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(i * 4, 4), (uint)encoded[i].Length);
                encoded[i].CopyTo(frame, offset);
                offset += encoded[i].Length;
            }
            return frame;
        }
        finally { foreach (byte[]? value in encoded) if (value != null) CryptographicOperations.ZeroMemory(value); }
    }

    internal static void ValidatePayload(PowerShellConnectionPayload payload)
    {
        byte[]? metadata = null, messages = null, password = null;
        try
        {
            metadata = EncodeMetadata(payload.Host, payload.User);
            messages = EncodeMessages(payload.Messages);
            password = EncodePassword(payload.Password);
            if (metadata.Length + messages.Length + password.Length > AggregateLimit)
                throw new InvalidDataException("PowerShell channel aggregate limit exceeded.");
        }
        finally
        {
            if (metadata != null) CryptographicOperations.ZeroMemory(metadata);
            if (messages != null) CryptographicOperations.ZeroMemory(messages);
            if (password != null) CryptographicOperations.ZeroMemory(password);
        }
    }

    internal static byte[] EncodePassword(string value)
    {
        value ??= string.Empty;
        if (value.Length > PasswordLimit / 2)
            throw new InvalidDataException("PowerShell password exceeds channel limit.");
        byte[] result = new byte[value.Length * 2];
        for (int i = 0; i < value.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(i * 2, 2), value[i]);
        return result;
    }

    private static byte[] EncodeStrict(string? value, int limit, bool rejectControls = false)
    {
        value ??= string.Empty;
        if (value.IndexOf('\0') >= 0 || (rejectControls && value.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n'))))
            throw new InvalidDataException("PowerShell channel text contains a prohibited character.");
        try
        {
            byte[] encoded = StrictUtf8.GetBytes(value);
            if (encoded.Length > limit)
            {
                CryptographicOperations.ZeroMemory(encoded);
                throw new InvalidDataException("PowerShell channel text exceeds limit.");
            }
            return encoded;
        }
        catch (EncoderFallbackException)
        {
            throw new InvalidDataException("PowerShell channel text contains invalid UTF-16.");
        }
    }

    internal static async Task WriteFrameAsync(Stream stream, byte type, byte[] payload, CancellationToken cancellation)
    {
        if (type is not (Metadata or Messages or Password) || payload.Length > AggregateLimit)
            throw new InvalidDataException("Invalid PowerShell channel frame.");
        byte[] header = new byte[12];
        "MB02"u8.CopyTo(header);
        header[4] = 2;
        header[5] = type;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), payload.Length);
        await stream.WriteAsync(header, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
    }

    private static async Task RequireFrameAsync(Stream stream, byte expected, CancellationToken cancellation)
    {
        byte[] header = new byte[12];
        await stream.ReadExactlyAsync(header, cancellation).ConfigureAwait(false);
        if (!header.AsSpan(0, 4).SequenceEqual("MB02"u8) || header[4] != 2 ||
            header[5] != expected || header[6] != 0 || header[7] != 0 ||
            BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4)) != 0)
            throw new InvalidDataException("Invalid PowerShell channel receipt.");
    }

    internal bool StopChild()
    {
        lock (_gate)
        {
            SafeProcessHandle? child = _child;
            if (child == null) return true;
            _child = null;
            try
            {
                if (child.IsInvalid || child.IsClosed) return false;
                uint wait = WaitForSingleObject(child, 0);
                if (wait == WaitTimeout)
                {
                    TerminateProcess(child, 1);
                    wait = WaitForSingleObject(child, 2000);
                }
                return wait == WaitObject0;
            }
            finally { child.Dispose(); }
        }
    }

    internal bool TryGetExitCode(out uint exitCode)
    {
        lock (_gate)
        {
            exitCode = 0;
            return _child is { IsInvalid: false, IsClosed: false } child &&
                GetExitCodeProcess(child, out exitCode);
        }
    }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; }
        _pipe?.Dispose();
        StopChild();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal uint Length;
        internal IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] internal bool InheritHandle;
    }

    private static SafePipeHandle CreateFirstPipe(string name)
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ??
            throw new InvalidOperationException("PowerShell channel owner is unavailable.");
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor($"D:P(A;;GA;;;{sid})", 1,
                out IntPtr descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = (uint)Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = false
            };
            SafePipeHandle handle = CreateNamedPipe(@"\\.\pipe\" + name,
                PipeAccessDuplex | FileFlagFirstPipeInstance | FileFlagOverlapped,
                PipeRejectRemoteClients, 1, 4096, 4096, 1000, ref attributes);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }
            return handle;
        }
        finally { LocalFree(descriptor); }
    }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint revision, out IntPtr descriptor, out uint size);
    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outBufferSize, uint inBufferSize, uint defaultTimeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess,
        out SafeProcessHandle targetHandle, uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint options);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}

internal sealed record PowerShellConnectionPayload(string Host, string User, string Password, string[] Messages);
