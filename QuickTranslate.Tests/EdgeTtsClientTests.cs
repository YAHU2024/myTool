using System.Diagnostics;
using System.IO;
using System.Text;
using QuickTranslate.Services;
using Xunit;

namespace QuickTranslate.Tests;

public sealed class EdgeTtsClientTests
{
    [Fact]
    public void PrepareChunks_LongText_PreservesOriginalTextAndBudgetsEscapedBytes()
    {
        var first = new string('甲', 1000);
        var second = new string('乙', 1000);
        Assert.Equal(new[] { first, second }, EdgeTtsClient.PrepareChunks(first + second));

        var raw = first[..999] + "&amp;🎉<测试> \"' &lt; &#65;\n" + second;
        var parts = EdgeTtsClient.PrepareChunks(raw);
        Assert.Equal(raw, string.Concat(parts));
        Assert.All(parts, part =>
            Assert.InRange(Encoding.UTF8.GetByteCount(TtsTextSelector.EscapeSsml(part)), 1, 3000));
    }

    [Fact]
    public async Task SynthesizeAsync_MissingRuntime_NonRetryableWithoutSystemPythonFallback()
    {
        var client = new EdgeTtsClient(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), TimeSpan.FromSeconds(5));
        var ex = await Assert.ThrowsAsync<TtsWorkerException>(() =>
            client.SynthesizeAsync("sample", TtsTextSelector.VoiceJenny, 1, CancellationToken.None));
        Assert.Equal(TtsSpeakException.Runtime, ex.ErrorKind);
        Assert.False(TtsSpeakException.IsRetryable(ex.ErrorKind));
    }

    [Fact]
    public async Task SynthesizeAsync_AlreadyCancelled_DoesNotStartWorker()
    {
        var client = new EdgeTtsClient();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.SynthesizeAsync("sample", TtsTextSelector.VoiceJenny, 1, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(10, TtsSpeakException.Runtime, false)]
    [InlineData(11, TtsSpeakException.Denied, false)]
    [InlineData(12, TtsSpeakException.Timeout, true)]
    [InlineData(13, TtsSpeakException.WebSocket, true)]
    [InlineData(14, TtsSpeakException.EmptyAudio, true)]
    [InlineData(15, TtsSpeakException.Protocol, false)]
    [InlineData(99, TtsSpeakException.Runtime, false)]
    public void FailureKind_ClassifiesWorkerExit(int code, string expected, bool retry)
    {
        var kind = EdgeTtsClient.FailureKind(code);
        Assert.Equal(expected, kind);
        Assert.Equal(retry, TtsSpeakException.IsRetryable(kind));
    }

    // Run the real pipe/worker contract offline, replacing only the network provider.
    [SkippableFact]
    public async Task SynthesizeAsync_PassesPlainTextAndRate_CombinesAudioFromBothSegments()
    {
        using var worker = new TestWorker("""
            assert self.rate == "+10%" and self.voice == "zh-CN-YunxiNeural"
            assert self.text in ("甲" * 1000, "乙 &amp; <测试> 🎉")
            yield {"type": "audio", "data": b"first" if self.text[0] == "甲" else b"second"}
            """);
        var bytes = await worker.Client.SynthesizeAsync(new string('甲', 1000) + "乙 &amp; <测试> 🎉",
            TtsTextSelector.VoiceYunxi, 1.1, CancellationToken.None);
        Assert.Equal("firstsecond", Encoding.ASCII.GetString(bytes));
    }

    [SkippableTheory]
    [InlineData(true, "direct")]
    [InlineData(false, "proxy")]
    public async Task SynthesizeAsync_UsesHttpsProxyUnlessExcluded(bool bypass, string expected)
    {
        using var worker = new TestWorker("""
            yield {"type": "audio", "data": b"direct" if self.proxy is None else b"proxy"}
            """, bypass: bypass);
        var bytes = await worker.Client.SynthesizeAsync("sample", TtsTextSelector.VoiceJenny, 1, CancellationToken.None);
        Assert.Equal(expected, Encoding.ASCII.GetString(bytes));
    }

    [SkippableTheory]
    [InlineData("return", TtsSpeakException.EmptyAudio)]
    [InlineData("raise aiohttp.ClientResponseError(None, (), status=403)", TtsSpeakException.Denied)]
    [InlineData("raise TimeoutError()", TtsSpeakException.Timeout)]
    [InlineData("raise edge_tts.exceptions.IncompleteAudio('partial')", TtsSpeakException.WebSocket)]
    [InlineData("sys.exit(0)", TtsSpeakException.Protocol)]
    [InlineData("sys.stdout.buffer.write(b'bad'); sys.exit(0)", TtsSpeakException.Protocol)]
    [InlineData("sys.exit(99)", TtsSpeakException.Runtime)]
    public async Task SynthesizeAsync_FailureInSecondSegment_RejectsPartialAudioAndDiscardsStderr(
        string failure, string expectedKind)
    {
        using var worker = new TestWorker($$"""
            if self.text[0] == "a":
                yield {"type": "audio", "data": b"first"}
                return
            sys.stderr.write(self.text * 10000)
            sys.stderr.flush()
            {{failure}}
            """);
        const string sensitive = "PrivateSpeechSample987";
        var ex = await Assert.ThrowsAsync<TtsWorkerException>(() => worker.Client.SynthesizeAsync(
            new string('a', 3000) + sensitive, TtsTextSelector.VoiceJenny, 1, CancellationToken.None));
        Assert.Equal(expectedKind, ex.ErrorKind);
        Assert.DoesNotContain(sensitive, ex.ToString());
    }

    [SkippableFact]
    public async Task SynthesizeAsync_CancelDuringSecondChunk_ReapsWorker()
    {
        using var worker = new TestWorker("""
            if self.text[0] == "a":
                yield {"type": "audio", "data": b"first"}
                return
            ready()
            await asyncio.Event().wait()
            """);
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var speaking = worker.Client.SynthesizeAsync(new string('a', 3000) + "second",
            TtsTextSelector.VoiceJenny, 1, source.Token);
        var pid = await worker.WaitForReadyAsync(source.Token);
        using var child = Process.GetProcessById(pid);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => speaking.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(child.HasExited);
    }

    [SkippableFact]
    public async Task SynthesizeAsync_NoProgress_TimesOutEvenAfterPartialAudio()
    {
        using var worker = new TestWorker("""
            yield {"type": "audio", "data": b"start"}
            ready()
            await asyncio.Event().wait()
            """, TimeSpan.FromSeconds(3));
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var speaking = worker.Client.SynthesizeAsync("hello", TtsTextSelector.VoiceJenny, 1, source.Token);
        var pid = await worker.WaitForReadyAsync(source.Token);
        using var child = Process.GetProcessById(pid);
        await Assert.ThrowsAsync<TimeoutException>(() => speaking);
        Assert.True(child.HasExited);
    }

    private sealed class TestWorker : IDisposable
    {
        private readonly string _script;
        public EdgeTtsClient Client { get; }

        public TestWorker(string streamBody, TimeSpan? timeout = null, bool bypass = true)
        {
            var runtime = Path.Combine(AppContext.BaseDirectory, "tts-runtime");
            Skip.IfNot(File.Exists(Path.Combine(runtime, "python.exe")), "Run python scripts/install-tts-runtime.py before building.");
            _script = Path.Combine(Path.GetTempPath(), $"test-tts-{Guid.NewGuid():N}.py");
            var script = """
                import asyncio, os, sys, pathlib, runpy, edge_tts, aiohttp, urllib.request
                urllib.request.proxy_bypass = lambda host: BYPASS and host == "speech.platform.bing.com"
                urllib.request.getproxies = lambda: {"https": "http://localhost:12345"}
                def ready():
                    path = pathlib.Path(__file__)
                    path.with_suffix(".pid").write_text(str(os.getpid()))
                    path.with_suffix(".pid").replace(path.with_suffix(".ready"))
                class FakeProvider:
                    def __init__(self, text, voice, *, rate, proxy, max_retries, receive_timeout):
                        assert len(sys.argv) == 1 and max_retries == 0
                        assert proxy is None or proxy == "http://localhost:12345"
                        self.proxy = proxy
                        self.text, self.voice, self.rate = text, voice, rate
                    async def stream(self):
                        BODY
                edge_tts.Communicate = FakeProvider
                runpy.run_path("tts-worker.py", run_name="__main__")
                """;
            File.WriteAllText(_script, script.Replace("BYPASS", bypass ? "True" : "False")
                .Replace("BODY", streamBody.ReplaceLineEndings("\n        ")));
            Client = new EdgeTtsClient(runtime, timeout ?? TimeSpan.FromSeconds(15), _script);
        }

        public async Task<int> WaitForReadyAsync(CancellationToken token)
        {
            var ready = Path.ChangeExtension(_script, ".ready");
            using var watcher = new FileSystemWatcher(Path.GetTempPath(), Path.GetFileName(ready));
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Renamed += (_, _) => changed.TrySetResult();
            watcher.EnableRaisingEvents = true;
            if (!File.Exists(ready))
                await changed.Task.WaitAsync(token);
            return int.Parse(await File.ReadAllTextAsync(ready, token));
        }

        public void Dispose()
        {
            File.Delete(_script);
            File.Delete(Path.ChangeExtension(_script, ".pid"));
            File.Delete(Path.ChangeExtension(_script, ".ready"));
        }
    }

    // ==================== UTF-8 byte chunking (P2-3) ====================

    [Fact]
    public void SplitUtf8ByByteLength_PreservesMultiByteChineseCharacters()
    {
        // "你好" = 6 UTF-8 bytes. Each char is 3 bytes.
        var parts = EdgeTtsClient.SplitUtf8ByByteLength("你好", maxBytes: 3);
        Assert.Equal(2, parts.Count);
        Assert.Equal("你", parts[0]);
        Assert.Equal("好", parts[1]);
        // No char is split — each decoded chunk is a complete character.
        Assert.All(parts, p => Assert.True(p.Length == 1));
    }

    [Fact]
    public void SplitUtf8ByByteLength_ReassemblesToOriginal()
    {
        var original = "中国🎉世界test &amp; hello";
        var parts = EdgeTtsClient.SplitUtf8ByByteLength(original, maxBytes: 8);
        var reassembled = string.Concat(parts);
        Assert.Equal(original, reassembled);
    }

    [Fact]
    public void SplitUtf8ByByteLength_NoReplacementCharacterInAnyChunk()
    {
        // Mix that exercises 2-byte, 3-byte, and 4-byte UTF-8 sequences.
        var mixed = "a¢你🎉测试Ωend"; // '¢' = 2B, '你' = 3B, '🎉' = 4B
        var parts = EdgeTtsClient.SplitUtf8ByByteLength(mixed, maxBytes: 5);
        Assert.All(parts, p => Assert.DoesNotContain('\uFFFD', p));
        var reassembled = string.Concat(parts);
        Assert.Equal(mixed, reassembled);
    }

    [Fact]
    public void SplitUtf8ByByteLength_EmojiFourByteSequenceNotTruncated()
    {
        // 🎉 = 0xF0 0x9F 0x8E 0x89 (4 bytes)
        var text = "🎉🎉🎉";
        var parts = EdgeTtsClient.SplitUtf8ByByteLength(text, maxBytes: 5);
        Assert.Equal(3, parts.Count);
        // Each chunk must decode to exactly one 🎉 without replacement characters.
        Assert.All(parts, p => Assert.Equal("🎉", p));
    }

    [Fact]
    public void SplitUtf8ByByteLength_ExactlyAtCharacterBoundary()
    {
        // "abc你好" = 3 + 6 = 9 bytes. maxBytes=3 should split as "abc", "你", "好".
        var parts = EdgeTtsClient.SplitUtf8ByByteLength("abc你好", maxBytes: 3);
        Assert.Equal(3, parts.Count);
        Assert.Equal("abc", parts[0]);
        Assert.Equal("你", parts[1]);
        Assert.Equal("好", parts[2]);
    }

    [Fact]
    public void SplitUtf8ByByteLength_SingleCharExceedsMaxBytes_IncludesAtLeastOneChar()
    {
        // 🎉 is 4 bytes. With maxBytes=2, we must still produce at least one chunk
        // containing the complete 4-byte emoji.
        var parts = EdgeTtsClient.SplitUtf8ByByteLength("🎉", maxBytes: 2);
        Assert.Single(parts);
        Assert.Equal("🎉", parts[0]);
    }

    [Fact]
    public void SplitUtf8ByByteLength_EntityWithinChunkPreserved()
    {
        var escaped = TtsTextSelector.EscapeSsml("a & b < c");
        // "a &amp; b &lt; c" — all ASCII, entities are intact.
        var parts = EdgeTtsClient.SplitUtf8ByByteLength(escaped, maxBytes: 8);
        // Ensure no chunk has an unclosed '&' that would break SSML.
        Assert.All(parts, part => Assert.False(part.Contains('&') && !part.Contains(';')));
        var reassembled = string.Concat(parts);
        Assert.Equal(escaped, reassembled);
    }

    [Fact]
    public void SplitUtf8ByByteLength_ChineseBeforeEscapedEntity_PacksWholeCharacters()
    {
        var prefix = new string('文', 999);
        var text = prefix + "&amp;🎉中文";
        var parts = EdgeTtsClient.SplitUtf8ByByteLength(text, 3000);

        Assert.Equal(new[] { prefix, "&amp;🎉中文" }, parts);
    }

    [Fact]
    public void SplitUtf8ByByteLength_EntityAndMultibyteMixed()
    {
        // "你好 &amp; 世界" — multibyte + entity + multibyte.
        var text = "你好 &amp; 世界";
        var parts = EdgeTtsClient.SplitUtf8ByByteLength(text, maxBytes: 7);
        Assert.All(parts, p => Assert.DoesNotContain('\uFFFD', p));
        var reassembled = string.Concat(parts);
        Assert.Equal(text, reassembled);
    }

    [Fact]
    public void SplitUtf8ByByteLength_AllAsciiTextNoSplit()
    {
        var parts = EdgeTtsClient.SplitUtf8ByByteLength("hello world", maxBytes: 3000);
        Assert.Single(parts);
        Assert.Equal("hello world", parts[0]);
    }

    [Fact]
    public void SplitUtf8ByByteLength_EmptyOrInvalidArgs()
    {
        Assert.Empty(EdgeTtsClient.SplitUtf8ByByteLength("", 100));
        Assert.Empty(EdgeTtsClient.SplitUtf8ByByteLength(null!, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EdgeTtsClient.SplitUtf8ByByteLength("text", 0));
    }
}
