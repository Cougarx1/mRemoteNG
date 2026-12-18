# SQL writer integration tests

Run these opt-in tests from the repository root, with a trusted clean x64 application build or extracted MSI image. Use a dedicated, stopped SQL Server LocalDB instance owned by your Windows account. The instance must already exist. The runner takes an instance name only and uses integrated authentication. Run in a new x64 PowerShell 7.6 process on Windows with the matching .NET Desktop Runtime.

```powershell
pwsh -NoProfile -NonInteractive -STA -File ./Tools/SqlWriterTests/Run.ps1 -Image "C:\lab\image" -Instance "WriterTests"
```

Supply a directory containing mRemoteNG.exe, mRemoteNG.dll and their runtime dependencies. Use a path outside the temporary output directory. No installed authorization file, real connection profile, reference client, external SQL server or private schema is needed. The runner exits on an existing binding, an active instance or failed assertions.

The runner generates a random catalog name, creates a separate application copy and pins only that copy. It builds a synthetic reduced 3.2 layout from the repository's SQL Server table definition. Text columns are Unicode, Favorite is a bit, and the test adds a rowversion, a four-column root and extension fields. This exercises the supported writer path. Qualification of other schemas requires separate evidence.

The 12 ordered scenarios cover the fingerprint command and binding, create/edit/delete, sibling order, inheritance, safety checks, rollback and lost acknowledgement, five cross-process edit conflicts, insufficient permissions, version handling, save on exit, fresh-process reload and protected credentials. Each scenario runs the SQL components in a fresh PowerShell process. Some checks use reflection to inspect internal state and inject simulated failures. Use the installed qualification for Windows Installer and Program Files access controls.

The command prints the unique temporary output directory. Keep its JSONL files and logs for diagnosis. A successful run verifies removal of the generated catalog, stops the instance if no other user sessions exist and removes the private image. In case of interruption, inspect the recorded catalog and temporary directory before cleanup. Never remove unrelated databases. Run the tests with a new fixture after correcting a failure.
