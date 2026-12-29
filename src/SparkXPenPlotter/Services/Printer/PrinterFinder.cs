using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <param name="Name">The one the printer has on the network. Empty when it does not tell it.</param>
public sealed record FoundPrinter(PrinterAddress Address, string Name)
{
    public override string ToString() => Name == "" ? Address.ToString() : $"{Name} · {Address}";
}

/// <summary>
/// Looks for the printers on the network of this computer, for whoever does not know their address. They are only asked who
/// they are: whatever they are doing goes on.
/// </summary>
public static class PrinterFinder
{
    private const int LargestNetwork = 1022; // Addresses. Of a larger one only those near this computer are tried
    private const int Parallelism = 128;
    private static readonly TimeSpan ConnectionLimit = TimeSpan.FromSeconds(2); // Most of the addresses belong to nobody

    /// <exception cref="OperationCanceledException">Interrupted by <paramref name="ct"/>.</exception>
    public static async Task<List<FoundPrinter>> FindAsync(CancellationToken ct = default)
    {
        foreach (List<PrinterAddress> places in await Task.Run(FindPlaces, ct))
        {
            var found = new ConcurrentBag<FoundPrinter>();
            var options = new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct };
            await Parallel.ForEachAsync(places, options, async (address, token) =>
            {
                if (await AskAsync(address, token) is FoundPrinter printer) found.Add(printer);
            });
            if (!found.IsEmpty) return found.OrderBy(printer => places.IndexOf(printer.Address)).ToList();
        }
        return new List<FoundPrinter>();
    }

    private static async Task<FoundPrinter?> AskAsync(PrinterAddress address, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ConnectionLimit);
        try
        {
            using var connection = new TcpClient();
            await connection.ConnectAsync(address.Host, address.Port, limit.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
        return await new MoonrakerClient(address).FindNameAsync(ct) is string name ? new FoundPrinter(address, name) : null;
    }

    /// <summary>
    /// The addresses to try: first those of the networks with a router, then the others, which are often made by programs
    /// such as the virtual machines.
    /// </summary>
    private static List<List<PrinterAddress>> FindPlaces()
    {
        var withRouter = new List<PrinterAddress>();
        var others = new List<PrinterAddress>();
        try
        {
            foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
            {
                bool isUsed = network.OperationalStatus == OperationalStatus.Up
                    && network.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel);
                if (!isUsed) continue;

                IPInterfaceProperties properties = network.GetIPProperties();
                bool hasRouter = properties.GatewayAddresses.Any(gateway => IsAssigned(gateway.Address));
                foreach (UnicastIPAddressInformation own in properties.UnicastAddresses.Where(own => IsAssigned(own.Address)))
                {
                    (hasRouter ? withRouter : others).AddRange(FindHosts(own.Address, own.IPv4Mask)
                        .Select(host => new PrinterAddress(host.ToString(), PrinterAddress.DefaultPort)));
                }
            }
        }
        catch (NetworkInformationException)
        {
            // The networks are changing: those already read are enough
        }
        return new List<List<PrinterAddress>> { withRouter.Distinct().ToList(), others.Distinct().ToList() };
    }

    /// <summary>An IPv4 address given by a network. Without one, Windows takes by itself one that begins with 169.254.</summary>
    private static bool IsAssigned(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && !address.Equals(IPAddress.Any)
        && address.GetAddressBytes() is not [169, 254, ..];

    /// <summary>The addresses the other devices of a network can have, given the one of this computer.</summary>
    public static List<IPAddress> FindHosts(IPAddress address, IPAddress mask)
    {
        uint own = BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());
        uint network = BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
        if (~network > LargestNetwork + 1) network = 0xFFFFFF00;

        // The first and the last one are the network itself and all of its devices together
        uint first = own & network;
        uint last = first | ~network;
        var hosts = new List<IPAddress>();
        for (uint host = first + 1; host < last; host++)
        {
            if (host == own) continue;

            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, host);
            hosts.Add(new IPAddress(bytes));
        }
        return hosts;
    }
}
