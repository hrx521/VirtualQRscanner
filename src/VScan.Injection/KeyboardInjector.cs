namespace VScan.Injection;

/// <summary>
/// 默认注入器：Unicode → 扫描码 → 剪贴板，逐级降级。
/// 只负责"把文本变成按键"，不做任何窗口判断（决策 D2）。
/// </summary>
public sealed class KeyboardInjector : IKeyboardInjector
{
    private readonly SendInputInjector _sendInput = new();
    private readonly ClipboardInjector _clipboard = new();

    public Task<InjectResult> TypeAsync(string text, InjectOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Task.Run(() => Type(text, options ?? InjectOptions.Default, cancellationToken), cancellationToken);
    }

    private InjectResult Type(string text, InjectOptions options, CancellationToken cancellationToken)
    {
        bool needsClipboard = text.Length > options.ClipboardThreshold || text.Any(char.IsSurrogate);

        if (needsClipboard)
        {
            return options.AllowClipboardFallback
                ? _clipboard.Paste(text, options, cancellationToken)
                : InjectResult.Failed("text-requires-clipboard-but-disabled");
        }

        if (!options.PreferUnicode)
        {
            var scanFirst = _sendInput.TypeScancode(text, options, cancellationToken);
            if (scanFirst.Success || !options.AllowClipboardFallback)
            {
                return scanFirst;
            }

            return _clipboard.Paste(text, options, cancellationToken);
        }

        var unicode = _sendInput.TypeUnicode(text, options, cancellationToken);
        if (unicode.Success)
        {
            return unicode;
        }

        // 实测结论：扫描码路径会被中文输入法改写（全角标点、吞字），
        // 因此它在降级顺序里排在剪贴板之后，只作为最后手段。
        if (options.AllowClipboardFallback)
        {
            var clipboard = _clipboard.Paste(text, options, cancellationToken);
            if (clipboard.Success)
            {
                return clipboard;
            }
        }

        var scancode = _sendInput.TypeScancode(text, options, cancellationToken);
        return scancode.Success ? scancode : unicode;
    }
}
