using Aloe.CommonLib;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0114: package sources at HTTPS addresses, read from a TLS server on this computer.</summary>
public sealed class PackageHttpsSourceTests
{
    [Test]
    public void Restore_ReadsThePackagesOnceAndThenWorksOffline()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Publish("lib", "1.2.0", ("core", "1.x"));
        var project = work.Path("app");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "aloe.config.json"), JsonSerializer.Serialize(new
        {
            formatVersion = 1, name = "app", version = "1.0.0", sources = new[] { work.Server.Address + "/repo/" },
            dependencies = new[] { new { name = "lib", versionRange = "1.x" } }
        }));
        var result = AloeProject.Restore(project, new AloeProjectOptions { Cache = work.Cache });
        Assert.That(result.Extracted.Select(item => $"{item.Name}@{item.Version}"), Is.EquivalentTo(new[] { "core@1.0.0", "lib@1.2.0" }));
        Assert.That(work.Server.Requests, Is.EquivalentTo(new[]
        {
            "/repo/aloe-repo.json", "/repo/core/1.0.0/core-1.0.0.aloepkg", "/repo/lib/1.2.0/lib-1.2.0.aloepkg"
        }));

        // The index is read again, the archives come from the cache.
        Directory.Delete(Path.Combine(project, ".aloe"), recursive: true);
        AloeProject.Restore(project, new AloeProjectOptions { Cache = work.Cache });
        Assert.That(work.Server.Requests, Has.Count.EqualTo(4));

        Directory.Delete(Path.Combine(project, ".aloe"), recursive: true);
        Assert.That(AloeProject.Restore(project, new AloeProjectOptions { Cache = work.Cache, Offline = true }).Extracted, Has.Count.EqualTo(2));
        Assert.That(work.Server.Requests, Has.Count.EqualTo(4));
    }

    [Test]
    public void FoldersAndAddresses_AreSearchedInOrder()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var folder = work.Path("folder");
        AloePackageRepository.Add(folder, work.LastArchive);
        string[] sources = [folder, work.Source];
        Assert.That(AloePackageRepository.List(sources, work.Reader).Select(item => item.Source), Is.EqualTo(new[] { Path.GetFullPath(folder), work.Source }));
        Assert.That(AloePackageRepository.Fetch([work.Source, folder], "lib", "1.0.0", work.Reader).Source, Is.EqualTo(work.Source));

        var other = work.Path("other");
        AloePackageRepository.Add(other, work.Pack("lib", "1.0.0", "other content"));
        var error = Assert.Throws<InvalidDataException>(() => AloePackageRepository.Fetch([other, work.Source], "lib", "1.0.0", work.Reader));
        Assert.That(error!.Message, Does.Contain("different SHA-256").And.Contain(work.Source));
    }

    [Test]
    public void ChangedArchive_IsNotUsed()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var archive = Path.Combine(work.Repo, "lib", "1.0.0", "lib-1.0.0.aloepkg");
        var bytes = File.ReadAllBytes(archive);
        bytes[^1] ^= 1;
        File.WriteAllBytes(archive, bytes);
        Assert.Throws<InvalidDataException>(() => work.Cache.Acquire([work.Source], "lib", "1.0.0"));
        Assert.Throws<InvalidDataException>(() => AloePackageRepository.Fetch([work.Source], "lib", "1.0.0", work.Reader));
        Assert.That(Directory.GetFiles(Path.Combine(work.Cache.Root, "sha256")), Is.Empty);
    }

    [TestCase("/missing", "was not found")]
    [TestCase("/status/401", "authentication are not supported")]
    [TestCase("/status/403", "authentication are not supported")]
    [TestCase("/status/500", "HTTP 500")]
    [TestCase("/status/204", "HTTP 204")]
    [TestCase("/to-http", "HTTP 302")]
    [TestCase("/loop", "HTTP 302")]
    [TestCase("/cut", "could not be read")]
    [TestCase("/silent", "nothing arrived for 3 seconds")]
    [TestCase("/stall", "nothing arrived for 3 seconds")]
    public void FailedReads_NameTheAddress(string path, string message)
    {
        using var work = new Work(message.StartsWith("nothing", StringComparison.Ordinal) ? 3 : 20);
        var error = Assert.Catch<IOException>(() => AloePackageRepository.List([work.Server.Address + path], work.Reader));
        Assert.That(error!.Message, Does.Contain(message).And.Contain(work.Server.Address + path + "/aloe-repo.json"));
        Assert.That(work.Server.Requests, Does.Contain(path + "/aloe-repo.json"));
    }

    [Test]
    public void Redirection_ToAnotherHttpsAddressIsFollowed()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var source = work.Server.Address + "/moved";
        Assert.That(work.Cache.Acquire([source], "lib", "1.0.0").Source, Is.EqualTo(source));
    }

    [Test]
    public void LargeFiles_AreRefusedWithAndWithoutALength()
    {
        using var work = new Work();
        foreach (var path in new[] { "/length", "/no-length" })
        {
            Assert.That(work.Reader.Read(work.Server.Address + path, 1000), Has.Length.EqualTo(1000));
            Assert.That(Assert.Throws<InvalidDataException>(() => work.Reader.Read(work.Server.Address + path, 999))!.Message, Does.Contain("larger than 999 bytes"));
        }
    }

    [Test]
    public void UntrustedCertificateAndClosedPort_AreErrors()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        Assert.That(Assert.Throws<IOException>(() => AloePackageRepository.List([work.Source]))!.Message, Does.Contain("could not be read"));
        Assert.That(work.Server.Requests, Is.Empty);
        var address = work.Server.Address;
        work.Server.Dispose();
        Assert.Throws<IOException>(() => AloePackageRepository.List([address], work.Reader));
    }

    [TestCase("http://example.invalid/repo", "https://")]
    [TestCase("file://C:/repo", "https://")]
    [TestCase("https://user:secret@example.invalid/repo", "authentication")]
    [TestCase("https://example.invalid/repo?token=secret", "authentication")]
    [TestCase("https://example.invalid/repo#secret", "authentication")]
    public void OtherAddresses_AreNotSupported(string source, string message)
    {
        var error = Assert.Throws<NotSupportedException>(() => AloePackageRepository.List([source]));
        Assert.That(error!.Message, Does.Contain(message).And.Not.Contain("secret"));
    }

    [Test]
    public void Add_WritesToFoldersOnly() =>
        Assert.Throws<NotSupportedException>(() => AloePackageRepository.Add("https://example.invalid/repo", "missing.aloepkg"));

    [Test]
    public void Addresses_AreWrittenInOneWay()
    {
        Assert.That(AloePackageSource.Normalize("HTTPS://Example.invalid:443/a/../repo//"), Is.EqualTo("https://example.invalid/repo"));
        Assert.That(AloePackageSource.Normalize("https://example.invalid"), Is.EqualTo("https://example.invalid"));
        Assert.Throws<ArgumentException>(() => AloePackageSource.Normalize("https://"));
    }

    private sealed class Work : IDisposable
    {
        private readonly string root = Directory.CreateTempSubdirectory("aloe-https-").FullName;

        public Work(int patience = 20)
        {
            Directory.CreateDirectory(Repo);
            Server = new TlsServer(root);
            var handler = AloeHttpsReader.CreateHandler();
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == TlsServer.Thumbprint;
            Reader = new AloeHttpsReader(handler, TimeSpan.FromSeconds(patience));
            Cache = new AloePackageCache(Path("cache"), null, Reader);
        }

        public TlsServer Server { get; }
        public AloeHttpsReader Reader { get; }
        public AloePackageCache Cache { get; }
        public string Repo => Path("repo");
        public string Source => Server.Address + "/repo";
        public string LastArchive { get; private set; } = "";
        public string Path(string name) => System.IO.Path.Combine(root, name);

        public void Publish(string name, string version, params (string Name, string Range)[] dependencies) =>
            AloePackageRepository.Add(Repo, Pack(name, version, name + version, dependencies));

        public string Pack(string name, string version, string content, params (string Name, string Range)[] dependencies)
        {
            var folder = Directory.CreateDirectory(Path(Guid.NewGuid().ToString("N"))).FullName;
            var (abc, meta) = (System.IO.Path.Combine(folder, "p.abc"), System.IO.Path.Combine(folder, "p.meta.json"));
            File.WriteAllText(abc, content);
            File.WriteAllText(meta, JsonSerializer.Serialize(new
            {
                formatVersion = 1, package = new { name, version }, dependencies = dependencies.Select(d => new { name = d.Name, versionRange = d.Range })
            }));
            LastArchive = System.IO.Path.Combine(folder, "p.aloepkg");
            AloePackageArchive.Pack(abc, meta, LastArchive);
            return LastArchive;
        }

        public void Dispose()
        {
            Reader.Dispose();
            Server.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Serves the files of a folder and some broken answers; each connection gets one answer.</summary>
    private sealed class TlsServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private static readonly X509Certificate2 Certificate = CreateCertificate();
        private static readonly SslServerAuthenticationOptions Options = new()
        {
            ServerCertificateContext = SslStreamCertificateContext.Create(Certificate, null, offline: true)
        };
        private readonly string root;

        public TlsServer(string root)
        {
            this.root = root;
            listener.Start();
            Address = $"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            _ = AcceptAsync();
        }

        public string Address { get; }
        public static string Thumbprint => Certificate.GetCertHashString();
        public ConcurrentQueue<string> Requests { get; } = new();

        private static X509Certificate2 CreateCertificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
#pragma warning disable SYSLIB0057 // the replacement does not exist in .NET 8; Windows needs the key in this form for a server
            return new X509Certificate2(created.Export(X509ContentType.Pfx));
#pragma warning restore SYSLIB0057
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true) _ = AnswerAsync(await listener.AcceptTcpClientAsync(stop.Token));
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = new SslStream(client.GetStream()))
                {
                    await stream.AuthenticateAsServerAsync(Options, stop.Token);
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var path = (await reader.ReadLineAsync(stop.Token))!.Split(' ')[1];
                    while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 }) { }
                    Requests.Enqueue(path);
                    await WriteAsync(stream, path);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or System.Security.Authentication.AuthenticationException) { }
        }

        private async Task WriteAsync(SslStream stream, string path)
        {
            async Task Send(string status, string headers, byte[] body)
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\n{headers}\r\n"), stop.Token);
                await stream.WriteAsync(body, stop.Token);
                await stream.FlushAsync(stop.Token);
            }

            var parts = path.Split('/');
            switch (parts[1])
            {
                case "status": await Send(parts[2] + " Status", "Content-Length: 0\r\n", []); break;
                case "to-http": await Send("302 Found", "Location: http://localhost/repo/aloe-repo.json\r\nContent-Length: 0\r\n", []); break;
                case "loop": await Send("302 Found", $"Location: {path}\r\nContent-Length: 0\r\n", []); break;
                case "moved": await Send("302 Found", $"Location: /repo/{string.Join('/', parts[2..])}\r\nContent-Length: 0\r\n", []); break;
                case "cut": await Send("200 OK", "Content-Length: 100\r\n", new byte[10]); break;
                case "silent": await Task.Delay(Timeout.Infinite, stop.Token); break;
                case "stall":
                    await Send("200 OK", "Content-Length: 100\r\n", new byte[10]);
                    await Task.Delay(Timeout.Infinite, stop.Token);
                    break;
                case "length": await Send("200 OK", "Content-Length: 1000\r\n", new byte[1000]); break;
                case "no-length": await Send("200 OK", "", new byte[1000]); break;
                default:
                    var file = System.IO.Path.Combine(root, path.TrimStart('/'));
                    if (!File.Exists(file)) { await Send("404 Not Found", "Content-Length: 0\r\n", []); break; }
                    var bytes = await File.ReadAllBytesAsync(file, stop.Token);
                    await Send("200 OK", $"Content-Length: {bytes.Length}\r\n", bytes);
                    break;
            }
            await stream.ShutdownAsync();
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
        }
    }
}
