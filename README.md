<p align="center"><img src="branding/PraetorianSystems/PS_Logo.png" width="88" alt="Praetorian Systems"></p>

# mRemoteNG 1.1.1 · Praetorian Systems Edition

[Download the Windows x64 installer](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.1/mRemoteNG-1.1.1-x64.msi) · [SHA-256](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.1/mRemoteNG-1.1.1-x64.msi.sha256) · [Source](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.1/mRemoteNG-1.1.1-source.zip) · [Notices](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.1/mRemoteNG-1.1.1-notices.txt) · [Release notes](https://github.com/Cougarx1/mRemoteNG/releases/tag/v1.1.1)

Use [Install or update](#install-or-update) to check prerequisites and publisher trust. Keep the [distribution information](DISTRIBUTION.md) and accompanying notices with the installer.

This product includes software developed by vbAccelerator ( http://vbaccelerator.com/).

Use local XML or a compatible SQL Server 3.1 database with revision and alias-port metadata. Saving requires write permission and Read only must be off. Legacy 3.0 and reduced 3.1 or 3.2 layouts open for viewing only. Opening a source does not migrate it. MySQL is in development and outside 1.1.1 support.

SQL saves preserve changes made to other records and report conflicting changes to the same record. If a conflict occurs, export a private recovery copy before reloading and reapplying your edits. Older writers may lack these checks. Validation covered two application processes using disposable SQL Server LocalDB. Separate desktop installations on a LAN, certificate negotiation over TCP and recovery during actual Windows sign-out remain unverified.

Newly saved SQL login passwords use Windows user protection. Shared destination, gateway and proxy passwords use the legacy format. With the default root password, database readers can recover those passwords. Restrict database access to trusted users and avoid storing shared credentials.

The default color, gateway inheritance, drive redirection and OpenBao settings load on startup. During a blocked save, export a recovery copy and stay open. Windows session end attempts a private session-recovery XML file in the settings directory when edits are pending. A forced termination can prevent that copy. Open recovery files separately and review them before merging changes.

**Known issue for 1.1.1** — WebView2 can keep temporary browser files open during cleanup. Some files may remain. A fix is scheduled for a subsequent maintenance release.

**Multi-Remote Next Generation Connection Manager** for Windows x64. Published by **Praetorian Systems**, this edition builds on the open-source mRemoteNG project. Its version numbers are independent of upstream releases.

[Releases and downloads](https://github.com/Cougarx1/mRemoteNG/releases) · [What's changed](CHANGELOG.md) · [Credits](CREDITS.md) · [License](COPYING.txt)

## Install or update

1. Use a supported x64 Windows system. Install the [Microsoft .NET 10 Desktop Runtime for x64](https://dotnet.microsoft.com/download/dotnet/10.0) at 10.0.16 or a later 10.0 servicing level and the [Microsoft Visual C++ x64 Redistributable](https://aka.ms/vs/18/release/vc_redist.x64.exe). RDP requires the Windows Remote Desktop client control.
2. Download the Windows x64 installer and checksum from the [1.1.1 release](https://github.com/Cougarx1/mRemoteNG/releases/tag/v1.1.1). Verify the Praetorian Systems publisher and timestamp before running the file. The private signing chain may be unrecognized outside managed environments. If validation fails, stop and consult your administrator. Compare the published SHA-256 with the output of `Get-FileHash .\mRemoteNG-1.1.1-x64.msi`. Use this repository for manual updates. The upstream updater is disabled.
3. Back up connection files, settings and recovery material. Resolve pending saves before closing the app. Close mRemoteNG and run the 1.1.1 MSI directly over 1.1.0. Keep the existing installation in place. Run the MSI with administrator approval and launch **Praetorian Systems → mRemoteNG** from Start or **mRemoteNG - Praetorian Systems** on the desktop.
4. For unattended installation from an elevated prompt, run `msiexec /i mRemoteNG-1.1.1-x64.msi /qn /L*v install.log`. Use Windows Installed apps to repair or remove this edition. Keep a backup before reverting. Older clients may be unable to read saved database credentials.

The default installation directory is `%ProgramFiles%\Praetorian Systems\mRemoteNG`. This edition keeps its own profile under `%APPDATA%\Praetorian Systems\mRemoteNG` and local data under `%LOCALAPPDATA%\Praetorian Systems\mRemoteNG`. A fresh profile starts with local XML storage and SQL disabled.

## Working with connections

- Organize connections into folders and open sessions in tabs. Use **Search** to find saved entries or **Quick Connect** for an ad hoc connection while other sessions remain active.
- Select an entry in **Connections** and press **Delete** to review the confirmation. The option to suppress the close-panel warning persists across restarts.
- In **Port Scan**, select the destination folder in Connections, select one or more result rows and choose **Protocol to import**. Click **Import**, or use a row's protocol menu. Only matching rows create entries. A selected connection uses its parent folder. With no selection in the tree or with a PuTTY item selected, entries go to the Connections root. The status shows the number added or explains why nothing was added. Save the connection source to retain changes.

## SQL configuration and saving

In **File → Options → SQL Server**, enable SQL and open **Advanced**. Enter the server and choose Windows or SQL Server authentication. Under **Connection Properties**, the database defaults to `mRemoteNG`. Enter a custom name if needed. Use an existing, compatible database. **Test Connection** attempts to open the selected database using the pending fields. It leaves the saved profile and current tree alone. Successful access does not establish schema compatibility or write permission. Use **Apply** or **OK** to load the source after saving current edits.

Keep certificate validation enabled. The trust exception is specific to a server and bypasses server identity checks. Database login passwords saved by this edition use Windows user protection. Keep recovery material separately. Shared SQL connection records still use legacy protection. Avoid storing sensitive credentials in these records.

Use local XML or a compatible writable SQL 3.1 source with the necessary permissions. A read-only setting, conflicting update or paused SQL write can also prevent a save. **Stay open** to investigate or **Export recovery copy** to a private local path before changing sources. Check the copy before exiting. A recovery file can contain sensitive information and does not update the original. Discarding changes requires explicit confirmation.

## Features

The application includes the following connection types. Availability depends on client components, server support and local policy.

* RDP (Remote Desktop Protocol)
* VNC (Virtual Network Computing)
* SSH (Secure Shell)
* Telnet (TELecommunication NETwork)
* HTTP/HTTPS (Hypertext Transfer Protocol)
* rlogin (Remote Login)
* Raw Socket Connections
* Powershell remoting
* AnyDesk

For a detailed feature list and general usage support, refer to the [Documentation](https://mremoteng.readthedocs.io/en/latest/).

## Featured Projects

* [PSmRemoteNG](https://github.com/realslacker/PSmRemoteNG) A module to create mRemoteNG connection files from PowerShell.
* [mRemoteNGOpenVPN](https://github.com/T3los/mRemoteNGOpenVPN) A script that can be embedded as an external tool to control OpenVPN.
* [mRemoteNG-Icons](https://github.com/bearlikelion/mRemoteNG-Icons) A collection of fancy icons to customize the connections

## Managed SSH deployments

Administrators must use the protected machine policy at HKLM\SOFTWARE\PraetorianSystems\mRemoteNG\TerminalSsh and the signed policy directory under %ProgramData%\PraetorianSystems\mRemoteNG. The application does not migrate policy. Validate the policy and signer before moving a managed installation.

## Build and contribute

See the [x64 build and packaging instructions](mRemoteNGInstaller/Praetorian/README.md). Report issues through the [edition repository](https://github.com/Cougarx1/mRemoteNG). Omit credentials, connection exports and identifying system details from reports.

## Upstream project and community

The [original project](https://github.com/mRemoteNG/mRemoteNG) maintains its own downloads, [development and translation guidance](https://github.com/mRemoteNG/mRemoteNG/wiki), [documentation](https://mremoteng.readthedocs.io/en/latest/) and [contribution channels](https://mremoteng.org/contribute). Upstream package manager entries, installers, version numbers and profile paths apply to that project. See [CREDITS.md](CREDITS.md) for acknowledgements.
