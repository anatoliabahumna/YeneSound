using Windows.Media.SpeechRecognition;

namespace YeneSound.Voice;

internal sealed record VoiceRecognitionResult(SpeechRecognitionResultStatus Status, string Text);

internal interface IVoiceRecognitionSession : IDisposable
{
    Task<SpeechRecognitionResultStatus> CompileAsync(CancellationToken cancellationToken);
    Task<VoiceRecognitionResult> RecognizeAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}

internal sealed class WindowsVoiceRecognitionSession : IVoiceRecognitionSession
{
    private readonly SpeechRecognizer _recognizer = new();

    public WindowsVoiceRecognitionSession()
    {
        _recognizer.Constraints.Add(new SpeechRecognitionListConstraint(
            new[] { "speaker", "speakers", "headphone", "headphones" }, "YeneSoundVoiceCommands"));
        _recognizer.Timeouts.InitialSilenceTimeout = TimeSpan.FromSeconds(4);
        _recognizer.Timeouts.EndSilenceTimeout = TimeSpan.FromMilliseconds(350);
    }

    public async Task<SpeechRecognitionResultStatus> CompileAsync(CancellationToken cancellationToken) =>
        (await _recognizer.CompileConstraintsAsync().AsTask(cancellationToken).ConfigureAwait(false)).Status;

    public async Task<VoiceRecognitionResult> RecognizeAsync(CancellationToken cancellationToken)
    {
        var result = await _recognizer.RecognizeAsync().AsTask(cancellationToken).ConfigureAwait(false);
        return new VoiceRecognitionResult(result.Status, result.Text);
    }

    public Task StopAsync(CancellationToken cancellationToken) =>
        _recognizer.StopRecognitionAsync().AsTask(cancellationToken);

    public void Dispose() => _recognizer.Dispose();
}
