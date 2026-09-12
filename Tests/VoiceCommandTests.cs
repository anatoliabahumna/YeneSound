using Windows.Media.SpeechRecognition;
using YeneSound.Voice;
using static YeneSound.RegressionTests.Program;

namespace YeneSound.RegressionTests;

internal static class VoiceCommandTests
{
    internal static IEnumerable<(string Name, Action Run)> Cases =>
    [
        ("Releasing the voice key finishes and accepts the spoken command", () => Run(ReleaseFinishesCommand)),
        ("Naturally completed speech needs no stop request", () => Run(NaturalCompletion)),
        ("A released or cancelled voice hold does not open the microphone", () => Run(AlreadyFinished)),
        ("Releasing during voice setup does not start recognition", () => Run(ReleaseDuringCompilation)),
        ("Explicit voice cancellation discards a late successful result", () => Run(CancellationDiscardsResult)),
        ("Voice disposal cancels recognition and rejects future sessions", () => Run(Disposal)),
        ("A recognition completion racing stop preserves the command", () => Run(StopCompletionRace)),
        ("Voice failures release the session and allow a clean retry", () => Run(FailureAndRetry)),
        ("Concurrent voice holds share no microphone session", () => Run(ConcurrentHolds)),
        ("Voice status failures give feedback while silence stays quiet", () => Run(StatusFeedback)),
    ];

    private static void Run(Func<Task> test) => Task.Run(test).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

    private static async Task ReleaseFinishesCommand()
    {
        var session = new FakeSession();
        session.OnStop = _ => { session.Complete(" speakers "); return Task.CompletedTask; };
        using var service = new VoiceCommandService(() => session);
        using var released = new CancellationTokenSource();
        var listening = service.ListenForCommandAsync(released.Token);
        await session.Started.Task;
        released.Cancel();
        Check(await listening == VoiceCommandKind.Speaker, "Key release discarded a valid final result.");
        Check(session.StopCount == 1 && session.Disposed, "Release did not finish and dispose the session.");
        Check(service.LastError is null, "A normal release reported an error.");
    }

    private static async Task NaturalCompletion()
    {
        var session = new FakeSession();
        using var service = new VoiceCommandService(() => session);
        var listening = service.ListenForCommandAsync(CancellationToken.None);
        await session.Started.Task;
        session.Complete("Headphones");
        Check(await listening == VoiceCommandKind.Headphones, "Natural completion lost its command.");
        Check(session.StopCount == 0 && session.Disposed, "Completed recognition was stopped again or leaked.");
    }

    private static async Task AlreadyFinished()
    {
        var created = 0;
        using var service = new VoiceCommandService(() => { created++; return new FakeSession(); });
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Check(await service.ListenForCommandAsync(cancelled.Token) is null, "An already released hold was accepted.");
        Check(await service.ListenForCommandAsync(CancellationToken.None, cancelled.Token) is null, "An already cancelled session was accepted.");
        Check(created == 0 && service.LastError is null, "An inactive hold opened the microphone or reported an error.");
    }

    private static async Task ReleaseDuringCompilation()
    {
        var compilation = new TaskCompletionSource<SpeechRecognitionResultStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new FakeSession { OnCompile = ct => compilation.Task.WaitAsync(ct) };
        using var service = new VoiceCommandService(() => session);
        using var released = new CancellationTokenSource();
        var listening = service.ListenForCommandAsync(released.Token);
        released.Cancel();
        compilation.SetResult(SpeechRecognitionResultStatus.Success);
        Check(await listening is null, "Release during setup produced a command.");
        Check(!session.Started.Task.IsCompleted && session.StopCount == 0 && session.Disposed,
            "A released hold started recognition after setup.");
    }

    private static async Task CancellationDiscardsResult()
    {
        var session = new FakeSession { IgnoreRecognitionCancellation = true };
        using var service = new VoiceCommandService(() => session);
        using var cancelled = new CancellationTokenSource();
        var listening = service.ListenForCommandAsync(CancellationToken.None, cancelled.Token);
        await session.Started.Task;
        cancelled.Cancel();
        session.Complete("speaker");
        Check(await listening is null, "A command completed after cancellation was accepted.");
        Check(session.StopCount == 0 && session.Disposed && service.LastError is null,
            "Cancellation was treated as a normal release or error.");
    }

