#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client
{
    public enum RecoveryPhase { Idle, Connecting, AwaitingHello, Restoring, Connected, Backoff, RetryRequired, TrustRequired, SourceUnavailable, ShutdownBlocked, Stopped }
    public sealed class SourceResumeException : IOException { public SourceResumeException(string message) : base(message) { } }
    public sealed class RecoveryOptions
    {
        public TimeSpan HelloTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan RestoreTimeout { get; set; } = TimeSpan.FromSeconds(45);
        public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(2);
        public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(.5);
        public TimeSpan MaximumBackoff { get; set; } = TimeSpan.FromSeconds(8);
        public int MaximumAttempts { get; set; } = 5;
        internal void Validate()
        {
            if (HelloTimeout <= TimeSpan.Zero || HelloTimeout > TimeSpan.FromMinutes(1) || RestoreTimeout <= TimeSpan.Zero || RestoreTimeout > TimeSpan.FromMinutes(2) || ShutdownTimeout <= TimeSpan.Zero || ShutdownTimeout > TimeSpan.FromSeconds(10) || InitialBackoff < TimeSpan.Zero || MaximumBackoff < InitialBackoff || MaximumBackoff > TimeSpan.FromSeconds(30) || MaximumAttempts < 1 || MaximumAttempts > 10)
                throw new ArgumentOutOfRangeException(nameof(RecoveryOptions));
        }
    }
    /// <summary>One attempt's generation and phase facts. The owner must check IsCurrent after asynchronous work.</summary>
    public sealed class RecoveryAttempt
    {
        readonly TransportRecovery owner;
        internal readonly TaskCompletionSource<bool> Hello = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> Restored = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public long Generation { get; }
        public CancellationToken Cancellation { get; }
        public bool IsCurrent => owner.IsCurrent(this) && !Cancellation.IsCancellationRequested;
        public bool RequiresRestore { get; private set; }
        internal RecoveryAttempt(TransportRecovery owner, long generation, CancellationToken cancellation) { this.owner = owner; Generation = generation; Cancellation = cancellation; }
        public void RequireSourceRestore() { if (Hello.Task.IsCompleted) throw new InvalidOperationException("Restore must be declared before hello"); RequiresRestore = true; }
        public void TransportConnected() { if (IsCurrent) owner.SetPhase(RecoveryPhase.AwaitingHello, "Waiting for the verified host hello"); }
        public void HelloReceived() { if (!IsCurrent) return; Hello.TrySetResult(true); owner.SetPhase(RequiresRestore ? RecoveryPhase.Restoring : RecoveryPhase.Connected, RequiresRestore ? "Restoring the original recording" : "Connected"); }
        public void PresentationRestored() { if (!IsCurrent || !Hello.Task.IsCompleted) return; Restored.TrySetResult(true); owner.PresentationRestored(this); }
    }
    /// <summary>Owner-context recovery policy. One bounded attempt and one delay; no credentials, scene or command replay.</summary>
    public sealed class TransportRecovery : IDisposable
    {
        readonly RecoveryOptions options;
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        CancellationTokenSource? attemptLifetime;
        TaskCompletionSource<bool> wake = Signal();
        RecoveryAttempt? current;
        long generation;
        bool running, disposed, retryRequested, shuttingDown;
        int failures;
        public RecoveryPhase Phase { get; private set; } = RecoveryPhase.Idle;
        public string Status { get; private set; } = "Disconnected";
        public Exception? LastFailure { get; private set; }
        public int Attempts { get; private set; }
        public int HelloTimeouts { get; private set; }
        public TimeSpan RetryDelay { get; private set; }
        public bool CanRetry => Phase != RecoveryPhase.TrustRequired && Phase != RecoveryPhase.SourceUnavailable && Phase != RecoveryPhase.ShutdownBlocked && !disposed && !shuttingDown;
        public event Action? Changed;
        public TransportRecovery(RecoveryOptions? options = null) { this.options = options ?? new RecoveryOptions(); this.options.Validate(); }
        static TaskCompletionSource<bool> Signal() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool IsCurrent(RecoveryAttempt attempt) => ReferenceEquals(current, attempt) && attempt.Generation == Interlocked.Read(ref generation) && !lifetime.IsCancellationRequested && !shuttingDown;
        internal void SetPhase(RecoveryPhase phase, string status) { Phase = phase; Status = status.Length > 512 ? status.Substring(0,512) : status; Changed?.Invoke(); }
        internal void PresentationRestored(RecoveryAttempt attempt) { if (!IsCurrent(attempt)||Phase==RecoveryPhase.Connected&&LastFailure==null&&failures==0) return; failures = 0; LastFailure = null; RetryDelay = TimeSpan.Zero; SetPhase(RecoveryPhase.Connected,"Connection and original source presentation restored"); }
        public bool Retry()
        {
            if (!CanRetry || !running || lifetime.IsCancellationRequested) return false;
            retryRequested = true; Interlocked.Increment(ref generation); attemptLifetime?.Cancel(); wake.TrySetResult(true); return true;
        }
        /// <summary>Invalidate effects and further retries while the owner sends a bounded priority Stop before closing.</summary>
        public void BeginShutdown()
        {
            if(disposed||shuttingDown)return;
            shuttingDown=true;Interlocked.Increment(ref generation);wake.TrySetResult(true);
        }
        public void Cancel()
        {
            if (disposed || lifetime.IsCancellationRequested) return;
            Interlocked.Increment(ref generation); lifetime.Cancel(); attemptLifetime?.Cancel(); wake.TrySetResult(true);
        }
        public async Task RunAsync(Func<RecoveryAttempt,Task> operation, CancellationToken cancellation = default)
        {
            if (running || disposed) throw new InvalidOperationException("Recovery owner is already running or disposed");
            running = true;
            using var external = cancellation.Register(Cancel);
            try {
                while (!lifetime.IsCancellationRequested&&!shuttingDown) {
                    retryRequested = false; wake = Signal();
                    using var active = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); attemptLifetime = active;
                    var attempt = new RecoveryAttempt(this,Interlocked.Increment(ref generation),active.Token); current = attempt; Attempts++;
                    SetPhase(RecoveryPhase.Connecting,"Connecting to the previously verified host");
                    Exception? failure = null;
                    Task? work = null;
                    try {
                        work = operation(attempt);
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                        var helloTimeout = Task.Delay(options.HelloTimeout,deadline.Token);
                        var first = await Task.WhenAny(work,attempt.Hello.Task,helloTimeout);
                        if (first == helloTimeout && !attempt.Hello.Task.IsCompleted) { HelloTimeouts++; throw new TimeoutException("The host did not send hello before the connection deadline"); }
                        deadline.Cancel();
                        if (attempt.Hello.Task.IsCompleted && attempt.RequiresRestore && !work.IsCompleted) {
                            using var restoreDeadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                            var restoreTimeout = Task.Delay(options.RestoreTimeout,restoreDeadline.Token);
                            var ready = await Task.WhenAny(work,attempt.Restored.Task,restoreTimeout);
                            if (ready == restoreTimeout && !attempt.Restored.Task.IsCompleted) throw new SourceResumeException("The original recording did not finish restoring; choose a recording explicitly");
                            restoreDeadline.Cancel();
                        }
                        await work;
                        if (!active.IsCancellationRequested) throw new IOException("The host connection closed");
                    } catch (Exception error) { failure = error; }
                    finally { active.Cancel(); }
                    // Never overlap a replacement with a transport that ignored cancellation.
                    if (work != null && !work.IsCompleted) {
                        using var shutdown = new CancellationTokenSource();
                        var stopped = await Task.WhenAny(work,Task.Delay(options.ShutdownTimeout,shutdown.Token)); shutdown.Cancel();
                        if (stopped != work) { SetPhase(RecoveryPhase.ShutdownBlocked,"Transport shutdown did not complete; close this connection before retrying"); return; }
                    }
                    if (work != null && work.IsFaulted) _ = work.Exception;
                    current = null; attemptLifetime = null;
                    if (lifetime.IsCancellationRequested||shuttingDown) break;
                    if (retryRequested) { failures = 0; continue; }
                    LastFailure = failure;
                    if (failure is SourceResumeException) { SetPhase(RecoveryPhase.SourceUnavailable,failure.Message); return; }
                    if (!Recoverable(failure)) { SetPhase(RecoveryPhase.TrustRequired,"Connection rejected or invalid data received. Use the current host pairing code."); return; }
                    failures++;
                    if (failures >= options.MaximumAttempts) {
                        SetPhase(RecoveryPhase.RetryRequired,"Automatic retries stopped. Retry this verified host or cancel.");
                        await WaitForRetry();
                        if (lifetime.IsCancellationRequested||shuttingDown) break;
                        failures = 0; continue;
                    }
                    RetryDelay = TimeSpan.FromMilliseconds(Math.Min(options.MaximumBackoff.TotalMilliseconds,options.InitialBackoff.TotalMilliseconds*Math.Pow(2,failures-1)));
                    SetPhase(RecoveryPhase.Backoff,"Connection lost. Retrying the verified host in "+RetryDelay.TotalSeconds.ToString("0.##",System.Globalization.CultureInfo.InvariantCulture)+" s");
                    using var pause = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    var wait = Task.Delay(RetryDelay,pause.Token); await Task.WhenAny(wait,wake.Task); pause.Cancel();
                    if (retryRequested) failures = 0;
                }
            } finally {
                Interlocked.Increment(ref generation); current = null; attemptLifetime = null; running = false;
                if (lifetime.IsCancellationRequested||shuttingDown) SetPhase(RecoveryPhase.Stopped,"Connection stopped. No automatic retries are pending.");
                if (disposed) lifetime.Dispose();
            }
        }
        async Task WaitForRetry()
        {
            var canceled = Signal(); using (lifetime.Token.Register(()=>canceled.TrySetResult(true))) await Task.WhenAny(wake.Task,canceled.Task);
        }
        public static bool Recoverable(Exception? error)
        {
            if (error == null) return true;
            for (var part=error;part!=null;part=part.InnerException) if (part is InvalidDataException || part is AuthenticationException || part is ArgumentException) return false;
            if (error is WebSocketException socket && (socket.WebSocketErrorCode==WebSocketError.InvalidMessageType || socket.WebSocketErrorCode==WebSocketError.NotAWebSocket || socket.WebSocketErrorCode==WebSocketError.UnsupportedProtocol || socket.WebSocketErrorCode==WebSocketError.UnsupportedVersion || socket.WebSocketErrorCode==WebSocketError.HeaderError)) return false;
            return error is IOException || error is SocketException || error is HttpRequestException || error is WebSocketException || error is TimeoutException || error is OperationCanceledException;
        }
        public void Dispose() { if (disposed) return; Cancel(); disposed=true; if (!running) lifetime.Dispose(); }
    }
}
