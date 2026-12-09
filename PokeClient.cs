using System;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class PokeClient : IDisposable
{
    private static readonly ArraySegment<byte> Poke = new ArraySegment<byte>(Encoding.ASCII.GetBytes("poke"));
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private readonly SemaphoreSlim sendLock = new SemaphoreSlim(1);
    private ClientWebSocket socket;
    private int pendingSends;
    private bool started;
    private bool disposed;

    internal event Action<string> StateChanged;
    internal event Action Poked;
    internal event Action Paused;

    internal async void Start(Uri endpoint)
    {
        started = true;
        CancellationToken token = lifetime.Token;
        int delay = 1000;
        var random = new Random();
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            while (!token.IsCancellationRequested)
            {
                StateChanged("正在连接…");
                using (var connection = new ClientWebSocket())
                {
                    try
                    {
                        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            connect.CancelAfter(12000);
                            await connection.ConnectAsync(endpoint, connect.Token);
                        }
                        token.ThrowIfCancellationRequested();
                        socket = connection;
                        delay = 1000;
                        StateChanged("已连接");
                        await Receive(connection, token);
                        StateChanged("连接已关闭，正在重连…");
                    }
                    catch (WebSocketException error) { RetryStatus(error); }
                    catch (IOException error) { RetryStatus(error); }
                    catch (OperationCanceledException)
                    {
                        if (!token.IsCancellationRequested)
                            StateChanged("连接超时，正在重连…");
                    }
                    finally
                    {
                        socket = null;
                    }
                }
                await Task.Delay(delay + random.Next(500), token);
                delay = Math.Min(delay * 2, 15000);
            }
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                throw;
        }
        finally
        {
            lifetime.Dispose();
        }
    }

    private async Task Receive(ClientWebSocket connection, CancellationToken token)
    {
        var buffer = new byte[16];
        int length = 0;
        while (!token.IsCancellationRequested)
        {
            WebSocketReceiveResult part = await connection.ReceiveAsync(
                new ArraySegment<byte>(buffer, length, buffer.Length - length), token);
            token.ThrowIfCancellationRequested();
            if (part.MessageType == WebSocketMessageType.Close)
                return;
            length += part.Count;
            if (part.MessageType != WebSocketMessageType.Text || (!part.EndOfMessage && length == buffer.Length))
                throw new IOException("联机服务返回了无效消息。");
            if (!part.EndOfMessage)
                continue;
            string action = Encoding.ASCII.GetString(buffer, 0, length);
            length = 0;
            if (action == "poke")
                Poked();
            else if (action == "paused")
                Paused();
            else
                throw new IOException("联机服务返回了未知消息。");
            await Task.Yield();
        }
    }

    internal async Task<bool> Send()
    {
        var current = socket;
        if (current == null || current.State != WebSocketState.Open || pendingSends >= 32)
            return false;

        CancellationToken token = lifetime.Token;
        pendingSends++;
        try
        {
            await sendLock.WaitAsync(token);
            try
            {
                if (socket != current || current.State != WebSocketState.Open)
                    return false;
                await current.SendAsync(Poke, WebSocketMessageType.Text, true, token);
                return true;
            }
            finally
            {
                sendLock.Release();
            }
        }
        catch (WebSocketException error)
        {
            RetryStatus(error);
            if (socket == current)
                current.Abort();
            return false;
        }
        catch (OperationCanceledException) { return false; }
        catch (ObjectDisposedException) { return false; }
        finally
        {
            pendingSends--;
        }
    }

    private void RetryStatus(Exception error)
    {
        if (!disposed)
            StateChanged("正在重连：" + error.Message);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        lifetime.Cancel();
        if (!started)
            lifetime.Dispose();
        if (socket != null)
            socket.Abort();
    }
}
