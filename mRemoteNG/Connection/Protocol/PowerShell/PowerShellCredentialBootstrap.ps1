# Fixed mRemoteNG PowerShell remoting bootstrap. No connection data is source text.
# The parent transfers fields only after verifying this pipe client is its held child.
# Invoke in child scope so credentials, helper functions and preferences do not
# remain in the -NoExit interactive global scope after Enter-PSSession returns.
& {
if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
    Microsoft.PowerShell.Utility\Write-Host 'PowerShell remoting requires FullLanguage for the protected credential channel.'
    exit 71
}

$ErrorActionPreference = 'Stop'
$pipeName = [System.Environment]::GetEnvironmentVariable('MREMOTE_POWERSHELL_PIPE', 'Process')
$parentPidText = [System.Environment]::GetEnvironmentVariable('MREMOTE_POWERSHELL_PARENT_PID', 'Process')
[System.Environment]::SetEnvironmentVariable('MREMOTE_POWERSHELL_PIPE', $null, 'Process')
[System.Environment]::SetEnvironmentVariable('MREMOTE_POWERSHELL_PARENT_PID', $null, 'Process')

function Read-Exact([System.IO.Stream] $stream, [int] $count) {
    $buffer = [byte[]]::new($count)
    try {
        $offset = 0
        while ($offset -lt $count) {
            $read = $stream.Read($buffer, $offset, $count - $offset)
            if ($read -le 0) { throw 'Incomplete protected channel frame.' }
            $offset += $read
        }
        return ,$buffer
    }
    catch {
        [System.Array]::Clear($buffer, 0, $buffer.Length)
        throw
    }
}

function Read-Frame([System.IO.Stream] $stream, [byte] $expectedId, [int] $maximum) {
    $header = Read-Exact $stream 12
    try {
        if ($header[0] -ne 77 -or $header[1] -ne 66 -or $header[2] -ne 48 -or $header[3] -ne 50 -or
            $header[4] -ne 2 -or $header[5] -ne $expectedId -or $header[6] -ne 0 -or $header[7] -ne 0) {
            throw 'Invalid protected channel frame header.'
        }
        # The supported Windows child process is little endian.
        if (-not [System.BitConverter]::IsLittleEndian) { throw 'Unsupported channel byte order.' }
        $length = [System.BitConverter]::ToInt32($header, 8)
        if ($length -lt 0 -or $length -gt $maximum) { throw 'Protected channel frame exceeds limit.' }
        return ,(Read-Exact $stream $length)
    }
    finally { [System.Array]::Clear($header, 0, $header.Length) }
}

function Write-EmptyFrame([System.IO.Stream] $stream, [byte] $id) {
    $header = [byte[]]::new(12)
    $header[0] = 77; $header[1] = 66; $header[2] = 48; $header[3] = 50
    $header[4] = 2; $header[5] = $id
    try {
        $stream.Write($header, 0, $header.Length)
        $stream.Flush()
    }
    finally { [System.Array]::Clear($header, 0, $header.Length) }
}

function Decode-Text([byte[]] $buffer, [int] $offset, [int] $count, [System.Text.UTF8Encoding] $encoder,
    [bool] $localized = $false) {
    $value = $encoder.GetString($buffer, $offset, $count)
    if ($value.IndexOf([char]0) -ge 0) { throw 'Protected channel text contains NUL.' }
    if ($localized) {
        foreach ($character in $value.ToCharArray()) {
            if ([char]::IsControl($character) -and $character -notin @([char]9, [char]10, [char]13)) {
                throw 'Protected channel message contains a control character.'
            }
        }
    }
    return $value
}

