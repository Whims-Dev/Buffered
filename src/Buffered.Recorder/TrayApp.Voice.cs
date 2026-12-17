namespace Buffered.Recorder;

/// <summary>Saving a clip by saying the phrase (the voice command), when it is turned on in the settings.</summary>
sealed partial class TrayApp
{
    private VoiceTrigger? _voice;
    private readonly object _voiceLock = new();
    private string? _voiceFailed;   // why listening could not start (logged once)

    /// <summary>The recorded mic's sound, passed on to the listener while the voice command is on.</summary>
    private void OnMicSound(byte[] data, int channels)
    {
        VoiceTrigger? v;
        lock (_voiceLock) v = _voice;
        v?.Feed(data, channels);
    }

    /// <summary>Starts, stops or restarts listening so it matches the settings (the phrase and sensitivity are fixed for a listener).</summary>
    private void ApplyVoice()
    {
        lock (_voiceLock)
        {
            bool want = _settings.VoiceClip && !_quit;
            string phrase = VoiceTrigger.Clean(_settings.VoicePhrase);
            if (phrase.Length == 0) phrase = "clip that";
            if (_voice is { } v && (!want || v.Phrase != phrase || v.Sensitivity != _settings.VoiceSensitivity))
            {
                _voice = null; v.Dispose();
                LogLine("voice: stopped listening");
            }
            if (!want || _voice is not null) return;
            try
            {
                var next = new VoiceTrigger(phrase, _settings.VoiceSensitivity, () => SaveClip());
                next.Note += LogLine;
                _voice = next; _voiceFailed = null;
                LogLine($"voice: listening for \"{next.Phrase}\" (sensitivity {next.Sensitivity})");
            }
            catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                if (_voiceFailed != ex.Message) LogLine("voice: could not start listening: " + ex.Message);
                _voiceFailed = ex.Message;
            }
        }
    }

    private void StopVoice()
    {
        lock (_voiceLock) { _voice?.Dispose(); _voice = null; }
    }
}
