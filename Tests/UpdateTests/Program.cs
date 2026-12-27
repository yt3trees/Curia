using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Curia.Services;

int failures = 0;

async Task Test(string name, Func<Task> body)
{
    try
    {
        await body();
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine("FAIL " + name + ": " + ex);
    }
}

void TestSync(string name, Action body) =>
    Test(name, () => { body(); return Task.CompletedTask; }).GetAwaiter().GetResult();

// UpdateClient tests
foreach (var (channel, route) in new[] { ("stable", "latest/download"), ("latest", "download/latest") })
{
    using var fixture = new UpdateClientFixture();
    await Test($"UpdateClient verifies and reuses only matching ZIP ({channel})", async () =>
    {
        fixture.Publish(channel);
        var manifest = Harness.IsType<UpdateManifest>(await fixture.Client.CheckAsync(channel, default));
        var file = await fixture.Client.DownloadAsync(manifest, default);
        Harness.Check(fixture.ZipBytes.SequenceEqual(File.ReadAllBytes(file)), "Downloaded ZIP content mismatch.");
        Harness.Check(file == await fixture.Client.DownloadAsync(manifest, default), "Cached ZIP was not reused.");
        Harness.Check(fixture.Requests.Count == 3, $"Expected 3 requests, got {fixture.Requests.Count}.");
        Harness.Check(fixture.Requests.All(url => url.StartsWith($"{UpdateManifest.Releases}/{route}/", StringComparison.Ordinal)),
            "Unexpected request route: " + string.Join(", ", fixture.Requests));
        File.WriteAllText(file, "bad cache");
        await fixture.Client.DownloadAsync(manifest, default);
        Harness.Check(fixture.Requests.Count == 4, $"Expected 4 requests after cache corruption, got {fixture.Requests.Count}.");
        Harness.Check(fixture.ZipBytes.SequenceEqual(File.ReadAllBytes(file)), "Corrupted cache was not replaced.");
    });
}

{
    using var fixture = new UpdateClientFixture();
    await Test("UpdateClient reports download progress", async () =>
    {
        fixture.Publish();
        var manifest = Harness.IsType<UpdateManifest>(await fixture.Client.CheckAsync("stable", default));
        var reports = new List<(long, long?)>();
        await fixture.Client.DownloadAsync(manifest, default, new ListProgress(reports));
        Harness.Check(reports.Count == 2 && reports[0] == (0L, 3L) && reports[1] == (3L, 3L),
            "Unexpected progress reports: " + string.Join(", ", reports));
    });
}

{
    using var fixture = new UpdateClientFixture();
    await Test("UpdateClient rejects tampering, wrong channel, wrong file, and bad hash", async () =>
    {
        fixture.Publish();
        var tampered = fixture.Assets["update.json"];
        tampered[0] ^= 1;
        await Harness.ThrowsAsync<InvalidDataException>(() => fixture.Client.CheckAsync("stable", default),
            "Tampered manifest was accepted.");
        fixture.Publish("latest");
        await Harness.ThrowsAsync<InvalidDataException>(() => fixture.Client.CheckAsync("stable", default),
            "Wrong channel was accepted.");
        fixture.Publish(file: "../alternate.zip");
        await Harness.ThrowsAsync<InvalidDataException>(() => fixture.Client.CheckAsync("stable", default),
            "Wrong package name was accepted.");
        fixture.Publish();
        fixture.Assets[UpdateClient.Package] = [4];
        var manifest = Harness.IsType<UpdateManifest>(await fixture.Client.CheckAsync("stable", default));
        await Harness.ThrowsAsync<InvalidDataException>(() => fixture.Client.DownloadAsync(manifest, default),
            "SHA-256 mismatch was accepted.");
        Harness.Check(Directory.GetFiles(fixture.Cache).Length == 0, "Cache directory was not empty after failed download.");
    });
}

