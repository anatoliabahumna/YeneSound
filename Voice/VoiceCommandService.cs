using Windows.Media.SpeechRecognition;

namespace YeneSound.Voice;

public enum VoiceCommandKind
{
    Speaker,
    Headphones,
}

public sealed class VoiceCommandService : IDisposable
{
    private static readonly string[] Commands = ["speaker", "speakers", "headphone", "headphones"];

    private readonly object _gate = new();
    private bool _listening;
    private bool _disposed;

    public string? LastError { get; private set; }

    public async Task<VoiceCommandKind?> ListenForCommandAsync(CancellationToken holdToken)
    {
        ThrowIfDisposed();
        if (!TryBeginListening()) return null;

        SpeechRecognizer? recognizer = null;
        try
        {
            LastError = null;
            recognizer = new SpeechRecognizer();
            recognizer.Constraints.Add(new SpeechRecognitionListConstraint(Commands, "YeneSoundVoiceCommands"));
            recognizer.Timeouts.InitialSilenceTimeout = TimeSpan.FromSeconds(4);
            recognizer.Timeouts.EndSilenceTimeout = TimeSpan.FromMilliseconds(350);

            using var releaseRegistration = holdToken.Register(static state =>
            {
                var r = (SpeechRecognizer)state!;
                try { _ = r.StopRecognitionAsync(); }
                catch { /* recognition may already be stopped */ }
            }, recognizer);

            var compilation = await recognizer.CompileConstraintsAsync();
            if (holdToken.IsCancellationRequested) return null;

            if (compilation.Status != SpeechRecognitionResultStatus.Success)
            {
                LastError = $"Speech grammar failed to compile ({compilation.Status}).";
                return null;
            }

            var result = await recognizer.RecognizeAsync();
            if (holdToken.IsCancellationRequested) return null;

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
        catch (Exception ex)
        {
            LastError = FriendlyException(ex);
            return null;
        }
        finally
        {
            try { (recognizer as IDisposable)?.Dispose(); }
            catch { /* ignore cleanup errors */ }
            EndListening();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }

    private bool TryBeginListening()
    {
        lock (_gate)
        {
            if (_disposed || _listening) return false;
            _listening = true;
            return true;
        }
    }

    private void EndListening()
    {
        lock (_gate)
        {
            _listening = false;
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

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
