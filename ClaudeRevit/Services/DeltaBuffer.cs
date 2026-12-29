using System.Text;
using ClaudeRevit.UI;

namespace ClaudeRevit.Services;

// One outstanding pump, including dispatcher backpressure. Drain on all exit paths.
internal sealed class DeltaBuffer(Func<Action, Task> dispatch, Action<string> render) : IAsyncDisposable
{
    private readonly StringBuilder _pending = new();
    private Task? _pump;
    private bool _closed;

    public void Add(string text)
    {
        if (text.Length == 0) return;
        lock (_pending)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            _pending.Append(text);
            _pump ??= PumpAsync();
        }
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            await Task.Delay(40).ConfigureAwait(false);
            // Drain on the dispatcher so already queued work cannot carry old
            // text across a supplement that was inserted in the meantime.
            await dispatch(Flush).ConfigureAwait(false);
            lock (_pending)
            {
                if (_pending.Length != 0) continue;
                _pump = null;
                return;
            }
        }
    }

    // Called only on the same dispatcher as the conversation.
    public void Flush()
    {
        string text;
        lock (_pending)
        {
            if (_pending.Length == 0) return;
            text = _pending.ToString();
            _pending.Clear();
        }
        render(text);
    }

    public ValueTask DisposeAsync()
    {
        lock (_pending)
        {
            _closed = true;
            return new(_pump ?? Task.CompletedTask);
        }
    }
}

// One logical reply may have several UI segments without artificial API turns.
internal sealed class ReplySegments(IList<ChatMessage> messages, string assistant)
{
    private ChatMessage? _last;
    public bool HasOutput => _last != null;

    public void Append(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (_last != null && messages.Count > 0 && ReferenceEquals(messages[^1], _last))
        {
            _last.Text += text;
            return;
        }
        _last = new ChatMessage { Role = "assistant", AssistantName = assistant, Text = text };
        messages.Add(_last);
    }
}
