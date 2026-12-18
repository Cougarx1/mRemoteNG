#Requires -Version 7.6
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Image,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]{1,64}$')][string]$Instance
)
$ErrorActionPreference='Stop'
if(!$IsWindows -or ![Environment]::Is64BitProcess -or [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA'){
    throw 'Requires 64-bit PowerShell on Windows with -STA'
}
if($env:MRNG_TEST_CATALOG){throw 'Do not nest SQL tests'}
$source=(Resolve-Path -LiteralPath $Image).Path
if(!(Test-Path "$source/mRemoteNG.exe") -or (Test-Path "$source/mRemoteNG.SqlRowVersion.sha256")){
    throw 'Use a clean unbound build directory'
}
$state=SqlLocalDB.exe info $Instance | Out-String
if($LASTEXITCODE -or $state -notmatch 'State:\s+Stopped'){throw 'Use a dedicated stopped LocalDB instance'}
$db='PathBCompat_'+[guid]::NewGuid().ToString('N')
$work=Join-Path ([IO.Path]::GetTempPath()) $db
$privateImage=Join-Path $work 'image'
$null=New-Item -ItemType Directory -Path $work
Write-Host "Test output $work"
$started=$false
$owned=$false
$master=$null
$env:MRNG_TEST_LOCALDB=$Instance
$env:MRNG_TEST_CATALOG=$db
$env:MRNG_TEST_DLL=(Get-FileHash "$source/mRemoteNG.dll").Hash
try {
    Copy-Item -LiteralPath $source -Destination $privateImage -Recurse
    . "$PSScriptRoot/Fixture.ps1" $source $db
    SqlLocalDB.exe start $Instance
    if($LASTEXITCODE){throw 'Failed to start LocalDB'}
    $started=$true
    $master=Conn 'master'
    if((Scalar $master "SELECT ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)") -ne 1 -or
       (Scalar $master "SELECT ISNULL(DB_ID('$db'),0)") -ne 0){throw 'Database guard'}
    Exec $master "CREATE DATABASE [$db] COLLATE SQL_Latin1_General_CP1_CI_AS"
    $owned=$true
    . "$PSScriptRoot/Seed.ps1"
    $cases='bind','crud','order','inherit','safety','recovery','concurrent','permissions','versions','exit','reload','protected'
    foreach($case in $cases){
        & "$PSHOME/pwsh.exe" -NoProfile -NonInteractive -STA -File "$PSScriptRoot/Scenario.ps1" $case *> "$work/$case.log"
        if($LASTEXITCODE){throw "Failed $case. Inspect $work/$case.log"}
        $events=Get-Content "$work/writer-$case.jsonl"|ConvertFrom-Json
        if($events[0].data -cne $env:MRNG_TEST_DLL -or $events.Count -lt 3){throw "Incomplete $case"}
        Write-Host "$case passed $($events[-1].step)"
    }
    $all=@(Get-Content "$work/writer-*.jsonl"|ConvertFrom-Json)
    if(@($all|Where-Object step -eq 'binary').Count -ne 17 -or
       @($all|Where-Object step -eq 'peerSaved').Count -ne 5 -or
       @($all|Where-Object { $_.step -like 'race-*' -and $_.data -eq 'DBConcurrencyException' }).Count -ne 5){
        throw 'Incomplete peer coverage'
    }
} finally {
    try {
        if($owned){
            [Microsoft.Data.SqlClient.SqlConnection]::ClearAllPools()
            if($master.DbConnection().State -ne 'Open'){$master.Connect()}
            if($db -cnotmatch '^PathBCompat_[a-f0-9]{32}$'){throw 'Cleanup guard'}
            Exec $master @"
IF ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>1 OR DB_NAME()<>'master' OR ISNULL(DB_ID('$db'),0)<=4
 OR EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE database_id=DB_ID('$db') AND session_id<>@@SPID)
 THROW 51000,'Review test catalog before cleanup',1;
DROP DATABASE [$db];
IF DB_ID('$db') IS NOT NULL THROW 51000,'Cleanup failed',1;
"@
            Write-Host 'Verified catalog removed'
        }
        $free=$master -and (Scalar $master 'SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE is_user_process=1 AND session_id<>@@SPID') -eq 0
        if($master){$master.Dispose()}
        if($started -and $free){
            SqlLocalDB.exe stop $Instance
            if($LASTEXITCODE){throw 'Check LocalDB state'}
        }
    } finally {
        $env:MRNG_TEST_LOCALDB=$null
        $env:MRNG_TEST_CATALOG=$null
        $env:MRNG_TEST_DLL=$null
        # Only this run's temporary image is disposable. Retain the diagnostic logs.
        $expected=Join-Path ([IO.Path]::GetTempPath()) "$db\image"
        if((Test-Path -LiteralPath $privateImage) -and (Resolve-Path -LiteralPath $privateImage).Path -ceq $expected -and
            $db -cmatch '^PathBCompat_[0-9a-f]{32}$' -and !((Get-Item $work).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
            !((Get-Item $privateImage).Attributes -band [IO.FileAttributes]::ReparsePoint)){
            Remove-Item -LiteralPath $privateImage -Recurse -Force
            if(Test-Path -LiteralPath $privateImage){throw "Test image cleanup failed"}
            Write-Host "Test image removed"
        } elseif(Test-Path -LiteralPath $privateImage){
            throw "Unexpected image path. Check cleanup at $work"
        }
    }
}
