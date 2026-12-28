using System.Net;
using System.Net.Sockets;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A link that fails or is cut while it is being made is over, and fails no test that uses the relay.</summary>
public sealed class StallingRelayTests
{
    [Test]
    public async Task A_link_to_a_server_that_refuses_it_is_over()
    {
        var relay = StallingRelay.To($"Host=127.0.0.1;Port={FreePort()}");

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, PortOf(relay));
        await EndedAsync(client);

        await Assert.That(async () => await relay.DisposeAsync()).ThrowsNothing();
    }

    // Some of the cuts fall between the accept of a link and the start of its pumps.
    [Test]
    public async Task A_link_that_is_cut_while_it_is_made_is_over()
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var relay = StallingRelay.To(
            $"Host=127.0.0.1;Port={((IPEndPoint)server.LocalEndpoint).Port}"
        );

        for (var i = 0; i < 500; i++)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, PortOf(relay));
            relay.Cut();
        }

        await Assert.That(async () => await relay.DisposeAsync()).ThrowsNothing();
        server.Stop();
    }

    // Some of the ends fall between the accept of a link and the wait for the next one.
    [Test]
    public async Task A_relay_that_ends_while_it_takes_a_link_ends_without_a_failure()
    {
        var port = FreePort();

        await Assert
            .That(async () =>
            {
                for (var i = 0; i < 500; i++)
                {
                    var relay = StallingRelay.To($"Host=127.0.0.1;Port={port}");
                    using var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, PortOf(relay));
                    await relay.DisposeAsync();
                }
            })
            .ThrowsNothing();
    }

    private static int PortOf(StallingRelay relay) =>
        new Npgsql.NpgsqlConnectionStringBuilder(relay.Through("Host=127.0.0.1")).Port;

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return port;
    }

    // The relay closes its end of a link that it could not make.
    private static async Task EndedAsync(TcpClient client)
    {
        try
        {
            await client.GetStream().CopyToAsync(Stream.Null);
        }
        catch (IOException) { }
    }
}
