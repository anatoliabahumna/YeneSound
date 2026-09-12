namespace YeneSound.Audio;

public enum AudioSwitchFailureReason
{
    None,
    DeviceMissing,
    DeviceInactive,
    WrongDeviceType,
    ApplyFailed,
    RollbackFailed,
    InvalidProfile,
    Busy,
    Unsupported,
    Exception,
}

public sealed record AudioSwitchResult(
    bool Succeeded,
    AudioSwitchFailureReason FailureReason,
    string Message,
    AudioDeviceInfo? Output = null,
    AudioDeviceInfo? Input = null,
    string? Warning = null)
{
    public static AudioSwitchResult Success(string message, AudioDeviceInfo? output = null, AudioDeviceInfo? input = null) =>
        new(true, AudioSwitchFailureReason.None, message, output, input);

    public static AudioSwitchResult Failure(AudioSwitchFailureReason reason, string message) =>
        new(false, reason, message);
}
