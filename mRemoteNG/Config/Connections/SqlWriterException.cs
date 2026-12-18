using System;
using System.Data;
using System.IO;
using Microsoft.Data.SqlClient;

namespace mRemoteNG.Config.Connections;

// Only application-authored messages may reach the status bar or notification log.
internal sealed class SqlWriterException(string message) : DataException(message)
{
    internal static string ViewReason(Exception error) => error switch
    {
        SqlWriterException known => known.Message,
        DBConcurrencyException => "SQL changed while loading. Reload the tree.",
        UnauthorizedAccessException or IOException => "Check access to the local SQL binding file.",
        SqlException { Number: -2 or 1205 or 1222 } => "Temporary SQL lock or timeout. Reload when the server is available.",
        SqlException { Number: 229 or 230 } => "SQL access denied. Check the writer grants.",
        SqlException => "SQL validation failed. Check connectivity and permissions.",
        _ => "Check connection data, hierarchy and protection before editing."
    };

    internal static string? SaveReason(int number) => number switch
    {
        1205 => "SQL deadlock. The server rolled back this transaction. Preserve your edits and retry.",
        -2 or 1222 => "SQL timeout. Save status is uncertain. Preserve your edits and verify server state before retrying.",
        229 or 230 => "SQL permission denied. Preserve your edits and check writer grants.",
        8152 or 2628 => "A value exceeds the SQL column size. Preserve your edits and check field lengths.",
        _ => null
    };
}
