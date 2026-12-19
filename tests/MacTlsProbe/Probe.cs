using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Tests.Network;

bool useDefault = args.Contains("--apple-tls12");
if (useDefault) AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", false);
AppContext.TryGetSwitch("System.Net.Security.UseNetworkFramework", out bool nf);
Console.WriteLine($"=== {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}, UseNetworkFramework={nf}");

string dir = Directory.CreateTempSubdirectory("tlsprobe").FullName;
using var rsa = RSA.Create(2048);
using var cert = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
    .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
string certPath = Path.Combine(dir, "c.pem"), keyPath = Path.Combine(dir, "k.pem");
File.WriteAllText(certPath, cert.ExportCertificatePem());
File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
int FreePort() { var l = new TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); int p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

byte[] hash = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
using var server = new FakeLsbLobbyServer(1000, hash);
server.Characters.Add(new FakeLsbLobbyServer.Character { Id = 21828, Name = "Knot", Race = 2, Face = 5, Job = 4, Nation = 1, Zone = 236 });
server.Characters.Add(new FakeLsbLobbyServer.Character { Id = 21900, Name = "Blm", Race = 7, Face = 14, Job = 6, Size = 2, Zone = 0x101 });
int auth = FreePort(), data = FreePort(), view = FreePort();
var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3") { RedirectStandardOutput = true };
foreach (string a in new[] { Path.Combine(AppContext.BaseDirectory, "tlsproxy.py"), certPath, keyPath, $"{auth}", $"{data}:{server.DataPort}", $"{view}:{server.ViewPort}" }) psi.ArgumentList.Add(a);
using var proxy = Process.Start(psi)!;
var ready = new TaskCompletionSource();
proxy.OutputDataReceived += (_, e) => { if (e.Data == null) return; Console.WriteLine("  [openssl server] " + e.Data); if (e.Data == "READY") ready.TrySetResult(); };
proxy.BeginOutputReadLine();
await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));

int failed = 0;
async Task Step(string name, Func<Task<string>> run)
{
    var sw = Stopwatch.StartNew();
    try { Console.WriteLine($"PASS {name}: {await run()} ({sw.ElapsedMilliseconds} ms)"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name} ({sw.ElapsedMilliseconds} ms)\n{ex}\n"); }
}
async Task<string> Expect<T>(Func<Task> run, Func<T, bool> ok) where T : Exception
{
    try { await run(); } catch (T ex) when (ok(ex)) { return $"{ex.GetType().Name}: {ex.Message}"; }
    throw new Exception("no exception");
}

try
{
    string key = LsbLobbyTls.KeyFingerprint(cert);
    KnownServerCertificateStore Store() => new(Path.Combine(dir, Guid.NewGuid() + ".json"));
    await Step("auth refuses an untrusted certificate", () => Expect<UntrustedServerCertificateException>(
        () => new LsbLoginClient { CertificateStore = Store() }.AuthenticateAsync("127.0.0.1", auth, "user", "pass"), _ => true));
    LsbAuthentication? login = null;
    await Step("auth after trusting the certificate", async () =>
    {
        login = await new LsbLoginClient { CertificateStore = Store(), ConfirmServerCertificate = (_, _) => Task.FromResult(true) }
            .AuthenticateAsync("127.0.0.1", auth, "user", "pass");
        return $"account {login.AccountId}, lobby TLS {login.LobbyUsesTls}, key matches {login.ServerKeyFingerprint == key}";
    });
    await Step("lobby refuses another key", () => Expect<LobbyServerKeyMismatchException>(
        () => new LsbLoginClient().OpenLobbyAsync("127.0.0.1", data, view, 1000, hash, lobbyServerKey: "SHA256:other"), _ => true));
    await Step("select a character over both TLS channels", async () =>
    {
        var t = await new LsbLoginClient().SelectCharacterAsync("127.0.0.1", data, view, 1000, hash, targetCharacterSlot: 2, lobbyServerKey: key);
        return t.CharacterName;
    });
    await Step("TLS client against a plain lobby suggests Plain", () => Expect<Exception>(async () =>
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", server.ViewPort);
        await LsbLobbyTls.AuthenticateAsync(tcp.GetStream(), "127.0.0.1", server.ViewPort, "view", key, TimeSpan.FromSeconds(2), default);
    }, ex => ex.Message.Contains("Plain")));
}
finally { proxy.Kill(); }
Console.WriteLine($"=== {failed} failed");
return failed;
