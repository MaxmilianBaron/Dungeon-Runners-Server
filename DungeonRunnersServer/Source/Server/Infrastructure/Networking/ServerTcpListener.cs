using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DungeonRunners.Engine;

namespace DungeonRunners.Networking;

public sealed class ServerTcpListener
{
    private TcpListener _listener;
    public event Action<TcpClient> OnClientConnected;

    public void Start(string ipAddress, int port)
    {
        if (_listener != null)
            throw new InvalidOperationException("TCP listener already running");

        var listener = new TcpListener(IPAddress.Parse(ipAddress), port);
        listener.Start();
        _listener = listener;
        _ = AcceptClientsAsync(listener);
    }

    public void Stop() => Interlocked.Exchange(ref _listener, null)?.Stop();

    private async Task AcceptClientsAsync(TcpListener listener)
    {
        while (ReferenceEquals(listener, Volatile.Read(ref _listener)))
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                Core.MainThreadDispatcher.Enqueue(() => Dispatch(listener, client));
            }
            catch (Exception) when (!ReferenceEquals(listener, Volatile.Read(ref _listener)))
            {
                return;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[TCP-LISTENER] accept state=failed message='{ex}'");
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private void Dispatch(TcpListener listener, TcpClient client)
    {
        var handler = OnClientConnected;
        if (handler == null || !ReferenceEquals(listener, _listener))
        {
            client.Dispose();
            return;
        }

        try { handler(client); }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
