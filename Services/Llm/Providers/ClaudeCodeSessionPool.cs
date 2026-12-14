using ICOGenerator.Localization;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace ICOGenerator.Services.Llm.Providers;

/// <summary>
/// Kho phiên của <see cref="ClaudeCodeCli"/>. Có trần: phiên ngồi chờ quá <see cref="IdleTimeout"/> (vòng lặp
/// agent bỏ dở) hoặc vượt <see cref="MaxSessions"/> thì bị đóng — tiến trình bị giết. Trượt kho chỉ có nghĩa là
/// lượt đó chạy như cũ (phiên mới, kể lại lịch sử), không bao giờ là lỗi.
/// </summary>
internal sealed class ClaudeCodeSessionPool : IClaudeCodeSessionPool, IDisposable
{
    // Đủ dài cho một tool chậm giữa hai lượt (audit POC chạy trình duyệt mất vài phút); cache 1 giờ của CLI
    // còn sống lâu hơn thế.
    internal static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);
    internal const int MaxSessions = 6;

    private readonly Func<ClaudeCodeInvocation, IClaudeCodeSession> _open;
    private readonly Dictionary<string, (IClaudeCodeSession Session, DateTime Since)> _idle = new();
    private readonly object _gate = new();
    private readonly Timer _sweeper;
    private bool _disposed;

    public ClaudeCodeSessionPool(Func<ClaudeCodeInvocation, IClaudeCodeSession> open)
    {
        _open = open;
        _sweeper = new Timer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        // Tiến trình con trên Windows không tự chết theo app: đóng hết khi app thoát.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Dispose();
    }

    public IClaudeCodeSession? Take(string key)
    {
        lock (_gate)
            return _idle.Remove(key, out var entry) ? entry.Session : null;
    }

    public IClaudeCodeSession Open(ClaudeCodeInvocation invocation) => _open(invocation);

    public void Keep(string key, IClaudeCodeSession session)
    {
        var evicted = new List<IClaudeCodeSession>();
        lock (_gate)
        {
            if (_disposed)
            {
                evicted.Add(session);
            }
            else
            {
                if (_idle.Remove(key, out var same))
                    evicted.Add(same.Session);
                _idle[key] = (session, DateTime.UtcNow);
                while (_idle.Count > MaxSessions)
                {
                    var oldest = _idle.MinBy(e => e.Value.Since);
                    _idle.Remove(oldest.Key);
                    evicted.Add(oldest.Value.Session);
                }
            }
        }
        evicted.ForEach(s => s.Dispose());
    }

    internal int IdleCount { get { lock (_gate) return _idle.Count; } }

    internal void Sweep(DateTime? now = null)
    {
        var cutoff = (now ?? DateTime.UtcNow) - IdleTimeout;
        var expired = new List<IClaudeCodeSession>();
        lock (_gate)
        {
            foreach (var key in _idle.Where(e => e.Value.Since < cutoff).Select(e => e.Key).ToList())
            {
                expired.Add(_idle[key].Session);
                _idle.Remove(key);
            }
        }
        expired.ForEach(s => s.Dispose());
    }

    public void Dispose()
    {
        List<IClaudeCodeSession> all;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            all = _idle.Values.Select(v => v.Session).ToList();
            _idle.Clear();
        }
        _sweeper.Dispose();
        all.ForEach(s => s.Dispose());
    }
}
