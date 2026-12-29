using System.Windows.Threading;
using QuickTranslate.Services;
using Xunit;

namespace QuickTranslate.Tests;

public class EdgeTtsDispatcherTests
{
    [Fact]
    public async Task RunOnDispatcher_WhenAlreadyOnDispatcher_RunsInlineWithoutPump()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var ran = false;

        // Same-thread reentrancy must complete even if the dispatcher is not pumping
        // (this is the OnExit sync-over-async failure mode).
        await EdgeTtsService.RunOnDispatcherForTestsAsync(dispatcher, () => ran = true)
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(ran);
    }

    [Fact]
    public async Task DisposeAsync_OnOwningDispatcher_CompletesWithoutDeadlock()
    {
        var service = new EdgeTtsService(dispatcher: Dispatcher.CurrentDispatcher);

        await service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));

        // Second dispose is a no-op and must also return.
        await service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task DisposeAsync_ActiveSynthesis_WaitsForWorkerButDoesNotNeedDispatcherPump()
    {
        var worker = new ControlledSynthesizer();
        var service = new EdgeTtsService(worker, Dispatcher.CurrentDispatcher);
        var speaking = service.SpeakAsync("sample", null, null, 1, CancellationToken.None);
        Assert.True(worker.Started);

        var stopping = service.DisposeAsync().AsTask();
        Assert.True(worker.Token.IsCancellationRequested);
        Assert.False(stopping.IsCompleted);
        worker.Exit.TrySetCanceled(worker.Token);

        await Task.WhenAll(stopping, speaking).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(service.IsBusy);
        Assert.Equal(1, worker.Calls);
    }

    [Theory]
    [InlineData(TtsSpeakException.Runtime)]
    [InlineData(TtsSpeakException.Denied)]
    public async Task SpeakAsync_PermanentWorkerFailure_DoesNotRetryOrSwitchVoice(string kind)
    {
        var worker = new ControlledSynthesizer();
        worker.Exit.SetException(new TtsWorkerException(kind));
        await using var service = new EdgeTtsService(worker, Dispatcher.CurrentDispatcher);
        var error = await Assert.ThrowsAsync<TtsSpeakException>(() =>
            service.SpeakAsync("sample", "zh", null, 1, CancellationToken.None));

        Assert.Equal(kind, error.ErrorKind);
        Assert.Equal(1, error.Attempt);
        Assert.Equal(1, worker.Calls);
        Assert.False(service.IsBusy);
        Assert.DoesNotContain("音色", TtsSpeakException.UserFacingMessage(kind, TtsTextSelector.SelectionManual));
    }

    private sealed class ControlledSynthesizer : ITtsSynthesizer
    {
        public TaskCompletionSource<byte[]> Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public int Calls { get; private set; }
        public bool Started => Calls > 0;

        public Task<byte[]> SynthesizeAsync(string text, string voice, double rate, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            Calls++;
            return Exit.Task;
        }
    }
}
