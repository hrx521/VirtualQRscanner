using System.Runtime.InteropServices;

namespace VScan.Injection;

/// <summary>剪贴板兜底：写入文本 → Ctrl+V → 还原原剪贴板。</summary>
public sealed class ClipboardInjector
{
    public InjectResult Paste(string text, InjectOptions options, CancellationToken cancellationToken)
    {
        var target = ForegroundWindow.GetCurrent();

        string? backup = options.RestoreClipboard ? TryGetText() : null;

        if (!SetText(text))
        {
            return InjectResult.Failed("clipboard-open-failed", target);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            SendCtrlV();
            Thread.Sleep(120);

            // 粘贴只负责文本，结尾键必须单独补发，否则回车/Tab 会丢。
            SendTerminator(options.Terminator);

            return new InjectResult(InjectOutcome.InjectedViaClipboard, text.Length, true, null, target);
        }
        finally
        {
            if (options.RestoreClipboard)
            {
                if (backup is null)
                {
                    Clear();
                }
                else
                {
                    SetText(backup);
                }
            }
        }
    }

    public static string? TryGetText()
    {
        if (!OpenWithRetry())
        {
            return null;
        }

        try
        {
            nint handle = NativeMethods.GetClipboardData(NativeMethods.CfUnicodeText);
            if (handle == nint.Zero)
            {
                return null;
            }

            nint pointer = NativeMethods.GlobalLock(handle);
            if (pointer == nint.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                NativeMethods.GlobalUnlock(handle);
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public static bool SetText(string text)
    {
        if (!OpenWithRetry())
        {
            return false;
        }

        try
        {
            if (!NativeMethods.EmptyClipboard())
            {
                return false;
            }

            int bytes = (text.Length + 1) * sizeof(char);
            nint memory = NativeMethods.GlobalAlloc(NativeMethods.GmemMoveable, (nuint)bytes);
            if (memory == nint.Zero)
            {
                return false;
            }

            nint pointer = NativeMethods.GlobalLock(memory);
            if (pointer == nint.Zero)
            {
                NativeMethods.GlobalFree(memory);
                return false;
            }

            try
            {
                Marshal.Copy(text.ToCharArray(), 0, pointer, text.Length);
                Marshal.WriteInt16(pointer, text.Length * sizeof(char), 0);
            }
            finally
            {
                NativeMethods.GlobalUnlock(memory);
            }

            if (NativeMethods.SetClipboardData(NativeMethods.CfUnicodeText, memory) == nint.Zero)
            {
                NativeMethods.GlobalFree(memory);
                return false;
            }

            // 所有权已转移给系统，不再 GlobalFree。
            return true;
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public static void Clear()
    {
        if (!OpenWithRetry())
        {
            return;
        }

        try
        {
            NativeMethods.EmptyClipboard();
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    private static bool OpenWithRetry()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (NativeMethods.OpenClipboard(nint.Zero))
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return false;
    }

    private static void SendCtrlV()
    {
        ushort scan = (ushort)NativeMethods.MapVirtualKeyW(NativeMethods.VkV, 0);

        var inputs = new[]
        {
            KeyboardInput(NativeMethods.VkControl, 0, keyUp: false),
            KeyboardInput(NativeMethods.VkV, scan, keyUp: false),
            KeyboardInput(NativeMethods.VkV, scan, keyUp: true),
            KeyboardInput(NativeMethods.VkControl, 0, keyUp: true),
        };

        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void SendTerminator(KeyTerminator terminator)
    {
        ushort virtualKey = terminator switch
        {
            KeyTerminator.Enter => NativeMethods.VkReturn,
            KeyTerminator.Tab => NativeMethods.VkTab,
            _ => 0,
        };

        if (virtualKey == 0)
        {
            return;
        }

        var inputs = new[]
        {
            KeyboardInput(virtualKey, 0, keyUp: false),
            KeyboardInput(virtualKey, 0, keyUp: true),
        };

        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
        Thread.Sleep(30);
    }

    private static NativeMethods.INPUT KeyboardInput(ushort virtualKey, ushort scan, bool keyUp) => new()
    {
        Type = NativeMethods.InputKeyboard,
        Data = new NativeMethods.InputUnion
        {
            Keyboard = new NativeMethods.KEYBDINPUT
            {
                VirtualKey = virtualKey,
                ScanCode = scan,
                Flags = keyUp ? NativeMethods.KeyEventKeyUp : 0,
                Time = 0,
                ExtraInfo = 0,
            },
        },
    };
}