    private static async Task Disposal()
    {
        foreach (var duringCompilation in new[] { false, true })
        {
            var compilation = new TaskCompletionSource<SpeechRecognitionResultStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            var session = new FakeSession();
            if (duringCompilation) session.OnCompile = ct => compilation.Task.WaitAsync(ct);
            var created = 0;
            using var service = new VoiceCommandService(() => { created++; return session; });
            var listening = service.ListenForCommandAsync(CancellationToken.None);
            if (!duringCompilation) await session.Started.Task;
            service.Dispose();
            Check(await listening is null && session.Disposed, "Disposal failed to cancel and clean up the session.");
            Check(await service.ListenForCommandAsync(CancellationToken.None) is null && created == 1,
                "The disposed service opened another session.");
            Check(service.LastError is null, "Disposal reported a speech failure.");
        }
    }

    private static async Task StopCompletionRace()
    {
        var session = new FakeSession { IgnoreRecognitionCancellation = true };
        session.OnStop = _ => { session.Complete("headphone"); throw new InvalidOperationException("Already idle"); };
        using var service = new VoiceCommandService(() => session);
        using var released = new CancellationTokenSource();
        var listening = service.ListenForCommandAsync(released.Token);
        await session.Started.Task;
        released.Cancel();
        Check(await listening == VoiceCommandKind.Headphones && service.LastError is null,
            "A harmless completion/stop race lost the final result.");
    }

    private static async Task FailureAndRetry()
    {
        foreach (var compileFailure in new[] { false, true })
        {
            var failed = new FakeSession { OnStop = _ => throw new InvalidOperationException("Stop failed") };
            if (compileFailure) failed.OnCompile = _ => throw new InvalidOperationException("Compile failed");
            var recovered = new FakeSession();
            var sessions = new Queue<FakeSession>([failed, recovered]);
            using var service = new VoiceCommandService(() => sessions.Dequeue());
            using var released = new CancellationTokenSource();
            var listening = service.ListenForCommandAsync(released.Token);
            if (!compileFailure) { await failed.Started.Task; released.Cancel(); }
            Check(await listening is null && failed.Disposed && !string.IsNullOrWhiteSpace(service.LastError),
                "The failed session was not cleaned up with useful feedback.");
            var retry = service.ListenForCommandAsync(CancellationToken.None);
            await recovered.Started.Task;
            recovered.Complete("speaker");
            Check(await retry == VoiceCommandKind.Speaker && service.LastError is null,
                "A failed session prevented the next hold or retained its error.");
        }
    }

    private static async Task ConcurrentHolds()
    {
        var session = new FakeSession();
        var created = 0;
        using var service = new VoiceCommandService(() => { created++; return session; });
        var first = service.ListenForCommandAsync(CancellationToken.None);
        await session.Started.Task;
        Check(await service.ListenForCommandAsync(CancellationToken.None) is null && created == 1,
            "Overlapping holds opened a second microphone session.");
        session.Complete("speaker");
        Check(await first == VoiceCommandKind.Speaker, "A rejected second hold disrupted the active session.");
    }

    private static async Task StatusFeedback()
    {
        foreach (var status in new[] { SpeechRecognitionResultStatus.MicrophoneUnavailable,
                     SpeechRecognitionResultStatus.UserCanceled, SpeechRecognitionResultStatus.TimeoutExceeded })
        {
            var session = new FakeSession();
            using var service = new VoiceCommandService(() => session);
            var listening = service.ListenForCommandAsync(CancellationToken.None);
            session.Result.SetResult(new VoiceRecognitionResult(status, "speaker"));
            Check(await listening is null, "A failed recognition result triggered a command.");
            Check((service.LastError is not null) == (status == SpeechRecognitionResultStatus.MicrophoneUnavailable),
                "Unavailable microphone and normal silence received the wrong feedback.");
        }
    }

    private sealed class FakeSession : IVoiceRecognitionSession
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<VoiceRecognitionResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<CancellationToken, Task<SpeechRecognitionResultStatus>> OnCompile { get; set; } =
            _ => Task.FromResult(SpeechRecognitionResultStatus.Success);
        public Func<CancellationToken, Task> OnStop { get; set; } = _ => Task.CompletedTask;
        public bool IgnoreRecognitionCancellation { get; init; }
        public int StopCount { get; private set; }
        public bool Disposed { get; private set; }

        public Task<SpeechRecognitionResultStatus> CompileAsync(CancellationToken cancellationToken) => OnCompile(cancellationToken);
        public Task<VoiceRecognitionResult> RecognizeAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return IgnoreRecognitionCancellation ? Result.Task : Result.Task.WaitAsync(cancellationToken);
        }
        public Task StopAsync(CancellationToken cancellationToken) { StopCount++; return OnStop(cancellationToken); }
        public void Complete(string text) => Result.TrySetResult(new VoiceRecognitionResult(SpeechRecognitionResultStatus.Success, text));
        public void Dispose() => Disposed = true;
    }
}
