using System.Runtime.InteropServices;

namespace VScan.Injection;

/// <summary>基于 SendInput 的按键注入：L1 走 Unicode，L2 走扫描码。</summary>
public sealed class SendInputInjector
{
    private static readonly int InputSize = Marshal.SizeOf<NativeMethods.INPUT>();

    /// <summary>KEYEVENTF_UNICODE 路径：字符以字面量送达，绕开输入法的"键→字"转换。</summary>
    public InjectResult TypeUnicode(string text, InjectOptions options, CancellationToken cancellationToken)
    {
        var target = ForegroundWindow.GetCurrent();

        if (text.Any(char.IsSurrogate))
        {
            return InjectResult.Failed("surrogate-not-supported", target);
        }

        var inputs = new List<NativeMethods.INPUT>(text.Length * 2 + 4);

        foreach (char character in text)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (character)
            {
                case '\t':
                    AddVirtualKey(inputs, NativeMethods.VkTab);
                    break;
                case '\n' or '\r':
                    AddVirtualKey(inputs, NativeMethods.VkReturn);
                    break;
                default:
                    if (char.IsControl(character))
                    {
                        return InjectResult.Failed($"control-char-not-allowed:0x{(int)character:X2}", target);
                    }

                    AddUnicode(inputs, character);
                    break;
            }

            if (options.CharDelayMs > 0 && inputs.Count > 0)
            {
                int sentSoFar = Flush(inputs);
                inputs.Clear();
                if (sentSoFar < 2)
                {
                    return new InjectResult(InjectOutcome.Partial, 0, false, "sendinput-rejected", target);
                }

                Thread.Sleep(options.CharDelayMs);
            }
        }

        AddTerminator(inputs, options.Terminator);

        int requested = inputs.Count;
        int sent = Flush(inputs);

        if (sent == requested)
        {
            return new InjectResult(InjectOutcome.Injected, text.Length, false, null, target);
        }

        string error = $"sendinput-partial:{sent}/{requested}:{Marshal.GetLastWin32Error()}";
        return new InjectResult(InjectOutcome.Partial, 0, false, error, target);
    }

    /// <summary>扫描码路径：只支持当前键盘布局可表示的字符，作为 Unicode 失败后的备选。</summary>
    public InjectResult TypeScancode(string text, InjectOptions options, CancellationToken cancellationToken)
    {
        var target = ForegroundWindow.GetCurrent();
        nint layout = NativeMethods.GetKeyboardLayout(0);
        var inputs = new List<NativeMethods.INPUT>(text.Length * 4 + 4);

        foreach (char character in text)
        {
            cancellationToken.ThrowIfCancellationRequested();

            short vkScan = NativeMethods.VkKeyScanExW(character, layout);
            if (vkScan == -1)
            {
                return InjectResult.Failed($"no-key-for-char:U+{(int)character:X4}", target);
            }

            byte virtualKey = (byte)(vkScan & 0xFF);
            bool shift = ((vkScan >> 8) & 0x01) != 0;
            ushort scan = (ushort)NativeMethods.MapVirtualKeyW(virtualKey, 0);

            if (shift)
            {
                AddKey(inputs, 0x10, 0, keyUp: false);
            }

            AddKey(inputs, virtualKey, scan, keyUp: false);
            AddKey(inputs, virtualKey, scan, keyUp: true);

            if (shift)
            {
                AddKey(inputs, 0x10, 0, keyUp: true);
            }
        }

        AddTerminator(inputs, options.Terminator);

        int requested = inputs.Count;
        int sent = Flush(inputs);
        return sent == requested
            ? new InjectResult(InjectOutcome.Injected, text.Length, false, null, target)
            : new InjectResult(InjectOutcome.Partial, 0, false, $"scancode-partial:{sent}/{requested}", target);
    }

    private static void AddUnicode(List<NativeMethods.INPUT> inputs, char character)
    {
        inputs.Add(KeyboardInput(0, (ushort)character, NativeMethods.KeyEventUnicode));
        inputs.Add(KeyboardInput(0, (ushort)character, NativeMethods.KeyEventUnicode | NativeMethods.KeyEventKeyUp));
    }

    private static void AddVirtualKey(List<NativeMethods.INPUT> inputs, ushort virtualKey)
    {
        inputs.Add(KeyboardInput(virtualKey, 0, 0));
        inputs.Add(KeyboardInput(virtualKey, 0, NativeMethods.KeyEventKeyUp));
    }

    private static void AddKey(List<NativeMethods.INPUT> inputs, ushort virtualKey, ushort scan, bool keyUp)
        => inputs.Add(KeyboardInput(virtualKey, scan, keyUp ? NativeMethods.KeyEventKeyUp : 0));

    private static void AddTerminator(List<NativeMethods.INPUT> inputs, KeyTerminator terminator)
    {
        switch (terminator)
        {
            case KeyTerminator.Enter:
                AddVirtualKey(inputs, NativeMethods.VkReturn);
                break;
            case KeyTerminator.Tab:
                AddVirtualKey(inputs, NativeMethods.VkTab);
                break;
            default:
                break;
        }
    }

    private static NativeMethods.INPUT KeyboardInput(ushort virtualKey, ushort scan, uint flags) => new()
    {
        Type = NativeMethods.InputKeyboard,
        Data = new NativeMethods.InputUnion
        {
            Keyboard = new NativeMethods.KEYBDINPUT
            {
                VirtualKey = virtualKey,
                ScanCode = scan,
                Flags = flags,
                Time = 0,
                ExtraInfo = 0,
            },
        },
    };

    private static int Flush(List<NativeMethods.INPUT> inputs)
    {
        const int chunkSize = 128;
        int sent = 0;

        for (int offset = 0; offset < inputs.Count; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, inputs.Count - offset);
            var chunk = new NativeMethods.INPUT[count];
            inputs.CopyTo(offset, chunk, 0, count);

            uint accepted = NativeMethods.SendInput((uint)count, chunk, InputSize);
            sent += (int)accepted;

            if (accepted < count)
            {
                break;
            }
        }

        return sent;
    }
}
