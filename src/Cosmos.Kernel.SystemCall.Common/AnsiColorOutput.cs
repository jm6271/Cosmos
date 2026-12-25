// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Globalization;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.System.Sessions;

namespace Cosmos.Kernel.SystemCall.Common;

// A console descriptor keeps its own partial sequence across writes. Completed
// color commands affect the session shared by stdout, stderr, and the shell.
internal sealed class AnsiColorOutput
{
    private const char Escape = '\x1b';

    private static readonly ConsoleColor[] s_palette =
    [
        ConsoleColor.Black, ConsoleColor.DarkRed, ConsoleColor.DarkGreen, ConsoleColor.DarkYellow,
        ConsoleColor.DarkBlue, ConsoleColor.DarkMagenta, ConsoleColor.DarkCyan, ConsoleColor.Gray,
        ConsoleColor.DarkGray, ConsoleColor.Red, ConsoleColor.Green, ConsoleColor.Yellow,
        ConsoleColor.Blue, ConsoleColor.Magenta, ConsoleColor.Cyan, ConsoleColor.White
    ];

    private enum State { Text, Escape, Csi }

    private readonly char[] _parameters = new char[64];
    private State _state;
    private int _parameterLength;

    internal void Write(ConsoleSession console, ReadOnlySpan<char> text)
    {
        // Keep color changes and the text they style in order on the session.
        using var interrupts = InternalCpu.DisableInterruptsScope();
        while (!text.IsEmpty)
        {
            char c = text[0];
            if (c == Escape)
            {
                _state = State.Escape;
            }
            else if (_state == State.Escape && c == '[')
            {
                _state = State.Csi;
                _parameterLength = 0;
            }
            else if (_state == State.Csi && c is >= '\x40' and <= '\x7e')
            {
                if (c == 'm' && _parameterLength >= 0)
                {
                    ApplyColors(console, _parameters.AsSpan(0, _parameterLength));
                }

                _state = State.Text;
            }
            else if (_state == State.Csi && c is >= '\x20' and <= '\x3f')
            {
                if (_parameterLength >= 0 && _parameterLength < _parameters.Length &&
                    (char.IsAsciiDigit(c) || c is ';' or ':'))
                {
                    _parameters[_parameterLength++] = c;
                }
                else
                {
                    // Discard an unsupported or overlong CSI through its final byte.
                    _parameterLength = -1;
                }
            }
            else
            {
                _state = State.Text;
                int nextEscape = text.IndexOf(Escape);
                if (nextEscape < 0)
                {
                    console.Write(text);
                    return;
                }

                console.Write(text[..nextEscape]);
                text = text[nextEscape..];
                continue;
            }

            text = text[1..];
        }
    }

    private static void ApplyColors(ConsoleSession console, ReadOnlySpan<char> parameters)
    {
        if (parameters.IsEmpty)
        {
            console.ResetColors();
            return;
        }

        var parts = parameters.Split(';');
        while (parts.MoveNext())
        {
            ReadOnlySpan<char> part = parameters[parts.Current];
            int color = 0;
            if (!part.IsEmpty && !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out color))
            {
                continue;
            }

            switch (color)
            {
                case 0:
                    console.ResetColors();
                    break;
                case >= 30 and <= 37:
                    console.ForegroundColor = s_palette[color - 30];
                    break;
                case 39:
                    console.ResetColors(foreground: true, background: false);
                    break;
                case >= 40 and <= 47:
                    console.BackgroundColor = s_palette[color - 40];
                    break;
                case 49:
                    console.ResetColors(foreground: false, background: true);
                    break;
                case >= 90 and <= 97:
                    console.ForegroundColor = s_palette[color - 90 + 8];
                    break;
                case >= 100 and <= 107:
                    console.BackgroundColor = s_palette[color - 100 + 8];
                    break;
                case 38 or 48 or 58:
                    // Extended colors have operands that might look like basic SGR codes.
                    // Skip the index in mode 5 and the three RGB components in mode 2.
                    if (!parts.MoveNext())
                    {
                        return;
                    }

                    ReadOnlySpan<char> mode = parameters[parts.Current];
                    int operands = mode.SequenceEqual("5") ? 1 : mode.SequenceEqual("2") ? 3 : 0;
                    if (operands == 0)
                    {
                        return;
                    }

                    for (int i = 0; i < operands && parts.MoveNext(); i++)
                    {
                    }
                    break;
            }
        }
    }
}
