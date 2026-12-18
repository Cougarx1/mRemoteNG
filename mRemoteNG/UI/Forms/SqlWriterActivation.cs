using System;
using System.Linq;
using System.Windows.Forms;
using mRemoteNG.App;
using mRemoteNG.Tree.Root;

namespace mRemoteNG.UI.Forms;

internal static class SqlWriterActivation
{
    // Keep Enter on No. The cancel button also gives Escape and Close a refusal path.
    internal static bool Confirm(IWin32Window owner, string warning,
        Func<IWin32Window, string, string, MessageBoxButtons, MessageBoxIcon, MessageBoxDefaultButton, DialogResult> show)
        => show(owner, warning, "Confirm exclusive SQL writing", MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    // Call only from interactive startup or SQL Apply. Background refresh must never
    // show a prompt, approve a new source or adopt a tree over pending changes.
    internal static void Offer(IWin32Window owner)
    {
        var service = Runtime.ConnectionsService;
        var settings = Properties.OptionsDBsPage.Default;
        if (!service.UsingDatabase || !settings.UseSQLServer || settings.SQLReadOnly ||
            service.HasUnsavedChanges) return;
        var tree = service.ConnectionTreeModel;
        var offer = tree?.RootNodes.OfType<RootNodeInfo>().FirstOrDefault()?.SqlWriterOffer;
        if (offer == null) return;

        string host = settings.SQLHost;
        string database = settings.SQLDatabaseName;
        bool CurrentSource() => service.UsingDatabase && settings.UseSQLServer &&
            settings.SQLHost == host && settings.SQLDatabaseName == database &&
            ReferenceEquals(service.ConnectionTreeModel, tree);

        string warning = $"Server: {settings.SQLHost}\nDatabase: {settings.SQLDatabaseName}\nAccount: {offer.Account}\n\n" +
            "Only enable editing if you are authorized, recovery has been tested and other clients cannot write. " +
            "A legacy writer can overwrite your changes.\n\n" +
            "Enable Praetorian editing for this account and database? Choose No or Cancel to keep viewing.";
        if (!Confirm(owner, warning, MessageBox.Show)) return;

        string previous = settings.SQLWriterApproval;
        string reason;
        if (!CurrentSource())
            reason = "The source changed while the question was open. Check the account and database again.";
        else if (settings.SQLReadOnly)
            reason = "Read only is selected.";
        else if (service.HasUnsavedChanges)
            reason = "The tree has pending changes. Preserve them before reloading.";
        else
        {
            try
            {
                settings.SQLWriterApproval = offer.Fingerprint;
                // Revalidate against the current database. Never approve an intervening tree.
                if (!service.ReloadSqlIfClean(() => CurrentSource() && !settings.SQLReadOnly))
                    reason = "The new tree could not replace the active tree. Check for pending edits before reloading.";
                else if (service.ConnectionEditsBlocked)
                    reason = "The reloaded source is still view-only. Check the status in the title bar.";
                else
                    return;
            }
            catch (System.Data.Common.DbException)
            {
                reason = "SQL failed during validation. Check database availability and access before reloading.";
            }
            catch (Exception)
            {
                reason = "The client could not complete validation. Review the source before reloading.";
            }
            settings.SQLWriterApproval = previous;
        }
        // Static messages only. Do not expose provider errors, account data or fingerprints.
        MessageBox.Show(owner, "SQL editing could not be confirmed. " + reason,
            "mRemoteNG", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
