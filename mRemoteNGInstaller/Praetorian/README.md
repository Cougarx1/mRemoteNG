# Building mRemoteNG 1.1.0 for Windows x64

Use a clean source directory, Visual Studio 2026 with desktop .NET, C++, T4 text templating, Windows SDK and COM build support, .NET SDK 10.0.405, PowerShell 7 and WiX 3.14.1. Run from the source root in an x64 Visual Studio developer shell. The packaging script requires a new output directory and uses the explicit payload inventory in this folder.

~~~powershell
msbuild mRemoteNGTests\mRemoteNGTests.csproj -restore -p:Configuration=Release -p:Platform=x64
dotnet vstest mRemoteNGTests\bin\x64\Release\mRemoteNGTests.dll
.\mRemoteNGInstaller\Praetorian\Package.ps1 -WixBin C:\Tools\wix -Destination C:\Builds\mRemoteNG-1.1.0
~~~

Check each command's exit status. This edition uses Product.wxs here. The original installer project and upstream nightly workflow target a different distribution. Packaging builds the native detector, enforces the runtime minimum and produces an unsigned MSI. Verify the administrative extraction against the staged payload, test installation and review the exact distribution separately.

## Servicing and qualification

SQLite 3.54.0.0 has no Windows Installer language value in its PE resources. Package.ps1 records neutral language 0 for only these three files, keeps the version from each binary and runs WiX Smoke against the final database. Inspect sqlite.csv and validation.log. Reassess on any binary version or language change. Support full MSI repair, removal and reinstall of the exact package after qualification. No MSP or different-version servicing claim is made.

Remove same-version previews first. Keep user data and credentials separate from the installer. Verify Authenticode, publisher, timestamp and SHA-256 before distributing the signed package. Ship the corresponding source, credits, third-party terms and build instructions with it. MySQL is in development. See the release notes for the WebView2 cleanup issue.


## Distribution checks

Use the signed mRemoteNG-1.1.0-x64.msi from the edition release. Verify its SHA-256, publisher and timestamp before installing. The signing authority is private. A machine without its trust chain may report an unknown publisher. Stop if trust cannot be verified. Changing the SQL certificate trust setting does not affect installer trust.

Fresh profiles use XML. For SQL Server, verify the selected database and write permissions before enabling saves on a compatible 3.1 layout. A successful connection test alone does not verify writes. Older or reduced layouts stay view-only. Keep private recovery copies until a saved change has been independently confirmed.
