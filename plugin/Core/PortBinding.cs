using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace revit_mcp_plugin.Core
{
    internal static class PortBinding
    {
        internal static int[] GetCandidates(int preferredPort)
        {
            var candidates = new List<int> { preferredPort };
            if (preferredPort >= 8080 && preferredPort <= 8089)
            {
                for (int port = preferredPort + 1; port <= 8089; port++)
                    candidates.Add(port);
                for (int port = 8080; port < preferredPort; port++)
                    candidates.Add(port);
            }
            else
            {
                for (int port = 8080; port <= 8089; port++)
                    candidates.Add(port);
            }
            return candidates.ToArray();
        }

        internal static TcpListener Bind(IEnumerable<int> candidates, IPAddress address, out int actualPort)
        {
            SocketException lastUnavailable = null;
            foreach (int candidate in candidates)
            {
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(address, candidate);
                    listener.Server.ExclusiveAddressUse = true;
                    listener.Start();
                    actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                    return listener;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse ||
                                                 ex.SocketErrorCode == SocketError.AccessDenied)
                {
                    lastUnavailable = ex;
                    try { listener?.Stop(); } catch { }
                }
                catch
                {
                    try { listener?.Stop(); } catch { }
                    throw;
                }
            }

            actualPort = 0;
            throw lastUnavailable ?? new SocketException((int)SocketError.AddressAlreadyInUse);
        }
    }
}
