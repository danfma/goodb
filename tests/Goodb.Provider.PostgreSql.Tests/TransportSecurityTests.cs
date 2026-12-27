using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Goodb.Abstractions.Providers;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Provider.PostgreSql.Tests;

/// <summary>A connection is encrypted when the server offers it, on a server of its own that does.</summary>
public sealed class TransportSecurityTests
{
    private const string Folder = "/var/lib/postgresql/data";

    private static readonly PostgreSqlContainer Server = new PostgreSqlBuilder(
        "postgres:16-alpine"
    ).Build();

    [Before(Class)]
    public static async Task StartAsync()
    {
        using var key = RSA.Create(2048);

        var request = new CertificateRequest(
            "CN=localhost",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );

        var today = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(today.AddDays(-1), today.AddDays(1));

        await Server.StartAsync();
        await SaveAsync("server.crt", certificate.ExportCertificatePem());
        await SaveAsync("server.key", key.ExportPkcs8PrivateKeyPem());

        await Server.ExecAsync([
            "chown",
            "postgres",
            $"{Folder}/server.crt",
            $"{Folder}/server.key",
        ]);

        await Server.ExecAsync(["chmod", "600", $"{Folder}/server.key"]);
        await Server.ExecScriptAsync("ALTER SYSTEM SET ssl = on;");
        await Server.ExecScriptAsync("SELECT pg_reload_conf();");
        await WaitUntilOfferedAsync();
    }

    [After(Class)]
    public static async Task StopAsync() => await Server.DisposeAsync();

    [Test]
    [Arguments("", true)]
    [Arguments(";SSL Mode=Require", true)]
    [Arguments(";SSL Mode=Disable", false)]
    public async Task The_connection_string_says_whether_it_is_encrypted(string mode, bool expected)
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(
            Server.GetConnectionString() + mode
        );

        await Assert.That(await IsEncryptedAsync(dataSource)).IsEqualTo(expected);
    }

    private static async Task<bool> IsEncryptedAsync(IDataSource dataSource)
    {
        await using var session = await dataSource.OpenAsync();
        var answers = new List<bool>();

        await foreach (
            var isEncrypted in session.QueryAsync(
                new AdmittedStatement(
                    new("SELECT ssl FROM pg_stat_ssl WHERE pid = pg_backend_pid()")
                ),
                static row => row.GetValue<bool>(0)
            )
        )
        {
            answers.Add(isEncrypted);
        }

        return answers.Single();
    }

    private static Task SaveAsync(string name, string text) =>
        Server.CopyAsync(Encoding.ASCII.GetBytes(text), $"{Folder}/{name}");

    // The server reads its configuration again some time after it is told to.
    private static async Task WaitUntilOfferedAsync()
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var answer = await Server.ExecAsync(["psql", "-U", "postgres", "-Atc", "SHOW ssl"]);

            if (answer.Stdout.Trim() == "on")
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException("The server did not turn TLS on.");
    }
}