{
    using var fixture = new UpdateClientFixture();
    await Test("UpdateClient skips unsigned build, missing release, and non-newer builds", async () =>
    {
        var dev = fixture.DevClient;
        Harness.Check(!dev.Enabled, "Unsigned client should be disabled.");
        Harness.Check(await dev.CheckAsync("stable", default) is null, "Unsigned client should not check for updates.");
        Harness.Check(fixture.Requests.Count == 0, "Unsigned client made HTTP requests.");
        Harness.Check(await fixture.Client.CheckAsync("stable", default) is null, "Missing release was not skipped.");
        fixture.Publish(number: 10);
        Harness.Check(await fixture.Client.CheckAsync("stable", default) is null, "Equal build number was not skipped.");
        fixture.Publish("latest", 9);
        Harness.Check(await fixture.Client.CheckAsync("latest", default) is null, "Older build number was not skipped.");
    });
}

// Curia.Updater integration tests
foreach (var restart in new[] { false, true })
{
    TestSync($"Updater preserves user files and rolls back failed restart (restart={restart})", () =>
    {
        var dir = Harness.NewTempDir();
        try
        {
            string install = Path.Combine(dir, "install");
            Directory.CreateDirectory(install);
            string[] names = ["Curia.exe", "Curia.Updater.exe"];
            foreach (string name in names) File.WriteAllText(Path.Combine(install, name), "original");
            Directory.CreateDirectory(Path.Combine(install, "profiles"));
            File.WriteAllText(Path.Combine(install, "profiles", "user.json"), "user");
            string zip = Path.Combine(dir, "update.zip");
            Harness.CreateZip(zip, names.Select(n => (n, "new"))
                .Append(("profiles/user.json", "overwrite")).ToArray());

            var result = Harness.RunUpdater(install, zip, Harness.Sha256(zip), restart);
            Harness.Check(result.ExitCode == (restart ? 1 : 0),
                $"Unexpected updater exit code {result.ExitCode}: {result.Error}");
            foreach (string name in names)
                Harness.Check(File.ReadAllText(Path.Combine(install, name)) == (restart ? "original" : "new"),
                    $"Unexpected content for {name}.");
            Harness.Check(File.ReadAllText(Path.Combine(install, "profiles", "user.json")) == "user",
                "Unrelated user file was modified.");
        }
        finally { Directory.Delete(dir, true); }
    });
}

