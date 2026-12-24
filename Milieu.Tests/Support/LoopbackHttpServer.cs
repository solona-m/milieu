using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace Milieu.Tests.Support;

/// <summary>Answers every request on 127.0.0.1 with one canned response and records each request's lines (TcpListener needs no URL reservation).</summary>
public sealed class LoopbackHttpServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly byte[] response;

    /// <summary>One entry per request: the request line, then the headers.</summary>
    public ConcurrentQueue<List<string>> Requests { get; } = new();

    public string BaseUrl { get; }

    public LoopbackHttpServer(int status, string body, string contentType = "application/json; charset=utf-8")
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 {status} X\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        response = [.. Encoding.ASCII.GetBytes(head), .. bytes];
        listener.Start();
        BaseUrl = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                var lines = new List<string>();
                while (await reader.ReadLineAsync() is { Length: > 0 } line) lines.Add(line);
                Requests.Enqueue(lines);
                await stream.WriteAsync(response);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException)
        {
            // Stopped, or the client hung up: the test's own assertions report it.
        }
    }

    public void Dispose() => listener.Stop();
}
