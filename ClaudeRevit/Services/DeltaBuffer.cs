using System.Text;

namespace ClaudeRevit.Services;

// One outstanding pump, including dispatcher backpressure. Drain on all exit paths.
internal sealed class DeltaBuffer(Func<string, Task> render) : IAsyncDisposable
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
            string text;
            lock (_pending)
            {
                text = _pending.ToString();
                _pending.Clear();
            }
            await render(text).ConfigureAwait(false);
            lock (_pending)
            {
                if (_pending.Length != 0) continue;
                _pump = null;
                return;
            }
        }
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
