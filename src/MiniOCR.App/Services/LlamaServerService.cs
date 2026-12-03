using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MiniOCR.App.Services;

/// <summary>
/// Manages the local llama-server.exe process (bound to a Windows Job Object so it never orphans VRAM)
/// and executes zero-LOH streaming multimodal OCR requests against it.
/// </summary>
public sealed class LlamaServerService : IDisposable
{
    private const int MaxStderrTailLines = 40;

    private readonly HttpClient _http;
    private readonly IntPtr _jobHandle;
    private Process? _serverProcess;
    private int _port;
    private bool _disposed;

    public bool IsRunning => _serverProcess is { HasExited: false };

    public event Action<string>? LogReceived;

    public LlamaServerService()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(15)
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _jobHandle = CreateKillOnCloseJobObject();
    }

    /// <summary>
    /// Starts llama-server.exe if not already running and waits until the /health endpoint responds 200 OK.
    /// Cleans up the child process automatically if cancelled or timed out.
    /// </summary>
    public async Task StartAsync(
        string serverExePath,
        string modelPath,
        string mmprojPath,
        LocalizationService? loc = null,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsRunning)
        {
            return;
        }

        // Dispose any previous exited process handle before spawning a new one.
        StopAndDisposeProcess();

        _port = FindAvailablePort();
        var args = $"--model \"{modelPath}\" --mmproj \"{mmprojPath}\" --host 127.0.0.1 --port {_port} --ctx-size 16384 --n-gpu-layers 999";

        var psi = new ProcessStartInfo
        {
            FileName = serverExePath,
            Arguments = args,
            WorkingDirectory = Path.GetDirectoryName(serverExePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        status?.Report(loc is not null
            ? loc.Format("StartingLlamaServerFormat", _port)
            : $"Starting llama-server on port {_port}...");
        LogReceived?.Invoke($"Starting llama-server on 127.0.0.1:{_port}");

        var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start llama-server.exe process.");
        _serverProcess = proc;

        if (_jobHandle != IntPtr.Zero)
        {
            try
            {
                AssignProcessToJobObject(_jobHandle, proc.Handle);
            }
            catch
            {
                // Non-fatal if environment already restricts nested job assignment on older OS configs.
            }
        }

        var stderrLines = new Queue<string>(MaxStderrTailLines);
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data))
            {
                return;
            }

            LogReceived?.Invoke(e.Data);
            lock (stderrLines)
            {
                if (stderrLines.Count >= MaxStderrTailLines)
                {
                    stderrLines.Dequeue();
                }
                stderrLines.Enqueue(e.Data);
            }
        };
        proc.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                LogReceived?.Invoke(e.Data);
            }
        };
        proc.BeginErrorReadLine();
        proc.BeginOutputReadLine();

        var healthUrl = $"http://127.0.0.1:{_port}/health";
        var deadline = DateTime.UtcNow.AddSeconds(120);

        try
        {
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (proc.HasExited)
                {
                    string log;
                    lock (stderrLines)
                    {
                        log = string.Join(Environment.NewLine, stderrLines);
                    }
                    throw new InvalidOperationException($"llama-server exited prematurely (code {proc.ExitCode}).{Environment.NewLine}{log}");
                }

                try
                {
                    using var healthCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    healthCts.CancelAfter(TimeSpan.FromSeconds(3));
                    using var resp = await _http.GetAsync(healthUrl, healthCts.Token);
                    if (resp.StatusCode == HttpStatusCode.OK)
                    {
                        status?.Report(loc is not null ? loc.Get("OcrEngineReady") : "OCR engine ready.");
                        LogReceived?.Invoke("llama-server health check passed (ready).");
                        return;
                    }
                }
                catch (HttpRequestException)
                {
                    // Server is still binding/loading the model.
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Individual health check timed out while loading weights; continue polling.
                }

                await Task.Delay(150, cancellationToken);
            }

            throw new TimeoutException("Timed out waiting for llama-server to become ready.");
        }
        catch
        {
            // Ensure partially started server is terminated and does not hold GPU VRAM.
            StopAndDisposeProcess();
            throw;
        }
    }

    /// <summary>
    /// Streams recognized text tokens from MiniCPM-OCR 1.0 via /v1/chat/completions (SSE)
    /// without allocating large intermediate Base64 strings on the Large Object Heap.
    /// </summary>
    public async Task RecognizeImageStreamingAsync(
        ReadOnlyMemory<byte> imageBytes,
        string mimeType,
        Action<string> onTokenDelta,
        string prompt = "Extract all text from this document image accurately. Preserve reading order and formatting in Markdown.",
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!IsRunning)
        {
            throw new InvalidOperationException("llama-server is not running.");
        }

        var endpoint = $"http://127.0.0.1:{_port}/v1/chat/completions";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StreamingVisionJsonContent(imageBytes, mimeType, prompt)
        };

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"OCR request failed ({(int)response.StatusCode}): {errBody}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            if (IsSseDone(line))
            {
                break;
            }

            try
            {
                using var doc = JsonDocument.Parse(line.AsMemory("data:".Length));
                if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                {
                    continue;
                }

                var firstChoice = choices[0];
                if (firstChoice.TryGetProperty("delta", out var delta)
                    && delta.TryGetProperty("content", out var contentProp)
                    && contentProp.ValueKind == JsonValueKind.String)
                {
                    var piece = contentProp.GetString();
                    if (!string.IsNullOrEmpty(piece))
                    {
                        onTokenDelta(piece);
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed partial SSE chunks if any.
            }
        }
    }

    private static bool IsSseDone(string line) =>
        line.AsSpan("data:".Length).Trim().SequenceEqual("[DONE]");

    private void StopAndDisposeProcess()
    {
        var proc = Interlocked.Exchange(ref _serverProcess, null);
        if (proc is null)
        {
            return;
        }

        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
        }
        catch
        {
            // Ignore cleanup errors during shutdown.
        }
        finally
        {
            proc.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        StopAndDisposeProcess();
        _http.Dispose();

        if (_jobHandle != IntPtr.Zero)
        {
            CloseHandle(_jobHandle);
        }
    }

    private static int FindAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>
    /// Streams the OpenAI-compatible vision chat completion JSON body directly to the HTTP request stream
    /// in small pooled chunks so large image Base64 payloads never hit the Large Object Heap.
    /// </summary>
    private sealed class StreamingVisionJsonContent : HttpContent
    {
        private static readonly byte[] PrefixTemplatePrefix =
            "{\"model\":\"MiniCPM-OCR-1.0\",\"temperature\":0.0,\"max_tokens\":4096,\"stream\":true,\"messages\":[{\"role\":\"user\",\"content\":[{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:"u8.ToArray();
        private static readonly byte[] Base64Marker = ";base64,"u8.ToArray();
        private static readonly byte[] MiddleTemplate = "\"}},{\"type\":\"text\",\"text\":"u8.ToArray();
        private static readonly byte[] SuffixTemplate = "}]}]}"u8.ToArray();

        private readonly ReadOnlyMemory<byte> _imageBytes;
        private readonly string _mimeType;
        private readonly string _prompt;

        public StreamingVisionJsonContent(ReadOnlyMemory<byte> imageBytes, string mimeType, string prompt)
        {
            _imageBytes = imageBytes;
            _mimeType = mimeType;
            _prompt = prompt;
            Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await SerializeToStreamCoreAsync(stream, CancellationToken.None);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            return SerializeToStreamCoreAsync(stream, cancellationToken);
        }

        private async Task SerializeToStreamCoreAsync(Stream stream, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(PrefixTemplatePrefix, cancellationToken);

            var mimeBytes = Encoding.UTF8.GetBytes(_mimeType);
            await stream.WriteAsync(mimeBytes, cancellationToken);
            await stream.WriteAsync(Base64Marker, cancellationToken);

            // Encode image bytes to UTF-8 Base64 in 48 KB raw chunks (-> 64 KB Base64 chunks, below LOH threshold).
            const int rawChunkSize = 48 * 1024;
            var encodedBuffer = ArrayPool<byte>.Shared.Rent(Base64.GetMaxEncodedToUtf8Length(rawChunkSize));
            try
            {
                int offset = 0;
                int remaining = _imageBytes.Length;
                while (remaining > 0)
                {
                    int take = Math.Min(rawChunkSize, remaining);
                    bool isFinal = take == remaining;
                    Base64.EncodeToUtf8(
                        _imageBytes.Span.Slice(offset, take),
                        encodedBuffer,
                        out _,
                        out int bytesWritten,
                        isFinalBlock: isFinal);

                    await stream.WriteAsync(encodedBuffer.AsMemory(0, bytesWritten), cancellationToken);
                    offset += take;
                    remaining -= take;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encodedBuffer);
            }

            await stream.WriteAsync(MiddleTemplate, cancellationToken);

            var promptJsonBytes = JsonSerializer.SerializeToUtf8Bytes(_prompt);
            await stream.WriteAsync(promptJsonBytes, cancellationToken);
            await stream.WriteAsync(SuffixTemplate, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static IntPtr CreateKillOnCloseJobObject()
    {
        if (!OperatingSystem.IsWindows())
        {
            return IntPtr.Zero;
        }

        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            }
        };

        int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, (uint)size))
        {
            CloseHandle(job);
            return IntPtr.Zero;
        }

        return job;
    }

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const int JobObjectExtendedLimitInformation = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int infoType,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
