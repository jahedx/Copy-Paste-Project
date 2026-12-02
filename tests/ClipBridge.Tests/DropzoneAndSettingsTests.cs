using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using ClipBridge.Models;
using ClipBridge.Services;
using Xunit;

namespace ClipBridge.Tests;

public class DropzoneAndSettingsTests
{
    [Fact]
    public void SettingsService_SavesLoadsAndClampsBounds()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"clipbridge-test-{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(tempFile);
            var settings = new AppSettings
            {
                KeystrokeDelayMs = 9999,
                DropzonePort = 80,
                PasteHotkey = "Ctrl+Shift+V"
            };

            svc.Save(settings);
            var loaded = svc.Load();

            Assert.Equal(250, loaded.KeystrokeDelayMs);
            Assert.Equal(47890, loaded.DropzonePort);
            Assert.Equal("Ctrl+Shift+V", loaded.PasteHotkey);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task DropzoneServer_EnforcesPinAndTransfersTextAndFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"clipbridge-dz-{Guid.NewGuid():N}");
        var port = GetFreeTcpPort();
        using var server = new DropzoneServer(tempDir);

        try
        {
            server.Start(port);
            server.SetSharedText("initial local text");

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

            var ct = TestContext.Current.CancellationToken;

            // Missing/wrong PIN must return 401
            var unauth = await http.GetAsync("/api/state?pin=000000", ct);
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

            // Upload file with valid PIN
            var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/upload")
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("hello file"))
            };
            uploadReq.Headers.Add("X-Pin", server.Pin);
            uploadReq.Headers.Add("X-Filename", "note.txt");
            var uploadRes = await http.SendAsync(uploadReq, ct);
            uploadRes.EnsureSuccessStatusCode();

            // Download file back
            var downloaded = await http.GetStringAsync($"/api/download?pin={server.Pin}&name=note.txt", ct);
            Assert.Equal("hello file", downloaded);

            // Push text from remote browser
            var textReq = new HttpRequestMessage(HttpMethod.Post, "/api/text")
            {
                Content = new StringContent("from remote browser", Encoding.UTF8)
            };
            textReq.Headers.Add("X-Pin", server.Pin);
            var textRes = await http.SendAsync(textReq, ct);
            textRes.EnsureSuccessStatusCode();

            Assert.Equal("from remote browser", server.GetSharedText());
        }
        finally
        {
            server.Stop();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
