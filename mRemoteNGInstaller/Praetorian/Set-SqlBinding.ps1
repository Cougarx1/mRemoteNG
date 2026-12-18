# Run from the verified source distribution. This script never connects to SQL.
# Requires an approved, independently verified source and exclusive writer policy.
#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess=$true,ConfirmImpact='High')]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9A-F]{64}$')]
    [string]$Fingerprint
)
$ErrorActionPreference='Stop'
if(!$IsWindows -and $PSVersionTable.PSEdition -eq 'Core'){throw 'Windows required'}
if(![Environment]::Is64BitProcess){throw 'Use x64 PowerShell'}
if($Fingerprint -cnotmatch '\A[0-9A-F]{64}\z' -or $Fingerprint -eq ('0'*64)){throw 'Invalid fingerprint'}
$programs=[Environment]::GetFolderPath('ProgramFiles')
$vendor=Join-Path $programs 'Praetorian Systems'
$app=Join-Path $vendor 'mRemoteNG'
$exe=Join-Path $app 'mRemoteNG.exe'
foreach($p in @($programs,$vendor,$app,$exe)){
    if([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected installation'}
}
if([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne '1.1.3.0'){throw 'Expected mRemoteNG 1.1.3'}
if(Get-Process -Name mRemoteNG -ErrorAction SilentlyContinue){throw 'Close mRemoteNG first'}
$key=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Policies\Praetorian Systems\mRemoteNG',$false)
try{
    if(!$key -or $key.GetValueKind('RequireSqlBinding') -ne [Microsoft.Win32.RegistryValueKind]::DWord -or
       $key.GetValue('RequireSqlBinding') -ne 1){throw 'Persistent RequireSqlBinding policy must be enabled by the administrator first.'}
}finally{if($key){$key.Dispose()}}
$file=Join-Path $app 'mRemoteNG.SqlRowVersion.sha256'
if($PSCmdlet.ShouldProcess($file,"Authorize one previously qualified Windows SQL identity ($Fingerprint)")){
    $bytes=[Text.Encoding]::ASCII.GetBytes($Fingerprint)
    $stream=[IO.File]::Open($file,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true)}finally{$stream.Dispose()}
    if([IO.File]::ReadAllText($file) -cne $Fingerprint){throw 'Read-back failed'}
    'Authorization installed. Reopen the application and verify the source.'
}
