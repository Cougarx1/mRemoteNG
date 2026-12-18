# Building mRemoteNG 1.1.3 for Windows x64

Use a clean source directory, Visual Studio 2026 with desktop .NET, C++, T4 text templating, Windows SDK and COM build support, .NET SDK 10.0.405, PowerShell 7 and WiX 3.14.1. Run from the source root in an x64 Visual Studio developer shell. The packaging script requires a new output directory and uses the explicit payload inventory in this folder.

~~~powershell
msbuild mRemoteNGTests\mRemoteNGTests.csproj -restore -p:Configuration=Release -p:Platform=x64
dotnet vstest mRemoteNGTests\bin\x64\Release\mRemoteNGTests.dll
.\mRemoteNGInstaller\Praetorian\Package.ps1 -WixBin C:\Tools\wix -Destination C:\Builds\mRemoteNG-1.1.3
~~~

Check each command's exit status. This edition uses Product.wxs here. The original installer project and upstream nightly workflow target a different distribution. Packaging builds the native detector, enforces the runtime minimum and produces an unsigned MSI. Verify the administrative extraction against the staged payload, test installation and review the exact distribution separately.

## Installer changes

- Close the Praetorian application and back up your settings before you begin. Run the x64 MSI directly over 1.1.2. Direct upgrade from 1.1.0 has not been qualified. No manual removal is required. The upgrade uses the existing installation directory and leaves your connection files and profile in place.
- Start the application from **Praetorian Systems → mRemoteNG** in Start or **mRemoteNG - Praetorian Systems** on the desktop. Setup manages both shortcuts. Keep the managed 1.1.2 shortcut in place for upgrade. If setup detects an unrelated shortcut, check its ownership before renaming it.
- Interactive setup displays a completion dialog after successful installation or upgrade. For unattended installation or upgrade, run `msiexec /i mRemoteNG-1.1.3-x64.msi /qn /norestart` from an elevated prompt. Check the exit code and restart if requested.
- The application still requires the x64 .NET 10 Desktop Runtime at 10.0.16 or a later 10.0 servicing level. The runtime is separate. Verify the signature, publisher, timestamp and published checksum. If the private signing chain is unrecognized, stop and consult your administrator.
- A newer installed version blocks downgrades. Use Installed apps for maintenance. If setup fails, save the installer log and verify the previous installation before retrying.

## Servicing and qualification

SQLite 3.54.0.0 has no Windows Installer language value in its PE resources. Package.ps1 records neutral language 0 for only these three files, keeps the version from each binary and runs WiX Smoke against the final database. Inspect sqlite.csv and validation.log. Reassess on any binary version or language change. Support full MSI repair, removal and reinstall of the exact package after qualification. No MSP or different-version servicing claim is made.

Close the Praetorian client. Install directly over 1.1.2. The fixed ProductCode allows same-package repair. Different products carrying the same version are refused. Keep user data and credentials separate from the installer. Verify Authenticode, publisher, timestamp and SHA-256 before distributing the signed package. Ship the corresponding source, credits, third-party terms and build instructions with it. MySQL is in development. See the release notes for the WebView2 cleanup issue.


## Distribution checks

Use only a published, signed MSI for deployment. Unsigned qualification builds are for isolated testing. Verify its SHA-256, publisher and timestamp before installing. The signing authority is private. A machine without its trust chain may report an unknown publisher. Stop if trust cannot be verified. Changing the SQL certificate trust setting does not affect installer trust.

Fresh profiles use XML. For SQL Server, verify the selected database and write permissions before enabling saves on a compatible 3.1 layout. A successful connection test alone does not verify writes. Reduced layouts default to view-only. See [SQL binding](SQL-BINDING.md) for the restricted administrator workflow. Keep private recovery copies until a saved change has been independently confirmed.
