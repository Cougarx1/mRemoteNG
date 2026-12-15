# mRemoteNG 1.1.2 · Praetorian Systems Edition

## Installer changes

- Close the Praetorian application and back up your settings before you begin. Run the x64 MSI directly over 1.1.1. Direct upgrade from 1.1.0 has not been qualified. No manual removal is required. The upgrade uses the existing installation directory and leaves your connection files and profile in place.
- Start the application from **Praetorian Systems → mRemoteNG** in Start or **mRemoteNG - Praetorian Systems** on the desktop. Setup manages both shortcuts. Keep the managed 1.1.1 shortcut in place for upgrade. If setup detects an unrelated shortcut, check its ownership before renaming it.
- Interactive setup displays a completion dialog after successful installation or upgrade. For unattended installation or upgrade, run `msiexec /i mRemoteNG-1.1.2-x64.msi /qn /norestart` from an elevated prompt. Check the exit code and restart if requested.
- The application still requires the x64 .NET 10 Desktop Runtime at 10.0.16 or a later 10.0 servicing level. The runtime is separate. Verify the signature, publisher, timestamp and published checksum. If the private signing chain is unrecognized, stop and consult your administrator.
- A newer installed version blocks downgrades. Use Installed apps for maintenance. If setup fails, save the installer log and verify the previous installation before retrying.

## Compatibility and known limitations

Use local XML or a compatible SQL Server 3.1 database with revision and alias-port metadata. Saving requires write permission and Read only must be off. Legacy 3.0 and reduced 3.1 layouts are view-only. Reduced 3.2 and 3.6 sources open view-only by default. Only a separately qualified, administrator-bound, exclusive Praetorian writer can edit those layouts. Setup clears that authorization on launcher installation, full repair and removal. Opening a source does not migrate it. MySQL is in development and outside 1.1.2 support.

Native 3.1 SQL saves preserve changes to other records and report conflicting changes to the same record. On a bound reduced source, any stale snapshot blocks saving the entire tree. Other clients can overwrite newer data and must be prevented from writing. If a conflict occurs, export a private recovery copy before reloading and reapplying your edits. Older writers may lack these checks. Validation covered two application processes using disposable SQL Server LocalDB. Separate desktop installations on a LAN, certificate negotiation over TCP and recovery during actual Windows sign-out remain unverified.

Newly saved SQL login passwords use Windows user protection. Shared destination, gateway and proxy passwords use the legacy format. With the default root password, database readers can recover those passwords. Restrict database access to trusted users and avoid storing shared credentials.

The default color, gateway inheritance, drive redirection and OpenBao settings load on startup. During a blocked save, export a recovery copy and stay open. Windows session end attempts a private session-recovery XML file in the settings directory when edits are pending. A forced termination can prevent that copy. Open recovery files separately and review them before merging changes.

**Known issue carried forward from 1.1.0** — WebView2 can keep temporary browser files open during cleanup. Some files may remain. A fix is scheduled for a subsequent maintenance release.

See COPYING.txt, CREDITS.txt and THIRD-PARTY-NOTICES.txt for attribution and terms. The existing third-party distribution review remains open.
