using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace QuickTranslate.Services;

public interface ITtsSynthesizer
{
    Task<byte[]> SynthesizeAsync(string text, string voice, double rate, CancellationToken cancellationToken);
}

/// <summary>One private worker per attempt. Only a successful exit commits the audio.</summary>
public sealed class EdgeTtsClient : ITtsSynthesizer
{
    private const int MaxSsmlTextBytes = 3000;
    private readonly string _runtime;
    private readonly string _script;
    private readonly TimeSpan _idleTimeout;

    public EdgeTtsClient()
        : this(Path.Combine(AppContext.BaseDirectory, "tts-runtime"), TimeSpan.FromSeconds(15))
    {
    }

    internal EdgeTtsClient(string runtime, TimeSpan idleTimeout, string? script = null)
    {
        _runtime = runtime;
        _script = script ?? Path.Combine(runtime, "tts-worker.py");
        _idleTimeout = idleTimeout;
    }

    public Task<byte[]> SynthesizeAsync(string text, string voice, double rate, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(voice);

        // Process startup, pipe teardown and large text preparation stay off the WPF dispatcher.
        return Task.Run(() => RunAsync(text, voice, rate, cancellationToken), cancellationToken);
    }

    internal static string[] PrepareChunks(string text)
    {
        var cleaned = TtsTextSelector.NormalizeForSpeech(text, maxChars: 0, out _);
        // Budget escaped bytes, then undo exactly our own escaping. The worker takes plain text.
        return SplitUtf8ByByteLength(TtsTextSelector.EscapeSsml(cleaned), MaxSsmlTextBytes)
            .Where(chunk => !string.IsNullOrWhiteSpace(chunk))
            .Select(chunk => WebUtility.HtmlDecode(chunk))
            .ToArray();
    }

    private async Task<byte[]> RunAsync(string text, string voice, double rate, CancellationToken cancellationToken)
    {
        var chunks = PrepareChunks(text);
        if (chunks.Length == 0)
            throw new TtsWorkerException(TtsSpeakException.EmptyAudio);

        var request = new { voice, rate = TtsTextSelector.FormatProsodyRate(rate), chunks };
        cancellationToken.ThrowIfCancellationRequested();
        using var process = StartWorker();
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(_idleTimeout);
        // Anonymous pipe I/O on Windows can be blocked even after token cancellation.
        // The worker never spawns children. Terminating it closes both pipe ends.
        using var stop = idle.Token.Register(() => Terminate(process));
        var drainErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var audio = new MemoryStream();
        try
        {
            try
            {
                await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, request,
                    cancellationToken: idle.Token).ConfigureAwait(false);
                process.StandardInput.Close();

                var completed = await ReadAudioAsync(process.StandardOutput.BaseStream, audio, idle)
                    .ConfigureAwait(false);
                await process.WaitForExitAsync(idle.Token).ConfigureAwait(false);
                idle.Token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                    throw new TtsWorkerException(FailureKind(process.ExitCode));
                if (completed != chunks.Length)
                    throw new TtsWorkerException(TtsSpeakException.Protocol);
            }
            catch (Exception ex) when (idle.IsCancellationRequested && ex is IOException or OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("Speech worker stopped responding.");
            }
            catch (EndOfStreamException)
            {
                throw new TtsWorkerException(TtsSpeakException.Protocol);
            }
            catch (IOException)
            {
                throw new TtsWorkerException(TtsSpeakException.Runtime);
            }

            return audio.ToArray();
        }
        finally
        {
            Terminate(process);
            await process.WaitForExitAsync().ConfigureAwait(false);
            // Discard stderr without decoding, logging, or buffering provider diagnostics.
            try { await drainErrors.ConfigureAwait(false); }
            catch (IOException) { /* A terminated worker may close the diagnostic pipe early. */ }
        }
    }

    private async Task<int> ReadAudioAsync(Stream output, MemoryStream audio, CancellationTokenSource idle)
    {
        // A zero length terminates one nonempty segment. EOF alone cannot commit partial output.
        var header = new byte[sizeof(int)];
        var buffer = new byte[64 * 1024];
        var completed = 0;
        long start = 0;
        while (true)
        {
            var count = await output.ReadAtLeastAsync(header, header.Length, false, idle.Token).ConfigureAwait(false);
            if (count == 0)
                return start == audio.Length ? completed : -1;
            if (count != header.Length)
                throw new EndOfStreamException();
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length < 0 || length > buffer.Length)
                throw new TtsWorkerException(TtsSpeakException.Protocol);
            if (length == 0)
            {
                if (start == audio.Length)
                    throw new TtsWorkerException(TtsSpeakException.EmptyAudio);
                start = audio.Length;
                completed++;
            }
            else
            {
                await output.ReadExactlyAsync(buffer.AsMemory(0, length), idle.Token).ConfigureAwait(false);
                audio.Write(buffer, 0, length);
            }
            idle.CancelAfter(_idleTimeout);
        }
    }

    private Process StartWorker()
    {
        if (!File.Exists(_script))
            throw new TtsWorkerException(TtsSpeakException.Runtime);

        var start = new ProcessStartInfo(Path.Combine(_runtime, "python.exe"))
        {
            WorkingDirectory = _runtime,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-I", "-B", _script }
        };
        try
        {
            return Process.Start(start) ?? throw new TtsWorkerException(TtsSpeakException.Runtime);
        }
        catch (Win32Exception)
        {
            throw new TtsWorkerException(TtsSpeakException.Runtime);
        }
    }

    private static void Terminate(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException) { /* Already exited while stopping. */ }
        catch (Win32Exception) when (process.HasExited) { /* Exit raced TerminateProcess. */ }
    }

    // scripts/tts-worker.py returns only these categories. Never forward stderr or request data.
    internal static string FailureKind(int exitCode) => exitCode switch
    {
        10 => TtsSpeakException.Runtime,
        11 => TtsSpeakException.Denied,
        12 => TtsSpeakException.Timeout,
        13 => TtsSpeakException.WebSocket,
        14 => TtsSpeakException.EmptyAudio,
        15 => TtsSpeakException.Protocol,
        _ => TtsSpeakException.Runtime
    };

    internal static IReadOnlyList<string> SplitUtf8ByByteLength(string text, int maxBytes)
    {
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (string.IsNullOrEmpty(text))
            return Array.Empty<string>();

        var utf8 = Encoding.UTF8;
        var bytes = utf8.GetBytes(text);
        if (bytes.Length <= maxBytes)
            return new[] { text };

        var parts = new List<string>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            var remaining = bytes.Length - offset;
            var take = Math.Min(maxBytes, remaining);

            // Only a continuation byte *after* the cut means the cut is inside a character.
            while (take > 0 && offset + take < bytes.Length && (bytes[offset + take] & 0xC0) == 0x80)
                take--;

            // When maxBytes is too small for a single multi-byte character,
            // include at least one complete character to make forward progress.
            if (take == 0)
            {
                Rune.DecodeFromUtf8(bytes.AsSpan(offset), out _, out take);
            }

            // Avoid splitting an SSML entity such as &amp;.
            var slice = bytes.AsSpan(offset, take);
            var amp = slice.LastIndexOf((byte)'&');
            if (amp > 0 && !slice[amp..].Contains((byte)';'))
            {
                take = amp;
            }

            parts.Add(utf8.GetString(bytes, offset, take));
            offset += take;
        }

        return parts;
    }
}

internal sealed class TtsWorkerException(string errorKind) : Exception("Speech synthesis failed.")
{
    public string ErrorKind { get; } = errorKind;
}
