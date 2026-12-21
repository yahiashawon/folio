using System.Speech.Synthesis;

namespace PdfReader.App.Services;

/// <summary>One installed Windows speech voice.</summary>
public sealed record VoiceOption(string Name, string Culture, string Gender)
{
    public string Label => string.IsNullOrWhiteSpace(Culture) ? Name : $"{Name} · {Culture}";
}

/// <summary>
/// Thin wrapper over Windows SAPI (System.Speech) for Read Aloud. It raises word-progress and
/// completion events on the UI thread and keeps all failures non-fatal: when no voice or audio
/// device is available the caller simply reports that speech is unavailable.
/// </summary>
public sealed class SpeechService : IDisposable
{
    private SpeechSynthesizer? _synth;
    private bool _stopping;
    private bool _disposed;

    /// <summary>True while an utterance is playing (including while paused).</summary>
    public bool IsSpeaking { get; private set; }
    public bool IsPaused { get; private set; }

    /// <summary>Character position and length of the word being spoken in the text passed to <see cref="Speak"/>.</summary>
    public event Action<int, int>? WordSpoken;
    /// <summary>Raised when an utterance finishes naturally (not when it is cancelled or replaced).</summary>
    public event Action? Finished;
    public event Action? StateChanged;

    public IReadOnlyList<VoiceOption> GetVoices()
    {
        try
        {
            using var probe = new SpeechSynthesizer();
            var list = new List<VoiceOption>();
            foreach (var v in probe.GetInstalledVoices())
            {
                if (!v.Enabled) continue;
                var vi = v.VoiceInfo;
                if (vi is null) continue;
                list.Add(new VoiceOption(vi.Name ?? "Voice", vi.Culture?.DisplayName ?? "", vi.Gender.ToString()));
            }
            return list;
        }
        catch
        {
            return Array.Empty<VoiceOption>();
        }
    }

    private SpeechSynthesizer? EnsureSynth()
    {
        if (_disposed) return null;
        if (_synth is not null) return _synth;
        try
        {
            var s = new SpeechSynthesizer();
            s.SetOutputToDefaultAudioDevice();
            s.SpeakProgress += OnSpeakProgress;
            s.SpeakCompleted += OnSpeakCompleted;
            _synth = s;
            return s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Starts speaking <paramref name="text"/> asynchronously, replacing anything already playing.</summary>
    public bool Speak(string text, string? voice, int rate, int volume)
    {
        var s = EnsureSynth();
        if (s is null || string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            if (IsSpeaking || IsPaused)
            {
                _stopping = true;
                try { s.SpeakAsyncCancelAll(); } catch { }
            }
            if (!string.IsNullOrWhiteSpace(voice))
            {
                try { s.SelectVoice(voice); } catch { /* keep the default voice */ }
            }
            s.Rate = Math.Clamp(rate, -10, 10);
            s.Volume = Math.Clamp(volume, 0, 100);
            _stopping = false;
            s.SpeakAsync(text);
            IsSpeaking = true;
            IsPaused = false;
            StateChanged?.Invoke();
            return true;
        }
        catch
        {
            IsSpeaking = false;
            IsPaused = false;
            return false;
        }
    }

    public void Pause()
    {
        if (_synth is null || !IsSpeaking || IsPaused) return;
        try
        {
            _synth.Pause();
            IsPaused = true;
            StateChanged?.Invoke();
        }
        catch { }
    }

    public void Resume()
    {
        if (_synth is null || !IsSpeaking || !IsPaused) return;
        try
        {
            _synth.Resume();
            IsPaused = false;
            StateChanged?.Invoke();
        }
        catch { }
    }

    public void Stop()
    {
        bool wasActive = IsSpeaking || IsPaused;
        _stopping = wasActive;
        IsSpeaking = false;
        IsPaused = false;
        if (wasActive && _synth is not null)
        {
            try { _synth.SpeakAsyncCancelAll(); } catch { }
        }
        if (wasActive) StateChanged?.Invoke();
    }

    private void OnSpeakProgress(object? sender, SpeakProgressEventArgs e)
    {
        if (_stopping) return;
        WordSpoken?.Invoke(e.CharacterPosition, e.CharacterCount);
    }

    private void OnSpeakCompleted(object? sender, SpeakCompletedEventArgs e)
    {
        bool cancelled = e.Cancelled || _stopping || e.Error is not null;
        _stopping = false;
        bool wasSpeaking = IsSpeaking;
        IsSpeaking = false;
        IsPaused = false;
        if (wasSpeaking || !cancelled) StateChanged?.Invoke();
        if (!cancelled) Finished?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;
        IsSpeaking = false;
        IsPaused = false;
        if (_synth is not null)
        {
            try { _synth.SpeakProgress -= OnSpeakProgress; } catch { }
            try { _synth.SpeakCompleted -= OnSpeakCompleted; } catch { }
            try { _synth.SpeakAsyncCancelAll(); } catch { }
            try { _synth.Dispose(); } catch { }
            _synth = null;
        }
    }
}
