using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace TimeTrace.Windows;

public sealed class SingleInstance : IDisposable
{
    private const byte ActivateCommand = 1;
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource stopping = new();
    private Task? listener;
    private bool disposed;

    public SingleInstance(string applicationName)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        pipeName = $"{applicationName}.{identity.User!.Value}.{process.SessionId}";
        mutex = new Mutex(false, $@"Local\{pipeName}");

        try
        {
            IsPrimary = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            IsPrimary = true;
        }
    }

    public bool IsPrimary { get; }

    public void Listen(Action activate)
    {
        if (!IsPrimary || listener is not null)
        {
            throw new InvalidOperationException("Only the primary instance can listen once.");
        }

        listener = ListenAsync(activate, stopping.Token);
    }

    public bool TryActivatePrimary()
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(3000);
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId))
            {
                AllowSetForegroundWindow(processId);
            }

            pipe.WriteByte(ActivateCommand);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task ListenAsync(Action activate, CancellationToken cancellation)
    {
        using var pipe = new NamedPipeServerStream(
            pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var command = new byte[1];

        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                try
                {
                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    requestTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    if (await pipe.ReadAsync(command, requestTimeout.Token).ConfigureAwait(false) == 1
                        && command[0] == ActivateCommand)
                    {
                        activate();
                    }
                }
                finally
                {
                    pipe.Disconnect();
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // Allow another launcher to connect if a client did not send a request.
            }
            catch (IOException)
            {
                // A launcher can disconnect before sending its command.
            }
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        stopping.Cancel();
        try
        {
            listener?.GetAwaiter().GetResult();
        }
        finally
        {
            stopping.Dispose();
            if (IsPrimary)
            {
                mutex.ReleaseMutex();
            }

            mutex.Dispose();
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
