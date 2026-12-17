using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;

namespace Buffered.Recorder;

/// <summary>
/// Saves a clip when the user says the phrase (such as "clip that") into the mic the recorder records, so in VR it is the headset's mic.
/// It uses Windows' own English speech recogniser, on this PC; nothing is sent anywhere.
///
/// A recogniser that only knows the phrase hears it in almost anything said (the old attempt was "too sensitive"), and an unusual word such
/// as "Buffered" is easily missed (it "didn't get it at all"). So: the phrase is short, common words, and the recogniser also knows ordinary
/// talk (dictation). Talk that only sounds a bit like the phrase is then taken as talk, and a clip is saved only when what was said is
/// the phrase on its own, with enough confidence. The sensitivity setting moves that confidence.
/// </summary>
public sealed class VoiceTrigger : IDisposable
{
    private readonly SpeechRecognitionEngine _engine;
    private readonly PcmPipe _pipe = new();
    private readonly Grammar _command;
    private readonly Action _save;
    private readonly float _needed;
    private long _lastSave;
    private volatile bool _closed;

    public string Phrase { get; }
    public int Sensitivity { get; }
    /// <summary>When the phrase was heard and how sure the recogniser was (for the log, to tune the sensitivity). What else is said is never passed on.</summary>
    public event Action<string>? Note;

    /// <summary>Starts listening. Throws if Windows has no English (US) speech recogniser.</summary>
    public VoiceTrigger(string phrase, int sensitivity, Action save)
    {
        Phrase = Clean(phrase); Sensitivity = Math.Clamp(sensitivity, 0, 100); _save = save;
        if (Phrase.Length == 0) Phrase = "clip that";
        _needed = Needed(Sensitivity);
        var info = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.Name == "en-US")
                   ?? SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                   ?? throw new InvalidOperationException("Windows has no English speech recogniser");
        _engine = new SpeechRecognitionEngine(info);
        _command = new Grammar(new GrammarBuilder(Phrase) { Culture = info.Culture }) { Name = "command", Weight = 1f };
        _engine.LoadGrammar(_command);
        _engine.LoadGrammar(new DictationGrammar { Name = "talk", Weight = 0.6f });
        _engine.SpeechRecognized += Recognized;
        _engine.RecognizeCompleted += (_, e) => { if (e.Error is not null) { Note?.Invoke("voice: the recogniser stopped: " + e.Error.Message); return; } if (!_closed) try { _engine.RecognizeAsync(RecognizeMode.Multiple); } catch (InvalidOperationException) { } };
        _engine.SetInputToAudioStream(_pipe, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        _engine.RecognizeAsync(RecognizeMode.Multiple);
    }

    /// <summary>The confidence the phrase needs: 0.85 at the strictest, 0.35 at the most sensitive, 0.6 in the middle.</summary>
    public static float Needed(int sensitivity) => 0.85f - 0.5f * Math.Clamp(sensitivity, 0, 100) / 100f;

    /// <summary>The phrase as it is listened for: lower case, letters and digits only.</summary>
    public static string Clean(string phrase) =>
        string.Join(' ', new string((phrase ?? "").Select(c => char.IsLetterOrDigit(c) || c == '\'' ? char.ToLowerInvariant(c) : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private void Recognized(object? sender, SpeechRecognizedEventArgs e)
    {
        // (ordinary talk is never written anywhere: only whether the phrase was heard, and how sure the recogniser was)
        if (e.Result.Grammar != _command) return;
        bool sure = e.Result.Confidence >= _needed;
        Note?.Invoke($"voice: heard the phrase, sure {e.Result.Confidence:0.00} (needs {_needed:0.00}){(sure ? "" : ": not saved")}");
        if (!sure) return;
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastSave) < 3000) return;   // one clip per command, even if it is heard twice
        Interlocked.Exchange(ref _lastSave, now);
        _save();
    }

    /// <summary>
    /// Takes the mic's sound as the recorder gets it (48 kHz, 16-bit, 1 or 2 channels) and passes it on at 16 kHz mono, which the recogniser reads.
    /// Every three samples are averaged into one.
    /// </summary>
    public void Feed(byte[] data, int channels)
    {
        if (_closed || channels < 1) return;
        int frame = 2 * channels, frames = data.Length / frame / 3;
        var output = new byte[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            int sum = 0;
            for (int k = 0; k < 3; k++)
                for (int c = 0; c < channels; c++) { int o = (i * 3 + k) * frame + c * 2; sum += (short)(data[o] | data[o + 1] << 8); }
            short v = (short)Math.Clamp(sum / (3 * channels), short.MinValue, short.MaxValue);
            output[i * 2] = (byte)v; output[i * 2 + 1] = (byte)(v >> 8);
        }
        _pipe.Write(output);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _pipe.Close();
        try { _engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { }
        _engine.Dispose();
    }

    /// <summary>A stream the recogniser reads from: a read waits for the next sound instead of ending, so the recogniser keeps listening.</summary>
    private sealed class PcmPipe : Stream
    {
        private readonly Queue<byte[]> _blocks = new();
        private byte[]? _current; private int _offset;
        private bool _closed;
        private long _queued, _read;
        private const long MaxQueued = 16000 * 2 * 10;   // ten seconds: if the recogniser falls behind, the oldest sound is dropped

        public void Write(byte[] block)
        {
            lock (_blocks)
            {
                if (_closed) return;
                _blocks.Enqueue(block); _queued += block.Length;
                while (_queued > MaxQueued && _blocks.Count > 1) _queued -= _blocks.Dequeue().Length;
                Monitor.PulseAll(_blocks);
            }
        }

        public override void Close() { lock (_blocks) { _closed = true; Monitor.PulseAll(_blocks); } base.Close(); }

        // the recogniser expects every read to be filled (a short read looks like the end of the sound), so a read waits until there is enough
        public override int Read(byte[] buffer, int offset, int count)
        {
            int done = 0;
            lock (_blocks)
            {
                while (done < count)
                {
                    if (_current is null || _offset >= _current.Length)
                    {
                        if (_blocks.Count > 0) { _current = _blocks.Dequeue(); _queued -= _current.Length; _offset = 0; continue; }
                        if (_closed) break;
                        Monitor.Wait(_blocks);
                        continue;
                    }
                    int n = Math.Min(count - done, _current.Length - _offset);
                    Buffer.BlockCopy(_current, _offset, buffer, offset + done, n);
                    _offset += n; done += n;
                }
                _read += done;
            }
            return done;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => long.MaxValue;   // (asked for when the recogniser opens it: an endless stream)
        // the recogniser asks where it is in the stream (a seek by 0): the number of bytes it has read
        public override long Position { get { lock (_blocks) return _read; } set { } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => Position;
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
