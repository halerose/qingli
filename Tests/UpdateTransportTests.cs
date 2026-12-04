using System.Net;
using System.Net.Sockets;
using PurgeWin.Services;

internal static class UpdateTransportTests
{
    internal static async Task<bool> ReportsRedirectAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var serve = ServeRedirectAsync(listener, timeout.Token);
        using var http = UpdateService.CreateHttpClient();
        try
        {
            using var response = await http.GetAsync($"http://127.0.0.1:{endpoint.Port}/release", timeout.Token);
            return response.StatusCode == HttpStatusCode.Found &&
                response.Headers.Location?.OriginalString == "/asset";
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            await timeout.CancelAsync();
            try { await serve; }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    private static async Task ServeRedirectAsync(TcpListener listener, CancellationToken token)
    {
        using var connection = await listener.AcceptTcpClientAsync(token);
        using var stream = connection.GetStream();
        using var request = new StreamReader(stream);
        while (await request.ReadLineAsync(token) is { Length: > 0 }) { }
        await stream.WriteAsync("HTTP/1.1 302 Found\r\nLocation: /asset\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
    }
}
