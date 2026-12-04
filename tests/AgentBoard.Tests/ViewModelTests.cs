using System.Text.Json.Nodes;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>The window's Closing path at view-model level (no window is created).</summary>
public class ClosingTests
{
    /// <summary>A headless call that only ends when it is cancelled, like a summary still running when the window closes.</summary>
    sealed class BlockingRunner : IHeadlessRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SawCancel { get; private set; }

        public async Task<JsonNode?> RunAsync(HeadlessRequest request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { SawCancel = true; throw; }
            return null;
        }
    }

    static MainViewModel Create(TempRoot root, IHeadlessRunner runner)
    {
        root.File(@"Prompts\summarize-prompt.md", "P");
        var claude = new FakeProvider(ToolIds.Claude, [new AgentSession(ToolIds.Claude, "s-1", @"D:\work", "n", "idle", 1)]);
        // Not a dry run (that refuses the day-end record); the runner and launcher are fakes.
        var services = new MainViewModel.Services(root.Path, false, new TaskStore(root.Path), new ProviderRegistry([claude]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), runner, new PromptFiles(Path.Combine(root.Path, "Prompts")));
        return new MainViewModel(services, Strings.Load());
    }

    [Fact]
    public async Task Closing_during_a_save_cancels_it_and_closes_once_it_has_stopped()
    {
        using var root = new TempRoot();
        var runner = new BlockingRunner();
        var vm = Create(root, runner);

        var save = vm.SaveCommand.ExecuteAsync(null);
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(vm.IsBusy);

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.False(vm.RequestClose(() => closed.TrySetResult()));     // the window must not close yet
        Assert.False(vm.RequestClose(() => throw new InvalidOperationException("asked twice")));
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(60));          // ... and closes once the job wound down

        Assert.True(runner.SawCancel);
        Assert.False(vm.IsBusy);
        Assert.True(vm.RequestClose(() => { }));
        await save;
    }

    [Fact]
    public void Closing_while_idle_closes_at_once()
    {
        using var root = new TempRoot();
        var vm = Create(root, new BlockingRunner());
        var called = false;
        Assert.True(vm.RequestClose(() => called = true));
        Assert.False(called);
    }
}
