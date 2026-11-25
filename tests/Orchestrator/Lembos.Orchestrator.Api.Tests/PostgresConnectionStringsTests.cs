using Lembos.ServiceDefaults.Data;
using Npgsql;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>The GSS mode every service's PostgreSQL connection carries.</summary>
[TestClass]
public class PostgresConnectionStringsTests
{
    // Why: Npgsql's default tries GSS encryption on every TLS connection, and the chiseled images have no Kerberos
    // library, so each attempt logged an error on a connection that worked.
    [TestMethod]
    public void AConnectionStringWithNoGssMode_HasGssTurnedOff()
    {
        var connection = PostgresConnectionStrings.WithoutGssEncryption(
            "Host=postgres;Port=5432;Database=orchestrator;Username=lembos;Password=p;SSL Mode=VerifyFull;");

        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.AreEqual(GssEncryptionMode.Disable, parsed.GssEncryptionMode);
        Assert.AreEqual(SslMode.VerifyFull, parsed.SslMode);
        Assert.AreEqual("p", parsed.Password);
    }

    // Why: an operator who chose a GSS mode, in the chart's extraConnectionParameters, must not be overruled.
    [TestMethod]
    [DataRow("GSS Encryption Mode=Require")]
    [DataRow("gssencryptionmode=Prefer")]
    public void AConnectionStringThatChoosesAGssMode_IsKept(string choice)
    {
        var connectionString = $"Host=postgres;Database=orchestrator;{choice}";

        Assert.AreEqual(connectionString, PostgresConnectionStrings.WithoutGssEncryption(connectionString));
    }

    [TestMethod]
    public void NoConnectionString_StaysNone()
    {
        Assert.IsNull(PostgresConnectionStrings.WithoutGssEncryption(null));
    }
}
