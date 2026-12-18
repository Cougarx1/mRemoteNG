# mRemoteNG 1.1.3 · Praetorian Systems Edition

**Installer B6 · 14CA8EA8 · Application B4 · 5054455B · For isolated qualification. Distribution and operational acceptance are pending.**

## SQL editing

On the qualified reduced SQL Server 3.2 and 3.6 rowversion layout, clear **Read only** and apply the SQL options. Confirm exclusive Praetorian writing only after the database owner has verified a recovery plan and prevented legacy clients from writing. Choose No to keep viewing. The confirmation applies to one user, SQL identity, source and schema. A machine binding takes precedence. A mismatched binding blocks editing. Applying Read only clears the interactive approval. Before servicing a bound installation, an administrator must configure the persistent RequireSqlBinding policy described in SQL-BINDING.md. Setup clears the machine authorization file when it services the launcher. The persistent policy keeps the reduced source view-only until independently rebound. Removing that policy can reactivate a previous user approval. Server aliases can share an approval. Keep certificate verification enabled.

Edit connections and folders with normal save and reopen. The root, its protection and alias-port defaults remain fixed. Any stale row or hierarchy blocks a save. Keep pending edits open or export a private recovery copy before reloading. No automatic migration runs. Native 3.1 with revision and alias support remains separate. Legacy 3.0 and reduced 3.1 remain view-only. MySQL is outside this qualification.

## Upgrades

Close the application and back up your profile and connections. Run the x64 MSI directly over the earlier installation. Use the automatic desktop or Start menu shortcut. Interactive setup has a Finish dialog. Silent setup uses `msiexec /i mRemoteNG-1.1.3-x64.msi /qn /norestart`. Keep the x64 .NET 10 desktop runtime at 10.0.16 or later in the 10.0 servicing line. Verify the private Praetorian signature, timestamp and checksum before distribution.

The first launch imports local and roaming settings from the same application identity before startup. This includes the Quick Connect protocol and both tab navigation shortcuts. Existing destination preferences win. Recovery from 1.1.1 and 1.1.2 restores missing groups and selected absent window, connection and update preferences. Explicitly saved values win, including a saved default. Review older file paths and proxy destinations before use. Prior files and the shared roaming profile are retained. Check the selected source and account before enabling SQL writes.

The autosave timer and the Connections page now use the same interval. Managed settings take priority. A legacy value of 50 in the Options field was also its default. When that value is ambiguous, the client retains the old startup interval. Check the displayed minutes after upgrade. Changing the interval updates both stored values.

The B6 installer keeps the B4 application files. If Windows denies access to the roaming folder during a silent upgrade, setup retries for the same non-elevated user. If that lookup also fails with access denied, only a verified, unredirected local roaming folder is eligible. During an upgrade it attempts to convert the installing user’s existing advertised Praetorian taskbar link while the old product is still registered. It keeps the original for rollback. Setup schedules the desktop and Start menu shortcuts after removal of the earlier product so that its uninstall cannot delete the new links. Both point to the installed executable. Setup does not create a taskbar pin or modify the taskbar registry. Other profiles, service installs and shell caching can affect the result. B6 still needs installed verification of both shortcuts, launch, icon, grouping and rollback. An uninstall by another administrator may leave the original user’s Links value behind.

## Limitations

Operational data, LAN concurrency, actual Windows sign-out recovery and the exact signed installer still need qualification. Do not apply the candidate to a production database.

Newly saved SQL login passwords use Windows user protection. Shared destination, gateway and proxy passwords use the legacy format. With the default root password, database readers can recover those passwords. Restrict database access to trusted users and avoid storing shared credentials.

The default color, gateway inheritance, drive redirection and OpenBao settings load on startup. During a blocked save, export a recovery copy and stay open. Windows session end attempts a private session-recovery XML file in the settings directory when edits are pending. A forced termination can prevent that copy. Open recovery files separately and review them before merging changes.

**Known issue carried forward from 1.1.0** — WebView2 can keep temporary browser files open during cleanup. Some files may remain. A fix is scheduled for a subsequent maintenance release.

See COPYING.txt, CREDITS.txt and THIRD-PARTY-NOTICES.txt for attribution and terms. The existing third-party distribution review remains open.
