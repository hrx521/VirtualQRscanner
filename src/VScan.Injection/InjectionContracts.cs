namespace VScan.Injection;

/// <summary>注入结尾键。</summary>
public enum KeyTerminator
{
    None,
    Enter,
    Tab,
}

/// <summary>注入选项。</summary>
public sealed record InjectOptions
{
    public KeyTerminator Terminator { get; init; } = KeyTerminator.Enter;

    /// <summary>字符间延迟（毫秒），0 表示整批发送。</summary>
    public int CharDelayMs { get; init; }

    /// <summary>优先使用 KEYEVENTF_UNICODE（可绕过输入法转换）。</summary>
    public bool PreferUnicode { get; init; } = true;

    /// <summary>SendInput 失败时是否允许剪贴板兜底。</summary>
    public bool AllowClipboardFallback { get; init; } = true;

    /// <summary>超过该长度直接走剪贴板。实测 SendInput Unicode 单事件在中文输入法下约 10ms，60 字符的 UDI 串要 1.3s，故降到 32。</summary>
    public int ClipboardThreshold { get; init; } = 32;

    /// <summary>剪贴板兜底后是否还原原内容。</summary>
    public bool RestoreClipboard { get; init; } = true;

    public static InjectOptions Default { get; } = new();
}

public enum InjectOutcome
{
    /// <summary>SendInput 全部事件被系统接受。</summary>
    Injected,

    /// <summary>SendInput 只送出了一部分。</summary>
    Partial,

    /// <summary>通过剪贴板粘贴完成。</summary>
    InjectedViaClipboard,

    Failed,
}

/// <summary>注入结果。</summary>
public sealed record InjectResult(
    InjectOutcome Outcome,
    int CharsSent,
    bool UsedClipboard,
    string? Error,
    ForegroundWindowInfo? Target)
{
    public bool Success => Outcome is InjectOutcome.Injected or InjectOutcome.InjectedViaClipboard;

    public static InjectResult Failed(string error, ForegroundWindowInfo? target = null)
        => new(InjectOutcome.Failed, 0, false, error, target);
}

/// <summary>键盘注入器抽象。实现必须保证顺序，不得并发插入。</summary>
public interface IKeyboardInjector
{
    Task<InjectResult> TypeAsync(string text, InjectOptions options, CancellationToken cancellationToken = default);
}

/// <summary>注入时刻的前台窗口快照，仅用于记录与排障，不参与决策。</summary>
public sealed record ForegroundWindowInfo(
    nint Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    bool IsElevated);
