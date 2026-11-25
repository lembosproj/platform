using System.Data.Common;

namespace Lembos.ServiceDefaults.Data;

/// <summary>What every service's PostgreSQL connection string says, whoever wrote it.</summary>
public static class PostgresConnectionStrings
{
    /// <summary>
    /// The connection string with GSS encryption turned off, unless it already chooses a GSS mode.
    /// </summary>
    /// <remarks>
    /// Npgsql's default, Prefer, tries GSS encryption first on every connection that can use TLS. The chiseled images
    /// have no Kerberos library, so the attempt can never succeed, and each one logged
    /// "libgssapi_krb5.so.2: cannot open shared object file" as an error while the connection went on with its
    /// password (found in the AKS install test of 1.0.0-rc.9, against Azure Database for PostgreSQL). A connection
    /// string that names a mode keeps it, so a reader who sets one is not overruled.
    /// </remarks>
    public static string? WithoutGssEncryption(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return connectionString;

        var parts = new DbConnectionStringBuilder();

        try
        {
            parts.ConnectionString = connectionString;
        }
        catch (ArgumentException)
        {
            // Npgsql says what is wrong with it more precisely than this could.
            return connectionString;
        }

        if (parts.ContainsKey("GSS Encryption Mode") || parts.ContainsKey("GssEncryptionMode"))
            return connectionString;

        return $"{connectionString.TrimEnd().TrimEnd(';')};GSS Encryption Mode=Disable";
    }
}
