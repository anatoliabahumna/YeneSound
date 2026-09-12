using System.Threading;
using YeneSound.Diagnostics;
using YeneSound.Settings;

namespace YeneSound.Audio;

public enum ProfileSwitchSource
{
    Tray,
    Hotkey,
    AutoSwitch,
    Ui,
    Voice,
}

public sealed class ProfileSwitchEventArgs(AudioProfile profile, AudioSwitchResult result, ProfileSwitchSource source)
    : EventArgs
{
    public AudioProfile Profile { get; } = profile;
    public AudioSwitchResult Result { get; } = result;
    public ProfileSwitchSource Source { get; } = source;
}

public sealed class AudioProfileService
{
    private readonly AppSettings _settings;
    private readonly AudioDeviceService _audio;
    private readonly SemaphoreSlim _switchGate = new(1, 1);

    public event EventHandler<ProfileSwitchEventArgs>? ProfileSwitchCompleted;

    public AudioProfileService(AppSettings settings, AudioDeviceService audio)
    {
        _settings = settings;
        _audio = audio;
    }

    public IReadOnlyList<AudioProfile> GetProfiles()
    {
        var profiles = new List<AudioProfile> { _settings.DeskProfile, _settings.HeadsetProfile };
        profiles.AddRange(_settings.CustomProfiles);
        return profiles;
    }

    public AudioProfile? GetProfile(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return null;
        return GetProfiles().FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
    }

    public bool CanSwitchProfile(AudioProfile profile) =>
        profile.OutputDeviceId is Guid outputId
        && profile.InputDeviceId is Guid inputId
        && _audio.FindById(outputId) is { Type: AudioSwitcher.AudioApi.DeviceType.Playback }
        && _audio.FindById(inputId) is { Type: AudioSwitcher.AudioApi.DeviceType.Capture };

    public async Task<AudioSwitchResult> ToggleMainProfileAsync(ProfileSwitchSource source)
    {
        var target = GetMainToggleTarget();
        return await SwitchToProfileAsync(target.Id, source).ConfigureAwait(false);
    }

    public async Task<AudioSwitchResult> SwitchToProfileAsync(string profileId, ProfileSwitchSource source)
    {
        var profile = GetProfile(profileId);
        if (profile is null)
        {
            var missing = AudioSwitchResult.Failure(AudioSwitchFailureReason.InvalidProfile, "The selected profile no longer exists.");
            AppLog.Warn("profile", $"Profile switch failed: missing profile {profileId}.");
            return missing;
        }

        if (!await _switchGate.WaitAsync(0).ConfigureAwait(true))
        {
            var busy = AudioSwitchResult.Failure(AudioSwitchFailureReason.Busy, "Another profile switch is already in progress.");
            ProfileSwitchCompleted?.Invoke(this, new ProfileSwitchEventArgs(profile, busy, source));
            return busy;
        }

        try
        {
            var result = await SwitchToProfileAsync(profile).ConfigureAwait(true);
            if (result.Succeeded)
            {
                result = result with { Warning = RememberProfile(profile.Id) };
                AppLog.Info("profile", $"Applied profile '{profile.Name}' from {source}.");
            }
            else
            {
                AppLog.Warn("profile", $"Profile '{profile.Name}' failed from {source}: {result.Message}");
            }

            ProfileSwitchCompleted?.Invoke(this, new ProfileSwitchEventArgs(profile, result, source));
            return result;
        }
        finally
        {
            _switchGate.Release();
        }
    }

    public void OnHeadsetPresenceChanged(bool connected)
    {
        if (!_settings.AutoSwitchEnabled) return;

        var targetId = connected ? ProfileIds.Headset : ProfileIds.Desk;
        var target = GetProfile(targetId);
        if (target is null || !target.IsComplete)
        {
            AppLog.Warn("profile", $"Auto-switch ignored because {targetId} profile is incomplete.");
            return;
        }

        if (string.Equals(GetCurrentMainProfileId(), targetId, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(_settings.LastSelectedProfileId, targetId, StringComparison.OrdinalIgnoreCase))
            {
                var warning = RememberProfile(targetId);
                if (warning is not null)
                    ProfileSwitchCompleted?.Invoke(this, new ProfileSwitchEventArgs(target,
                        AudioSwitchResult.Success("Profile is already active.") with { Warning = warning }, ProfileSwitchSource.AutoSwitch));
            }

            AppLog.Info("profile", $"Auto-switch ignored because '{target.Name}' is already active.");
            return;
        }

        _ = SwitchToProfileAsync(targetId, ProfileSwitchSource.AutoSwitch);
    }

    private string? RememberProfile(string profileId)
    {
        _settings.LastSelectedProfileId = GetProfile(profileId)?.Id;
        try
        {
            _settings.Save();
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Error("profile", "Audio changed, but the selected profile could not be saved.", ex);
            return "Audio is set for this session, but YeneSound could not save the selected profile. Check that the settings folder is writable.";
        }
    }

    private Task<AudioSwitchResult> SwitchToProfileAsync(AudioProfile profile)
    {
        if (!profile.IsComplete)
        {
            return Task.FromResult(AudioSwitchResult.Failure(AudioSwitchFailureReason.InvalidProfile,
                $"{profile.Name} needs both an output and input device."));
        }

        return _audio.SetDefaultsAsync(profile.OutputDeviceId!.Value, profile.InputDeviceId!.Value);
    }

    private AudioProfile GetMainToggleTarget()
    {
        var currentMain = GetCurrentMainProfileId();
        if (string.Equals(currentMain, ProfileIds.Desk, StringComparison.OrdinalIgnoreCase))
            return _settings.HeadsetProfile;
        if (string.Equals(currentMain, ProfileIds.Headset, StringComparison.OrdinalIgnoreCase))
            return _settings.DeskProfile;

        return string.Equals(_settings.LastSelectedProfileId, ProfileIds.Desk, StringComparison.OrdinalIgnoreCase)
            ? _settings.HeadsetProfile
            : _settings.DeskProfile;
    }

    private string? GetCurrentMainProfileId()
    {
        var output = _audio.GetPlaybackDevices().FirstOrDefault(d => d.IsDefault)?.Id;
        var input = _audio.GetCaptureDevices().FirstOrDefault(d => d.IsDefault)?.Id;
        if (output is null || input is null) return null;

        if (_settings.DeskProfile.OutputDeviceId == output && _settings.DeskProfile.InputDeviceId == input)
            return ProfileIds.Desk;
        if (_settings.HeadsetProfile.OutputDeviceId == output && _settings.HeadsetProfile.InputDeviceId == input)
            return ProfileIds.Headset;
        return null;
    }
}
