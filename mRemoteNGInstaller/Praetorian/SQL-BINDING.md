# Reduced SQL layout authorization for 1.1.3

This procedure is for isolated qualification. Production use requires separate approval. No installer or first launch creates an authorization.

## Interactive authorization in 1.1.3

The exact qualified rowversion contract supports a per-user choice. On interactive startup or SQL Apply, the application can offer editing after validating the schema, effective grants, database, root, protection, rows and projected hierarchy. Only confirm when backup, recovery and exclusive writing have been verified. This is an operational acknowledgement. SQL Server must enforce access against other writers. No background refresh can approve a new source.

Read only suppresses the offer. Applying Read only clears the saved user approval. A local machine binding takes precedence, including a mismatched or invalid file. Managed mode requires the 64-bit machine policy DWORD RequireSqlBinding set to 1 under HKLM\SOFTWARE\Policies\Praetorian Systems\mRemoteNG. Set and verify that restriction before servicing a previously bound system. Setup and the binding script never write or remove the policy. With that policy, a missing binding blocks both a new offer and use of any saved user approval. A malformed policy blocks the writer. A missing policy or DWORD zero allows the normal interactive route on an unbound system. Returning to that mode can reactivate prior user approvals. Keep the policy enabled during any revocation, repair, removal and reinstallation. Removing a machine file does not revoke SQL rights. To prohibit changes, enforce grants at SQL Server. Changing the account or database requires revalidation. The following instructions cover the optional managed path.

## Administrator binding

One installation supports one qualified Windows identity, SQL user, server spelling, database and schema at a time. Use Windows integrated authentication with a trusted server certificate. Use the same server spelling and database as the application. Aliases for the same SQL Server identity can share one approval. TLS name validation still depends on the spelling. Keep certificate verification enabled. A different login, restored database or changed schema may yield a different fingerprint. Do not share the fingerprint as a way to authorize multiple users. Treat the file as local configuration, never as a substitute for SQL permissions.

The binding applies to the qualified reduced 3.2 and 3.6 layouts. Normal XML and native 3.1 behavior are separate. Require a verified protected backup and tested recovery, independent schema and data checks, and SQL enforcement of exclusive Praetorian writes before approval. Other clients can change even a nominally read-only source. A fingerprint alone cannot establish data compatibility or prevent another client writing.

## Prepare the database and administrator tool

Praetorian must be the only writer. The database owner must retire other clients before activation. Even opening a shared catalog in a legacy client can change metadata. Use distinct identities and remove competing write access at SQL Server. A shared Windows identity cannot distinguish applications. Verify the effective grants and a denied write under a separate test identity on an isolated copy. If recovery is needed, restore the verified backup, validate it and rebind. Never save with the older client to undo changes.

The writer checks SELECT and VIEW DEFINITION on dbo.tblRoot, dbo.tblCons and dbo.tblUpdate. It also needs INSERT and UPDATE on dbo.tblCons and dbo.tblUpdate, and DELETE on dbo.tblCons. Keep dbo.tblExternalTools visible. Do not grant root writes or marker deletes for this writer. Check column-level denials and independently check for hidden schema dependencies with an administrator.

Obtain Set-SqlBinding.ps1 from the matching source archive. Verify the following SHA-256 against the authenticated release record and the exact archive bytes before elevation. A checkout with translated line endings may differ. Stop on mismatch. The fingerprint command requires a trusted certificate even if the interactive application allows an exception.

~~~powershell
$expected = 'C7EA195C2CBA723A6642518F89F887BC2DF80309ADB589F21AB4EA049332FA57'
if ((Get-FileHash .\mRemoteNGInstaller\Praetorian\Set-SqlBinding.ps1 -Algorithm SHA256).Hash -ne $expected) { throw 'Binding tool mismatch' }
~~~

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

The script creates a new file and refuses to replace an existing authorization. Reopen the application under the intended Windows account. Check the server, source, Read only setting and actual edit behavior on synthetic records. A mismatched file or failed validation leaves the reduced source view-only. Keep Read only selected if edits are unnecessary.

## Revocation and recovery

Close all clients first. An administrator can revoke by removing only the verified local file `%ProgramFiles%\Praetorian Systems\mRemoteNG\mRemoteNG.SqlRowVersion.sha256`. The installer clears this exact filename when installing, reinstalling or removing the launcher component, including full repair and uninstall. An operation that does not service the component can leave the file in place. After failed setup check rollback status and file state before reopening. For immediate enforcement restrict writes at SQL Server.

After upgrade, repair, restore or a source identity change, verify the recovered data, backups, identity, permissions, and exclusive writer controls again. Recompute and independently approve a fresh binding. Never restore an old binding blindly. Rolling back the client cannot undo committed SQL changes.
