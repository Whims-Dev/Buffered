using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Buffered.UI;

/// <summary>
/// The speech recogniser behind auto captions: whisper.cpp with its small English model, run on this PC (nothing is sent anywhere).
/// Neither comes with Buffered: both are downloaded the first time captions are made (about 200 MB), from pinned versions checked against their published SHA-256.
/// </summary>
internal static class Whisper
{
    // whisper.cpp's Windows x64 CPU build (the newer releases have no plain x64 CPU build)
    private const string ZipUrl = "https://github.com/ggml-org/whisper.cpp/releases/download/b5130/whisper-bin-x64.zip";
    private const string ZipSha = "f9ec6c52a2e949b62ab51fa21d0d497958f9e41c3010c157c4e42932d5316f3c";
    private const long ZipBytes = 8_573_270;
    // the small English model, quantized (190 MB): good with noisy game chat, about 20 times faster than real time on 8 threads
    private const string ModelFile = "ggml-small.en-q5_1.bin";
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small.en-q5_1.bin";
    private const string ModelSha = "bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30";
    private const long ModelBytes = 190_098_681;
    private const string Version = "b5130-small.en-q5_1";

    /// <summary>About how much the first use downloads, in MB.</summary>
    public static int DownloadMb => (int)Math.Round((ZipBytes + ModelBytes) / 1e6);

    private static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Buffered", "whisper");
    private static string Cli => Path.Combine(Dir, "bin", "whisper-cli.exe");
    private static string Model => Path.Combine(Dir, ModelFile);
    private static string Marker => Path.Combine(Dir, "ready.txt");

    /// <summary>True when the recogniser has been downloaded and checked.</summary>
    public static bool Ready
    {
        get
        {
            try { return File.Exists(Cli) && File.Exists(Model) && File.Exists(Marker) && File.ReadAllText(Marker).Trim() == Version; }
            catch (IOException) { return false; }
        }
    }

    /// <summary>Downloads and unpacks what is missing. <paramref name="progress"/> gets a share of the whole download (0 to 1).</summary>
    public static async Task EnsureAsync(Action<double> progress, CancellationToken cancel)
    {
        if (Ready) return;
        Directory.CreateDirectory(Dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Buffered");
        double total = ZipBytes + ModelBytes;

        string zip = Path.Combine(Dir, "whisper-bin-x64.zip.part");
        await DownloadAsync(http, ZipUrl, zip, ZipSha, done => progress(done / total), cancel);
        string bin = Path.Combine(Dir, "bin");
        if (Directory.Exists(bin)) Directory.Delete(bin, true);
        Directory.CreateDirectory(bin);
        using (var archive = ZipFile.OpenRead(zip))
            foreach (var e in archive.Entries)
            {
                // only what the command-line recogniser needs (the zip also has demos, tests and other programs)
                string name = e.Name;
                bool needed = name is "whisper-cli.exe" or "whisper.dll" or "ggml.dll" or "ggml-base.dll" || name.StartsWith("ggml-cpu-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                if (needed) e.ExtractToFile(Path.Combine(bin, name), overwrite: true);
            }
        File.Delete(zip);

        if (!File.Exists(Model) || !await HashMatchesAsync(Model, ModelSha, cancel))
        {
            string part = Model + ".part";
            await DownloadAsync(http, ModelUrl, part, ModelSha, done => progress((ZipBytes + done) / total), cancel);
            File.Move(part, Model, overwrite: true);
        }
        File.WriteAllText(Marker, Version);
        progress(1);
    }

    private static async Task DownloadAsync(HttpClient http, string url, string path, string sha, Action<long> progress, CancellationToken cancel)
    {
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            await using var src = await response.Content.ReadAsStreamAsync(cancel);
            await using var dst = File.Create(path);
            var buf = new byte[1 << 16];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, cancel)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), cancel);
                done += n; progress(done);
            }
        }
        if (!await HashMatchesAsync(path, sha, cancel))
        {
            File.Delete(path);
            throw new InvalidDataException("The downloaded file wasn't the expected one (its checksum didn't match), so it was thrown away.");
        }
    }

    private static async Task<bool> HashMatchesAsync(string path, string sha, CancellationToken cancel)
    {
        await using var f = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(f, cancel);
        return Convert.ToHexString(hash).Equals(sha, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Recognises the speech in a 16 kHz mono WAV file and returns whisper's JSON (one word per segment, with its times).
    /// Runs below normal priority, so a game running at the same time keeps the processor.
    /// </summary>
    public static async Task<string> TranscribeAsync(string wav, Action<double> progress, CancellationToken cancel)
    {
        string outBase = Path.Combine(Path.GetDirectoryName(wav)!, Path.GetFileNameWithoutExtension(wav));
        int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        var psi = new ProcessStartInfo(Cli) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(Cli)! };
        // -ojf -dtw: every word piece with the moment whisper's alignment heard it (needs flash attention off, -nfa); much closer to the voice than the segment times
        foreach (var a in new[] { "-m", Model, "-f", wav, "-l", "en", "-ojf", "-dtw", "small.en", "-nfa", "-of", outBase, "-np", "-pp", "-t", threads.ToString() }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        ProcessPriority.TrySet(p, ProcessPriorityClass.BelowNormal);
        var err = new System.Text.StringBuilder();
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not { } line) return;
            int at = line.IndexOf("progress =", StringComparison.Ordinal);
            if (at >= 0 && int.TryParse(line[(at + 10)..].Trim().TrimEnd('%'), out int pct)) progress(pct / 100.0);
            else err.AppendLine(line);
        };
        p.OutputDataReceived += (_, _) => { };
        p.BeginErrorReadLine(); p.BeginOutputReadLine();
        using var reg = cancel.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        await p.WaitForExitAsync(CancellationToken.None);
        cancel.ThrowIfCancellationRequested();
        string json = outBase + ".json";
        if (p.ExitCode != 0 || !File.Exists(json)) throw new InvalidOperationException("The speech recogniser failed: " + string.Join(" ", err.ToString().Split('\n').TakeLast(3)).Trim());
        return await File.ReadAllTextAsync(json, cancel);
    }
}