$pipe = $null
$metadata = $null
$messageBytes = $null
$passwordBytes = $null
$securePassword = $null
$remoteHost = $null
$effectiveUser = $null
$localizedMessages = $null
$loginAttempts = 0
$handshakeCompleted = $false
try {
    [uint32] $expectedParentPid = 0
    if ($pipeName -cnotmatch '^mb02-[0-9a-f]{32}$' -or
        -not [uint32]::TryParse($parentPidText, [ref] $expectedParentPid) -or $expectedParentPid -eq 0) {
        throw 'Protected channel rendezvous is invalid.'
    }

    $pipe = [System.IO.Pipes.NamedPipeClientStream]::new('.', $pipeName,
        [System.IO.Pipes.PipeDirection]::InOut,
        [System.IO.Pipes.PipeOptions]::CurrentUserOnly)
    $pipe.Connect(30000)
    Write-EmptyFrame $pipe 1

    $utf8 = [System.Text.UTF8Encoding]::new($false, $true)
    $metadata = Read-Frame $pipe 2 12298
    if ($metadata.Length -lt 10) { throw 'Protected channel metadata is truncated.' }
    $hostLength = [System.BitConverter]::ToUInt32($metadata, 0)
    $userLength = [System.BitConverter]::ToUInt32($metadata, 4)
    $loginAttempts = [System.BitConverter]::ToUInt16($metadata, 8)
    if ($hostLength -gt 4096 -or $userLength -gt 8192 -or $loginAttempts -ne 3 -or
        $metadata.Length -ne (10 + [int] $hostLength + [int] $userLength)) {
        throw 'Protected channel metadata is invalid.'
    }
    $remoteHost = Decode-Text $metadata 10 ([int] $hostLength) $utf8
    $effectiveUser = Decode-Text $metadata (10 + [int] $hostLength) ([int] $userLength) $utf8
    [System.Array]::Clear($metadata, 0, $metadata.Length)
    $metadata = $null

    $messageBytes = Read-Frame $pipe 3 4112
    if ($messageBytes.Length -lt 16) { throw 'Protected channel messages are truncated.' }
    $lengths = [int[]]::new(4)
    $total = 16
    for ($index = 0; $index -lt 4; $index++) {
        $length = [System.BitConverter]::ToUInt32($messageBytes, $index * 4)
        if ($length -gt 1024) { throw 'Protected channel message exceeds limit.' }
        $lengths[$index] = [int] $length
        $total += [int] $length
    }
    if ($total -ne $messageBytes.Length) { throw 'Protected channel message lengths are invalid.' }
    $localizedMessages = [string[]]::new(4)
    $offset = 16
    for ($index = 0; $index -lt 4; $index++) {
        $localizedMessages[$index] = Decode-Text $messageBytes $offset $lengths[$index] $utf8 $true
        $offset += $lengths[$index]
    }
    [System.Array]::Clear($messageBytes, 0, $messageBytes.Length)
    $messageBytes = $null

    $passwordBytes = Read-Frame $pipe 4 32768
    if (($passwordBytes.Length % 2) -ne 0) { throw 'Protected channel password length is invalid.' }
    $securePassword = [System.Security.SecureString]::new()
    for ($index = 0; $index -lt $passwordBytes.Length; $index += 2) {
        $codeUnit = [char] [System.BitConverter]::ToUInt16($passwordBytes, $index)
        $securePassword.AppendChar($codeUnit)
        $codeUnit = [char] 0
    }
    $securePassword.MakeReadOnly()
    [System.Array]::Clear($passwordBytes, 0, $passwordBytes.Length)
    $passwordBytes = $null

    Write-EmptyFrame $pipe 5
    $handshakeCompleted = $true
}
catch {
    Microsoft.PowerShell.Utility\Write-Host 'The protected PowerShell credential channel failed.'
    exit 72
}
finally {
    if ($null -ne $metadata) { [System.Array]::Clear($metadata, 0, $metadata.Length) }
    if ($null -ne $messageBytes) { [System.Array]::Clear($messageBytes, 0, $messageBytes.Length) }
    if ($null -ne $passwordBytes) { [System.Array]::Clear($passwordBytes, 0, $passwordBytes.Length) }
    if ($null -ne $pipe) { $pipe.Dispose() }
    if (-not $handshakeCompleted -and $null -ne $securePassword) {
        $securePassword.Dispose()
        $securePassword = $null
    }
    Remove-Variable pipeName, parentPidText, expectedParentPid -ErrorAction SilentlyContinue
}

$credential = $null
$providedCredential = $false
try {
try {
    if (-not [string]::IsNullOrEmpty($effectiveUser)) {
        $credential = [System.Management.Automation.PSCredential]::new($effectiveUser, $securePassword)
        $providedCredential = $true
    }
}
catch {
    # Failure after ACK must still terminate the owned child; no raw exception.
    Microsoft.PowerShell.Utility\Write-Host 'The protected PowerShell credential channel failed.'
    exit 73
}

for ($attempt = 0; $attempt -lt $loginAttempts; $attempt++) {
    $domainOnly = '^[^\\]+\\$'
    if ($attempt -gt 0 -or $null -eq $credential -or $credential.UserName -match $domainOnly) {
        try {
            if ($null -ne $credential -and -not [string]::IsNullOrEmpty($credential.UserName)) {
                $credential = Microsoft.PowerShell.Security\Get-Credential -Message $remoteHost -UserName $credential.UserName -ErrorAction Stop
            }
            else {
                $credential = Microsoft.PowerShell.Security\Get-Credential -Message $remoteHost -ErrorAction Stop
            }
            $providedCredential = $false
        }
        catch { $credential = $null }
    }

    try {
        if ($null -eq $credential) {
            Microsoft.PowerShell.Utility\Write-Host $localizedMessages[0]
            exit
        }
        Microsoft.PowerShell.Core\Enter-PSSession -ComputerName $remoteHost -Credential $credential -ErrorAction Stop
        break
    }
    catch [System.Management.Automation.Remoting.PSRemotingTransportException] {
        if ($providedCredential) { $loginAttempts++ }
        else {
            Microsoft.PowerShell.Utility\Write-Host $localizedMessages[1]
            Microsoft.PowerShell.Utility\Write-Host
        }
    }
    catch {
        # An exception may contain endpoint or credential data. No raw exception text.
        Microsoft.PowerShell.Utility\Write-Host $localizedMessages[2]
        exit
    }
}

if ($attempt -ge $loginAttempts) {
    Microsoft.PowerShell.Utility\Write-Host $localizedMessages[3]
    exit
}
}
finally {
    # Enter-PSSession has returned (or the attempt failed). Dispose the
    # saved secret and release references before the interactive shell resumes.
    try {
        if ($null -ne $credential -and $null -ne $credential.Password -and
            -not [object]::ReferenceEquals($credential.Password, $securePassword)) {
            $credential.Password.Dispose()
        }
    }
    catch { }
    $credential = $null
    try { if ($null -ne $securePassword) { $securePassword.Dispose() } }
    catch { }
    $securePassword = $null
    $remoteHost = $null
    $effectiveUser = $null
    $localizedMessages = $null
}
}
