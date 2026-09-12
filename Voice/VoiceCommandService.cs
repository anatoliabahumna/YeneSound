using Windows.Media.SpeechRecognition;

namespace YeneSound.Voice;

public enum VoiceCommandKind
{
    Speaker,
    Headphones,
}

public sealed class VoiceCommandService : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<IVoiceRecognitionSession> _createSession;
    private bool _listening;
    private bool _disposed;
    private CancellationTokenSource? _activeCancellation;

    public string? LastError { get; private set; }

    public VoiceCommandService() : this(() => new WindowsVoiceRecognitionSession()) { }

    internal VoiceCommandService(Func<IVoiceRecognitionSession> createSession) => _createSession = createSession;

    public async Task<VoiceCommandKind?> ListenForCommandAsync(CancellationToken releaseToken, CancellationToken cancellationToken = default)
    {
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!TryBeginListening(sessionCancellation)) return null;
        var cancelToken = sessionCancellation.Token;

        IVoiceRecognitionSession? recognizer = null;
        Task<VoiceRecognitionResult>? recognitionTask = null;
        try
        {
            LastError = null;
            if (releaseToken.IsCancellationRequested || cancelToken.IsCancellationRequested) return null;
            recognizer = _createSession();
            var compilation = await recognizer.CompileAsync(cancelToken).ConfigureAwait(false);
            if (releaseToken.IsCancellationRequested || cancelToken.IsCancellationRequested) return null;

            if (compilation != SpeechRecognitionResultStatus.Success)
            {
                LastError = $"Speech grammar failed to compile ({compilation}).";
                return null;
            }

            recognitionTask = recognizer.RecognizeAsync(cancelToken);
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var releaseRegistration = releaseToken.Register(() => released.TrySetResult());
            await Task.WhenAny(recognitionTask, released.Task).ConfigureAwait(false);
            if (!recognitionTask.IsCompleted && !cancelToken.IsCancellationRequested)
            {
                try { await recognizer.StopAsync(cancelToken).ConfigureAwait(false); }
                catch (Exception) when (recognitionTask.IsCompleted)
                {
                    // Recognition can finish between checking the task and requesting stop.
                }
            }

            var result = await recognitionTask.ConfigureAwait(false);
            // A normal release finishes recognition; only cancellation discards a valid result.
            if (cancelToken.IsCancellationRequested) return null;

            if (result.Status is SpeechRecognitionResultStatus.UserCanceled
                or SpeechRecognitionResultStatus.TimeoutExceeded)
            {
                return null;
            }

            if (result.Status != SpeechRecognitionResultStatus.Success)
            {
                LastError = FriendlyStatus(result.Status);
                return null;
            }

            return ParseCommand(result.Text);
        }
        catch (OperationCanceledException) when (cancelToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            if (!cancelToken.IsCancellationRequested) LastError = FriendlyException(ex);
            return null;
        }
        finally
        {
            if (recognitionTask is { IsCompleted: false })
            {
                sessionCancellation.Cancel();
                _ = recognitionTask.ContinueWith(task => _ = task.Exception,
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            try { recognizer?.Dispose(); }
            catch { /* ignore cleanup errors */ }
            EndListening();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            _disposed = true;
            active = _activeCancellation;
        }
        try { active?.Cancel(); }
        catch (ObjectDisposedException) { /* The session completed while disposing. */ }
    }

    private bool TryBeginListening(CancellationTokenSource cancellation)
    {
        lock (_gate)
        {
            if (_disposed || _listening) return false;
            _listening = true;
            _activeCancellation = cancellation;
            return true;
        }
    }

    private void EndListening()
    {
        lock (_gate)
        {
            _listening = false;
            _activeCancellation = null;
        }
    }

    private static VoiceCommandKind? ParseCommand(string text)
    {
        var normalized = text.Trim().ToLowerInvariant();
        return normalized switch
        {
            "speaker" or "speakers" => VoiceCommandKind.Speaker,
            "headphone" or "headphones" => VoiceCommandKind.Headphones,
            _ => null,
        };
    }

    private static string FriendlyStatus(SpeechRecognitionResultStatus status) => status switch
    {
        SpeechRecognitionResultStatus.MicrophoneUnavailable =>
            "Microphone is unavailable. Check Windows microphone privacy settings.",
        SpeechRecognitionResultStatus.AudioQualityFailure =>
            "Speech recognition could not hear clearly enough.",
        SpeechRecognitionResultStatus.GrammarCompilationFailure =>
            "Speech grammar failed to compile.",
        SpeechRecognitionResultStatus.GrammarLanguageMismatch =>
            "Windows speech language does not support this command grammar.",
        SpeechRecognitionResultStatus.NetworkFailure =>
            "Windows speech recognition reported a network failure.",
        _ => $"Speech recognition failed ({status}).",
    };

    private static string FriendlyException(Exception ex) =>
        "Voice control could not start. Check microphone privacy and Windows speech settings. " + ex.Message;

}
