# Reduced SQL layout authorization for 1.1.2

This procedure is for isolated qualification. Production use requires separate approval. No installer or first launch creates an authorization.

## Scope

One installation supports one qualified Windows identity, SQL user, server spelling, database and schema at a time. Use Windows integrated authentication with a trusted server certificate. Use the same server spelling and database as the application. A different Windows user, SQL login, alias, restored database or changed schema may yield a different fingerprint. Do not share the fingerprint as a way to authorize multiple users. Treat the file as local configuration, never as a substitute for SQL permissions.

The binding applies to the qualified reduced 3.2 and 3.6 layouts. Normal XML and native 3.1 behavior are separate. Require a verified protected backup and tested recovery, independent schema and data checks, and SQL enforcement of exclusive Praetorian writes before approval. Other clients can change even a nominally read-only source. A fingerprint alone cannot establish data compatibility or prevent another client writing.

## Inspect under the intended Windows identity

Close mRemoteNG. In x64 PowerShell on the lab machine, run the following with the previously approved isolated instance and database. Use a standard, non-elevated shell. The command reads SQL metadata, uses the application’s own validation and returns only a fingerprint on success. No credentials go on the command line.

~~~powershell
$exe = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Praetorian Systems\mRemoteNG\mRemoteNG.exe'
$server = Read-Host 'Qualified isolated SQL instance'
$database = Read-Host 'Qualified disposable database'
$pin = (& $exe --sql-binding-fingerprint $server $database | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $pin -cnotmatch '^[0-9A-F]{64}$') { throw 'Inspection failed' }
$pin
~~~

## Authorize under an administrator account

Verify the approved source, Windows account and fingerprint independently. Confirm the installation directory is administrator-controlled and standard users cannot create, modify, replace or delete files there. Leave the source view-only if any check fails. Run the reviewed script from the matching source distribution in elevated x64 PowerShell. Check the fingerprint at the confirmation prompt.

~~~powershell
.\mRemoteNGInstaller\Praetorian\Set-SqlBinding.ps1 -Fingerprint (Read-Host 'Verified fingerprint')
~~~

The script creates a new file and refuses to replace an existing authorization. Reopen the application under the intended Windows account. Check the server, source, Read only setting and actual edit behavior on synthetic records. No file, a mismatched file or failed validation leaves the reduced source view-only. Keep Read only selected if edits are unnecessary.

## Revocation and recovery

Close all clients first. An administrator can revoke by removing only the verified local file `%ProgramFiles%\Praetorian Systems\mRemoteNG\mRemoteNG.SqlRowVersion.sha256`. The installer clears this exact filename when installing, reinstalling or removing the launcher component, including full repair and uninstall. An operation that does not service the component can leave the file in place. After failed setup check rollback status and file state before reopening. For immediate enforcement restrict writes at SQL Server.

After upgrade, repair, restore or a source identity change, verify the recovered data, backups, identity, permissions, and exclusive writer controls again. Recompute and independently approve a fresh binding. Never restore an old binding blindly. Rolling back the client cannot undo committed SQL changes.
