# mRemoteNG 1.1.0 · Praetorian Systems Edition

Use local XML or a compatible SQL Server 3.1 database with revision and alias-port metadata. Saving requires write permission and Read only must be off. Legacy 3.0 and reduced 3.1 or 3.2 layouts open for viewing only. Opening a source does not migrate it. MySQL is in development and outside 1.1.0 support.

SQL saves preserve changes made to other records and report conflicting changes to the same record. If a conflict occurs, export a private recovery copy before reloading and reapplying your edits. Older writers may lack these checks. Validation covered two application processes using disposable SQL Server LocalDB. Separate desktop installations on a LAN, certificate negotiation over TCP and recovery during actual Windows sign-out remain unverified.

Newly saved SQL login passwords use Windows user protection. Shared destination, gateway and proxy passwords use the legacy format. With the default root password, database readers can recover those passwords. Restrict database access to trusted users and avoid storing shared credentials.

The default color, gateway inheritance, drive redirection and OpenBao settings load on startup. During a blocked save, export a recovery copy and stay open. Windows session end attempts a private session-recovery XML file in the settings directory when edits are pending. A forced termination can prevent that copy. Open recovery files separately and review them before merging changes.

**Known issue for 1.1.0** — WebView2 can keep temporary browser files open during cleanup. Some files may remain. A fix is scheduled for a subsequent maintenance release.

## Added

- Praetorian Systems branding, a dedicated Windows profile and an x64 installer with Start menu integration.
- Recovery export for unsaved edits. The application keeps the original source separate and asks before discarding changes.
- Windows user protection for newly saved SQL login passwords. Shared connection records still use legacy protection.

## Improved

- Search and Quick Connect remain usable with active sessions. Delete opens the connection confirmation, and the close-panel warning preference survives restarts.
- Pending SQL edits are protected during refresh and Options changes. View-only sources give additional context when saving is refused.
- Port Scan Import reports the destination and number of selected rows added. Select a matching protocol before importing.

## Fixed

- Test Connection now runs from the button with pending server, authentication, database and certificate settings. It reports the result without applying changes.
- Empty database fields default to mRemoteNG. Custom names are preserved.
- The running application and Start shortcut share a Windows taskbar ID. The shortcut and Installed apps use the embedded mRemoteNG icon. Splash and About display version 1.1.0 and the edition.
- Closing a panel with multiple active tabs no longer makes a background protocol callback wait on a window that is being destroyed.

## Installation and compatibility

Use the Windows x64 MSI with .NET Desktop Runtime 10.0.16 or a later 10.0 servicing release and Visual C++ x64 runtime. Back up your data first. Remove older same-version packages through Installed apps. Launch from Praetorian Systems in Start. If a previous taskbar pin opens a separate button, unpin the old shortcut and pin the running application again.

Local XML is the default. Verify the installer signature, timestamp and release checksum before installation. A successful connection test checks access. Check write rights separately. Protect exported copies. Older clients cannot read newly protected SQL login passwords. Avoid storing sensitive credentials in shared SQL connection records.

See README.md for configuration and CHANGELOG.md for additional fixes. License and acknowledgments are included in COPYING.txt and CREDITS.txt.
