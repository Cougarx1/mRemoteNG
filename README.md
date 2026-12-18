<p align="center"><img src="branding/PraetorianSystems/PS_Logo.png" width="88" alt="Praetorian Systems"></p>

# mRemoteNG 1.1.3 · Praetorian Systems Edition

Manage remote connections on Windows x64 with local XML files or a compatible SQL Server database. Praetorian Systems Edition builds on [mRemoteNG](https://github.com/mRemoteNG/mRemoteNG) and uses its own version numbers.

[**Download Windows x64 with installer, source and notices**](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.3/mRemoteNG-1.1.3-x64.zip) · [Installer SHA-256](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.3/mRemoteNG-1.1.3-x64.msi.sha256) · [Source and notices](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.3/mRemoteNG-1.1.3-source-and-notices.zip) · [All checksums](https://github.com/Cougarx1/mRemoteNG/releases/download/v1.1.3/SHA256SUMS.txt)

[1.1.3 release notes](https://github.com/Cougarx1/mRemoteNG/releases/tag/v1.1.3) · [SQL access guide](mRemoteNGInstaller/Praetorian/SQL-BINDING.md) · [Distribution information](DISTRIBUTION.md) · [Credits](CREDITS.md) · [License](COPYING.txt)

## Known issue with existing taskbar pins

**If you use an installer-created 1.1.2 taskbar pin, expect to re-pin it after an elevated or silent upgrade, even if setup rolls back.** Windows may still display the old button after removing the active shortcut.

A completed elevated silent upgrade with the preceding installer lost that pin. The signed B6 installer encountered the same pin conversion error during a forced rollback and did not restore the active shortcut. No ordinary installation or upgrade of the signed B6 package completed during qualification.

**If your old button stops working**

1. Let setup or rollback finish. Open **Start → Praetorian Systems → mRemoteNG** or the **mRemoteNG - Praetorian Systems** desktop shortcut.
2. Confirm the installed version opens with your expected connections. After a rollback, this may be the previous version.
3. Right-click the stale mRemoteNG button and choose **Unpin from taskbar** if available. Right-click the working Start shortcut and choose **More → Pin to taskbar**. On the desktop shortcut, use **Show more options → Pin to taskbar** if needed.

If neither installed shortcut opens the client, keep the installer log and contact your administrator. The re-pinning steps are a suggested workaround and were not tested on B6.

## Install or update

1. Use Windows x64 with the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) at 10.0.16 or a later 10.0 servicing level and the [Microsoft Visual C++ x64 Redistributable](https://aka.ms/vs/18/release/vc_redist.x64.exe). RDP requires the Windows Remote Desktop client control.
2. Verify the MSI checksum, Praetorian Systems publisher and timestamp. The signing chain is private. Stop and consult your administrator if the signature cannot be validated.
3. Back up settings and connections, resolve pending saves and close the client. Review the [1.1.3 installation and qualification limits](https://github.com/Cougarx1/mRemoteNG/releases/tag/v1.1.3) first. Keep the default path and run the MSI directly over 1.1.2. Start the installed version from Start or the desktop.
4. Check your selected source and personal preferences after upgrading. Explicitly saved 1.1.2 values, including defaults, take precedence over older settings. Review the autosave interval under **File → Options → Connections**.

The installation directory defaults to `%ProgramFiles%\Praetorian Systems\mRemoteNG`. Profiles use `%APPDATA%\Praetorian Systems\mRemoteNG` and `%LOCALAPPDATA%\Praetorian Systems\mRemoteNG`. A fresh profile starts with XML and SQL disabled. Use this repository for manual updates.

## SQL editing in 1.1.3

On eligible reduced 3.2 and 3.6 rowversion sources, a per-user prompt can enable writing when no machine binding or policy requires administrator authorization. In **File → Options → SQL Server**, clear **Read only** and select **Apply**. Confirm only after the database owner has established backup and recovery, appropriate grants and exclusive Praetorian writing. Applying **Read only** revokes that source’s saved approval. No automatic schema migration occurs. Legacy 3.0 and reduced 3.1 remain view-only. Native 3.1 requires revision and alias-port metadata.

A machine binding takes precedence. Set and retain `RequireSqlBinding` before servicing a managed installation. Setup clears the binding on launcher servicing. Rebind before relying on managed writes. Removing the policy can reactivate a saved approval. Read the [administrator guide](mRemoteNGInstaller/Praetorian/SQL-BINDING.md) before changing this configuration. The installed SQL evidence covers a running, isolated LocalDB fixture. Production use needs a separate operational decision.

The [release page](https://github.com/Cougarx1/mRemoteNG/releases/tag/v1.1.3) supersedes the candidate status and upgrade guidance in the installed Release-notes.txt and the archived README. Keep the full third-party notices, PuTTY license and Windows SDK terms with the installer. The combined licensing and downstream redistribution terms remain unresolved. The VNC source match awaits confirmation. Review the component terms before redistributing. See SOURCE-GUIDE.txt in the accompanying source and notices packet for the revision details.

This product includes software developed by vbAccelerator ( http://vbaccelerator.com/).

## Working with connections

- Organize connections into folders and open sessions in tabs. Use **Search** to find saved entries or **Quick Connect** for an ad hoc connection while other sessions remain active.
- Select an entry in **Connections** and press **Delete** to review the confirmation. The option to suppress the close-panel warning persists across restarts.
- In **Port Scan**, select the destination folder in Connections, select one or more result rows and choose **Protocol to import**. Click **Import**, or use a row's protocol menu. Only matching rows create entries. A selected connection uses its parent folder. With no selection in the tree or with a PuTTY item selected, entries go to the Connections root. The status shows the number added or explains why nothing was added. Save the connection source to retain changes.

## SQL configuration and saving

In **File → Options → SQL Server**, enable SQL and open **Advanced**. Enter the server and choose Windows or SQL Server authentication. Under **Connection Properties**, the database defaults to `mRemoteNG`. Enter a custom name if needed. Use an existing, compatible database. **Test Connection** attempts to open the selected database using the pending fields. It leaves the saved profile and current tree alone. Successful access does not establish schema compatibility or write permission. Use **Apply** or **OK** to load the source after saving current edits.

For a bound database, leave **Trust server certificate** unchecked. Use a trusted certificate that covers the server name you enter. The trust exception is specific to a server and bypasses server identity checks. Database login passwords saved by this edition use Windows user protection. Keep recovery material separately. Shared SQL connection records still use legacy protection. Avoid storing sensitive credentials in these records.

Check the database permissions and binding before editing. A read-only setting, conflicting update or paused SQL write can also prevent a save. **Stay open** to investigate or **Export recovery copy** to a private local path before changing sources. Check the copy before exiting. A recovery file can contain sensitive information and does not update the original. Discarding changes requires explicit confirmation.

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
