using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using TimeTrace.Core;
using TimeTrace.Models;

namespace TimeTrace.Desktop;

internal sealed class ManagedOllama : IDisposable
{
    private const int Port = 11439;
    internal const string Address = "http://127.0.0.1:11439";
    private const string Model = ModelEndpoint.SuggestedOllamaModel;
    private const string Version = "0.40.21";
    private readonly string root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimeTrace", "Ollama");
    private readonly HttpClient downloadClient = new(new HttpClientHandler { UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    private readonly SemaphoreSlim gate = new(1);
    private Process? server;
    private bool disposed;

    internal bool IsInstalled => FindRuntime() is not null;
    internal bool HasLocalServer => server is { HasExited: false };

    internal async Task InstallAsync(IProgress<string> progress, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (FindRuntime() is null) await DownloadRuntimeAsync(progress, token);
        }
        finally
        {
            gate.Release();
        }
    }

    internal Task EnableLocalOnlyAsync(CancellationToken token) =>
        EnsureRunningAsync(new ModelProfile(ModelProvider.Ollama, Address, Model, ManagedLocally: true), token);

    internal async Task EnsureCompatibleModelAsync(ModelTask task, IProgress<string> progress, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var runtime = RequireRuntime();
            await StartAsync(runtime, token);
            using var connection = new ModelConnectionTest();
            await ResolveModelAsync(connection, runtime.Models, task, progress, token);
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task<ModelProfile> ConfigureAsync(ModelTask task, IProgress<string> progress, CancellationToken token)
    {
        await gate.WaitAsync(token);
        var alreadyRunning = server is { HasExited: false };
        try
        {
            progress.Report("正在检查本机 Ollama…");
            var runtime = FindRuntime() ?? await DownloadRuntimeAsync(progress, token);
            await StartAsync(runtime, token);
            using var connection = new ModelConnectionTest();
            var selected = await ResolveModelAsync(connection, runtime.Models, task, progress, token);

            progress.Report($"正在用示例数据测试 {selected}…");
            var profile = new ModelProfile(ModelProvider.Ollama, Address, selected,
                LocalOnlyConfirmed: true, ManagedLocally: true);
            await connection.RunAsync(profile, task, cancellation: token);
            return profile with { TestPassed = true };
        }
        catch
        {
            if (!alreadyRunning) Stop();
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> ResolveModelAsync(ModelConnectionTest connection, string models, ModelTask task,
        IProgress<string> progress, CancellationToken token)
    {
        var installed = await connection.ListInstalledAsync(Address, token);
        var selected = await connection.FindCompatibleLocalModelAsync(Address, installed, task, preferred: null,
            cancellation: token);
        if (selected is not null) return selected;

        progress.Report($"正在下载 {Model}（约 3.35 GB）…");
        var tag = installed.Contains(Model, StringComparer.OrdinalIgnoreCase) ? "4b-timetrace" : "4b";
        await DownloadModelAsync(models, tag, progress, token);
        return $"gemma3:{tag}";
    }

    internal async Task EnsureRunningAsync(ModelProfile profile, CancellationToken token)
    {
        if (!profile.ManagedLocally || profile.Provider != ModelProvider.Ollama) return;
        if (profile.Endpoint != Address) throw new InvalidOperationException("请重新运行 Ollama 一键配置。");
        await gate.WaitAsync(token);
        try
        {
            if (server is { HasExited: false }) return;
            await StartAsync(RequireRuntime(), token);
        }
        finally
        {
            gate.Release();
        }
    }

    internal ModelConnectionTest CreateActivityConnection(ModelProfile profile)
    {
        if (profile.Provider != ModelProvider.Ollama) return new ModelConnectionTest();
        if (!profile.ManagedLocally || !profile.LocalOnlyConfirmed || profile.Endpoint != Address ||
            server is not { HasExited: false } process)
            throw new ModelTestException(ModelTestIssue.LocalUnverified);

        return new ModelConnectionTest(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectCallback = ConnectVerifiedAsync
        });

        async ValueTask<Stream> ConnectVerifiedAsync(SocketsHttpConnectionContext context, CancellationToken token)
        {
            if (context.DnsEndPoint.Host != "127.0.0.1" || context.DnsEndPoint.Port != Port ||
                !ReferenceEquals(server, process) || process.HasExited)
                throw new ModelTestException(ModelTestIssue.LocalUnverified);

            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, Port, token).ConfigureAwait(false);
                // Verify the accepted socket, before HTTP can deliver any bytes to the peer.
                var clientPort = ((IPEndPoint)socket.LocalEndPoint!).Port;
                if (!OwnsLoopbackConnection(process.Id, Port, clientPort) || !ReferenceEquals(server, process) || process.HasExited)
                    throw new ModelTestException(ModelTestIssue.LocalUnverified);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    internal static bool OwnsLoopbackConnection(int processId, int serverPort, int clientPort)
    {
        const uint insufficientBuffer = 122;
        const int ipv4 = 2;
        const int ownerPidConnections = 4;
        var size = 0;
        if (GetExtendedTcpTable(0, ref size, false, ipv4, ownerPidConnections, 0) != insufficientBuffer)
            return false;
        var buffer = new byte[size];
        if (GetExtendedTcpTable(buffer, ref size, false, ipv4, ownerPidConnections, 0) != 0)
            return false;

        var rows = MemoryMarshal.Cast<byte, TcpConnection>(buffer.AsSpan(sizeof(int), size - sizeof(int)));
        var localPort = (ushort)IPAddress.HostToNetworkOrder((short)serverPort);
        var remotePort = (ushort)IPAddress.HostToNetworkOrder((short)clientPort);
        const uint loopback = 0x0100007f;
        foreach (var row in rows)
        {
            if (row.State == 5 && row.ProcessId == processId &&
                row.LocalAddress == loopback && row.RemoteAddress == loopback &&
                (ushort)row.LocalPort == localPort && (ushort)row.RemotePort == remotePort)
                return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TcpConnection(int State, uint LocalAddress, uint LocalPort,
        uint RemoteAddress, uint RemotePort, int ProcessId);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(nint table, ref int size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);

    private Runtime RequireRuntime() =>
        FindRuntime() ?? throw new InvalidOperationException("找不到本机 Ollama。请先点击「安装 Ollama」。");

    private Runtime? FindRuntime()
    {
        var bundled = Path.Combine(root, $"runtime-{Version}", "ollama.exe");
        if (File.Exists(bundled)) return new Runtime(bundled, UserModels());

        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe");
        if (File.Exists(installed)) return new Runtime(installed, UserModels());

        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path)) continue;
            var executable = Path.Combine(path, "ollama.exe");
            if (File.Exists(executable)) return new Runtime(executable, UserModels());
        }

        // Source builds can reuse the runtime and model downloaded by the project validation.
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "TimeTrace.slnx"))) continue;
            var cache = Path.Combine(directory.FullName, ".dotnet-local", "p06-ollama");
            var executable = Path.Combine(cache, "minimal", "ollama.exe");
            if (File.Exists(executable)) return new Runtime(executable, Path.Combine(cache, "models"));
            break;
        }
        return null;
    }

    private static string UserModels()
    {
        var configured = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
        return !string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured)
            ? configured : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
    }

    private async Task<Runtime> DownloadRuntimeAsync(IProgress<string> progress, CancellationToken token)
    {
        var (arch, checksum) = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => ("amd64", "fa72024c5efea1161a595d09838e045f2a100feb8ab0c01f4d5b3c9d92c64130"),
            Architecture.Arm64 => ("arm64", "6cd6e85c7a18a6d18bd16e0396bb920c8edadbdeda35b8cb021b8c4eb05a5d66"),
            _ => throw new PlatformNotSupportedException("此 Windows 架构没有可自动安装的 Ollama。")
        };
        Directory.CreateDirectory(root);
        var destination = Path.Combine(root, $"runtime-{Version}");
        var staging = Path.Combine(root, $"setup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            var url = $"https://github.com/ollama/ollama/releases/download/v{Version}/ollama-windows-{arch}.zip";
            var mirrors = new[] { "ghfast.top", "ghproxy.net", "gh-proxy.com", "gh.llkk.cc" }
                .Select(host => new Uri($"https://{host}/{url}")).ToArray();
            var archive = Path.Combine(staging, "ollama.zip");
            await new OllamaDownload(downloadClient).FetchAsync(new Uri(url), mirrors, archive, checksum,
                size: null, "Ollama", progress, token);

            progress.Report("正在解压 Ollama…");
            var extracted = Path.Combine(staging, "runtime");
            await Task.Run(() => ZipFile.ExtractToDirectory(archive, extracted), token);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(extracted, "ollama.exe")))
                throw new InvalidDataException("Ollama 安装包缺少可执行文件。");
            Directory.Move(extracted, destination);
            return new Runtime(Path.Combine(destination, "ollama.exe"), UserModels());
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private async Task StartAsync(Runtime runtime, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        if (server is { HasExited: false }) return;
        Stop();
        if (System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(endpoint => endpoint.Port == Port))
            throw new InvalidOperationException($"本机端口 {Port} 已被占用，无法启动 TimeTrace 管理的 Ollama。");

        var info = new ProcessStartInfo(runtime.Executable, "serve")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(runtime.Executable)!
        };
        info.Environment["OLLAMA_HOST"] = $"127.0.0.1:{Port}";
        info.Environment["OLLAMA_NO_CLOUD"] = "1";
        info.Environment["OLLAMA_MODELS"] = runtime.Models;
        info.Environment["OLLAMA_NOPRUNE"] = "true";
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var localOnly = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.ErrorDataReceived += ReadStatus;
        process.OutputDataReceived += ReadStatus;
        process.Exited += (_, _) => { ready.TrySetCanceled(); localOnly.TrySetCanceled(); };
        try
        {
            process.Start();
            server = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await Task.WhenAll(ready.Task.WaitAsync(deadline.Token), localOnly.Task.WaitAsync(deadline.Token));
            deadline.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            Stop();
            throw new InvalidOperationException("Ollama 启动失败，或无法确认本机模式。请检查端口和 Ollama 版本后重试。");
        }
        catch
        {
            Stop();
            throw;
        }

        void ReadStatus(object sender, DataReceivedEventArgs args)
        {
            if (args.Data?.Contains($"Listening on 127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) == true)
                ready.TrySetResult();
            if (args.Data?.Contains("Ollama cloud disabled: true", StringComparison.OrdinalIgnoreCase) == true)
                localOnly.TrySetResult();
        }
    }

    private async Task DownloadModelAsync(string models, string tag, IProgress<string> progress, CancellationToken token)
    {
        // The bundled official manifest fixes the digest and size of every layer, including the vision projector.
        using var resource = typeof(ManagedOllama).Assembly.GetManifestResourceStream("TimeTrace.Gemma3-4b.manifest.json")!;
        using var manifestBytes = new MemoryStream();
        await resource.CopyToAsync(manifestBytes, token);
        var manifest = manifestBytes.ToArray();
        using var document = JsonDocument.Parse(manifest);
        var definition = document.RootElement;
        var blobs = Directory.CreateDirectory(Path.Combine(models, "blobs")).FullName;
        var staging = Directory.CreateDirectory(Path.Combine(models, $"timetrace-download-{Guid.NewGuid():N}")).FullName;
        var downloader = new OllamaDownload(downloadClient);
        var hosts = new[] { "registry.ollama.com", "ollama.com", "ollama.ac.cn", "ollama.com.tw" };
        try
        {
            foreach (var layer in definition.GetProperty("layers").EnumerateArray().Prepend(definition.GetProperty("config")))
            {
                var digest = layer.GetProperty("digest").GetString()!;
                var checksum = digest["sha256:".Length..];
                var size = layer.GetProperty("size").GetInt64();
                var filename = $"sha256-{checksum}";
                var target = Path.Combine(blobs, filename);
                if (File.Exists(target) && new FileInfo(target).Length == size)
                {
                    await using var existing = File.OpenRead(target);
                    if (Convert.ToHexString(await SHA256.HashDataAsync(existing, token))
                        .Equals(checksum, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                var route = $"/v2/library/gemma3/blobs/{digest}";
                var partial = Path.Combine(staging, filename);
                await downloader.FetchAsync(new Uri($"https://registry.ollama.ai{route}"),
                    hosts.Select(host => new Uri($"https://{host}{route}")).ToArray(), partial, checksum,
                    size, Model, progress, token);
                File.Move(partial, target, overwrite: true);
            }

            var manifestDirectory = Directory.CreateDirectory(Path.Combine(models, "manifests",
                "registry.ollama.ai", "library", "gemma3")).FullName;
            var stagedManifest = Path.Combine(staging, "manifest");
            await File.WriteAllBytesAsync(stagedManifest, manifest, token);
            token.ThrowIfCancellationRequested();
            File.Move(stagedManifest, Path.Combine(manifestDirectory, tag), overwrite: true);
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private void Stop()
    {
        if (server is not { } process) return;
        server = null;
        using (process)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            {
                Debug.WriteLine(error.Message);
            }
        }
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
        downloadClient.Dispose();
    }

    private sealed record Runtime(string Executable, string Models);
}