TestSync("Updater rolls back earlier files when a destination is locked", () =>
{
    if (!OperatingSystem.IsWindows()) return;
    var dir = Harness.NewTempDir();
    try
    {
        string install = Path.Combine(dir, "install");
        Directory.CreateDirectory(install);
        string[] names = ["Curia.exe", "Curia.Updater.exe"];
        foreach (string name in names) File.WriteAllText(Path.Combine(install, name), "original");
        string zip = Path.Combine(dir, "update.zip");
        Harness.CreateZip(zip, names.Select(n => (n, "new")).ToArray());

        using (var locked = new FileStream(Path.Combine(install, names[1]), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = Harness.RunUpdater(install, zip, Harness.Sha256(zip), false);
            Harness.Check(result.ExitCode != 0, "Updater succeeded despite a locked destination: " + result.Error);
        }
        foreach (string name in names)
            Harness.Check(File.ReadAllText(Path.Combine(install, name)) == "original",
                $"Locked-destination rollback failed for {name}.");
    }
    finally { Directory.Delete(dir, true); }
});

foreach (var traversal in new[] { false, true })
{
    TestSync($"Updater rejects bad hash or traversal without changing installation (traversal={traversal})", () =>
    {
        var dir = Harness.NewTempDir();
        try
        {
            string install = Path.Combine(dir, "install");
            Directory.CreateDirectory(install);
            string original = Path.Combine(install, "Curia.exe");
            File.WriteAllText(original, "original");
            string zip = Path.Combine(dir, "update.zip");
            Harness.CreateZip(zip, (traversal ? "../outside" : "Curia.exe", "replacement"));
            string hash = traversal ? Harness.Sha256(zip) : new string('0', 64);

            var result = Harness.RunUpdater(install, zip, hash, false);
            Harness.Check(result.ExitCode != 0, "Updater accepted an invalid package.");
            Harness.Check(result.Error.Contains(traversal ? "Invalid package path" : "hash mismatch", StringComparison.OrdinalIgnoreCase),
                "Unexpected updater error: " + result.Error);
            Harness.Check(File.ReadAllText(original) == "original", "Installed file was modified.");
            Harness.Check(!File.Exists(Path.Combine(dir, "outside")), "Path traversal wrote outside install dir.");
        }
        finally { Directory.Delete(dir, true); }
    });
}

Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;

static class Harness
{
    public static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static T IsType<T>(object? value) where T : class =>
        value as T ?? throw new Exception($"Expected {typeof(T).Name}, got {value?.GetType().Name ?? "null"}.");

    public static async Task ThrowsAsync<TException>(Func<Task> action, string message) where TException : Exception
    {
        try { await action(); }
        catch (TException) { return; }
        throw new Exception(message);
    }

    public static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "curia-updater-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public static void CreateZip(string path, params (string Name, string Content)[] entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    public static (int ExitCode, string Error) RunUpdater(string installDir, string zip, string sha256, bool restart)
    {
        string updaterDll = Path.Combine(AppContext.BaseDirectory, "Curia.Updater.dll");
        Check(File.Exists(updaterDll), "Missing Curia.Updater.dll next to the test runner.");
        string runtimeconfig = Path.Combine(AppContext.BaseDirectory, "Curia.Updater.runtimeconfig.json");
        if (!File.Exists(runtimeconfig))
            runtimeconfig = Path.ChangeExtension(typeof(Harness).Assembly.Location, ".runtimeconfig.json");
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardError = true };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig");
        start.ArgumentList.Add(runtimeconfig);
        start.ArgumentList.Add(updaterDll);
        foreach (string arg in new[] { "--package", zip, "--sha256", sha256, "--install-dir", installDir, "--parent-pid", "2147483647" })
            start.ArgumentList.Add(arg);
        if (restart) start.ArgumentList.Add("--restart");
        using var process = Process.Start(start) ?? throw new Exception("Could not start Curia.Updater.");
        string error = process.StandardError.ReadToEnd();
        Check(process.WaitForExit(30000), "Updater timed out.");
        return (process.ExitCode, error);
    }
}

sealed class UpdateClientFixture : IDisposable
{
    private readonly RSA _key = RSA.Create(2048);
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "curia-updateclient-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _zip = [1, 2, 3];
    private readonly HttpClient _http;
    private readonly UpdateClient _client;
    private readonly Dictionary<string, byte[]> _assets = [];
    private readonly List<string> _requests = [];

    public UpdateClientFixture()
    {
        _http = new HttpClient(new MockGitHub(_assets, _requests));
        _client = new UpdateClient(_http, new UpdateBuild("1.0.0", "stable", new string('a', 40), 10,
            _key.ExportSubjectPublicKeyInfoPem()), _cache);
    }

    public UpdateClient Client => _client;
    public UpdateClient DevClient => new(_http, null, _cache);
    public IReadOnlyList<string> Requests => _requests;
    public Dictionary<string, byte[]> Assets => _assets;
    public string Cache => _cache;
    public byte[] ZipBytes => _zip;

    public void Publish(string channel = "stable", long number = 11, string file = UpdateClient.Package)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = "1.1.0", channel, commit = new string('b', 40), buildNumber = number,
            sha256 = Convert.ToHexString(SHA256.HashData(_zip)).ToLowerInvariant(), file
        });
        _assets["update.json"] = json;
        _assets["update.json.sig"] = _key.SignData(json, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        _assets[UpdateClient.Package] = _zip;
    }

    public void Dispose()
    {
        _http.Dispose();
        _key.Dispose();
        if (Directory.Exists(_cache)) Directory.Delete(_cache, true);
    }

    private sealed class MockGitHub(Dictionary<string, byte[]> assets, List<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            requests.Add(uri.AbsoluteUri);
            return Task.FromResult(assets.TryGetValue(uri.Segments[^1], out var data)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}

sealed class ListProgress(List<(long Received, long? Total)> reports) : IProgress<(long Received, long? Total)>
{
    public void Report((long Received, long? Total) value) => reports.Add(value);
}
