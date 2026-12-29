using ClaudeRevit.Services;
using ClaudeRevit.UI;
using Xunit;

namespace ClaudeRevit.Tests;

public class ReplySegmentsTests
{
    [Theory]
    [InlineData("plugin_dialog", true)]
    [InlineData("run_bimstarter_command", true)]
    [InlineData("run_modplus_command", true)]
    [InlineData("get_modplus_tools", false)]
    [InlineData("query_elements", false)]
    public void InteractiveCallsRequireAnIsolatedRound(string tool, bool expected) =>
        Assert.Equal(expected, StandardKnowledge.RequiresSeparateRound(tool));

    [Fact]
    public async Task PendingDispatchCannotMoveTextAcrossSupplementsOrMergeHistoryOnReload()
    {
        var messages = new List<ChatMessage> { new() { Text = "Задание" } };
        var reply = new ReplySegments(messages, "Astra");
        var pending = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var buffer = new DeltaBuffer(async action =>
        {
            if (pending.TrySetResult(action)) await release.Task;
            else action();
        }, reply.Append);
        buffer.Add("Этап 1");
        var queued = await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        buffer.Flush();
        messages.Add(new() { Text = "Уточнение" });
        buffer.Add("Этап ");
        queued();
        buffer.Add("2");
        buffer.Flush();
        messages.Add(new() { Text = "Ещё" });
        messages.Add(new() { Text = "И ещё" });
        buffer.Add("Готово");
        release.SetResult();
        await buffer.DisposeAsync();
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var workspace = ConversationWorkspace.Acquire(root.FullName,"doc");
            HistoryStore.Save(workspace, messages, []);
            var restored = HistoryStore.LoadUiMessages(workspace);
            Assert.Equal(new[]{"Задание","Этап 1","Уточнение","Этап 2","Ещё","И ещё","Готово"}, restored.Select(m => m.Text));
            Assert.All(restored.Where(m => m.Role == "assistant"), m => Assert.Equal("Astra", m.AssistantName));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void SeparateTurnsDoNotMergeEvenWithTheSameAssistant()
    {
        var messages = new List<ChatMessage>();
        new ReplySegments(messages, "A").Append("first");
        var next = new ReplySegments(messages,"A");
        next.Append("");
        Assert.False(next.HasOutput);
        next.Append("second");
        Assert.Equal(2, messages.Count);
    }
}
