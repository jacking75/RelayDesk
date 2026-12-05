using System.Text;

namespace RelayDesk;

internal readonly record struct Cell
{
    public string? Text { get; init; }
    readonly int foreground,
        background;
    public bool WideTail { get; }

    // Terminal colors are opaque RGB. Zero represents an untouched cell.
    public Color Fore => foreground == 0 ? Color.Empty : Color.FromArgb(foreground);
    public Color Back => background == 0 ? Color.Empty : Color.FromArgb(background);

    public Cell(string? text, Color fore, Color back, bool wideTail = false)
    {
        Text = text;
        foreground = fore.ToArgb();
        background = back.ToArgb();
        WideTail = wideTail;
    }
}

// The two screen grids and the bounded history own all retained terminal output.
internal sealed class TerminalBuffer
{
    public static readonly Color DefaultFore = Color.FromArgb(222, 236, 226),
        DefaultBack = Color.FromArgb(17, 31, 25);
    static readonly Color[] Palette =
    [
        Color.Black,
        Color.IndianRed,
        Color.MediumSeaGreen,
        Color.Khaki,
        Color.SteelBlue,
        Color.Orchid,
        Color.CadetBlue,
        Color.Silver,
        Color.Gray,
        Color.LightCoral,
        Color.LightGreen,
        Color.LightYellow,
        Color.LightSkyBlue,
        Color.Plum,
        Color.PaleTurquoise,
        Color.White,
    ];
    static readonly string[] Ascii = Enumerable
        .Range(0, 128)
        .Select(i => ((char)i).ToString())
        .ToArray();
    readonly Queue<Cell[]> history = new();
    Cell[]?[] recycled = [];
    Cell[][] grid;
    (Cell[][] Grid, int X, int Y)? primary;
    int x,
        y,
        savedX,
        savedY,
        top,
        bottom;
    Color fg = DefaultFore,
        bg = DefaultBack;
    bool inverse,
        bold,
        wrap,
        autoWrap = true,
        insert;

    enum Parse
    {
        Text,
        Escape,
        Charset,
        Csi,
        Osc,
        OscEnd,
        Ignore,
        IgnoreEnd,
    }

    Parse state;
    readonly StringBuilder control = new();
    bool overflow;
    char? high;
    public int Cols { get; private set; }
    public int Rows { get; private set; }
    public int CursorX => x;
    public int CursorY => y;
    public bool CursorVisible { get; private set; } = true;
    public bool ApplicationCursor { get; private set; }
    public bool BracketedPaste { get; private set; }
    public int HistoryCount => primary == null ? history.Count : 0;
    public event Action<int, int>? Dirty;
    public event Action<string>? DirectoryReported,
        Reply;
    public event Action<string>? CommandFinished;
    string? shellCommand;
    bool shellExecuting;

    public TerminalBuffer(int cols, int rows)
    {
        Cols = cols;
        Rows = rows;
        grid = Grid(cols, rows);
        bottom = rows - 1;
    }

    static Cell[][] Grid(int cols, int rows) =>
        Enumerable.Range(0, rows).Select(_ => new Cell[cols]).ToArray();

    public Cell[][] View(int offset)
    {
        if (offset <= 0 || primary != null)
            return grid;
        return history.Skip(Math.Max(0, history.Count - offset)).Concat(grid).Take(Rows).ToArray();
    }

    public void Resize(int cols, int rows)
    {
        if (cols == Cols && rows == Rows)
            return;
        Cell[][] ResizeGrid(Cell[][] source)
        {
            var next = Grid(cols, rows);
            for (int i = 0; i < Math.Min(rows, source.Length); i++)
                Array.Copy(source[i], next[i], Math.Min(cols, source[i].Length));
            return next;
        }
        grid = ResizeGrid(grid);
        if (primary is { } p)
            primary = (ResizeGrid(p.Grid), Math.Min(p.X, cols - 1), Math.Min(p.Y, rows - 1));
        Cols = cols;
        Rows = rows;
        top = 0;
        bottom = rows - 1;
        Move(x, y);
        Dirty?.Invoke(0, bottom);
    }

    void Move(int col, int row)
    {
        x = Math.Clamp(col, 0, Cols - 1);
        y = Math.Clamp(row, 0, Rows - 1);
        wrap = false;
    }

    Cell Blank => new(null, fg, inverse ? fg : bg);

    void Clear(int row, int start, int end)
    {
        if (end > start)
            Array.Fill(grid[row], Blank, start, end - start);
        Dirty?.Invoke(row, row);
    }

    void Scroll(int start, int end, int count, bool down)
    {
        if (end < start)
            return;
        count = Math.Clamp(count, 1, end - start + 1);
        if (recycled.Length < count)
            recycled = new Cell[count][];
        bool saveHistory = !down && start == 0 && end == Rows - 1 && primary == null;
        for (int i = 0; i < count; i++)
        {
            var outgoing = grid[(down ? end - count + 1 : start) + i];
            if (saveHistory)
            {
                recycled[i] = history.Count == 5000 ? history.Dequeue() : null;
                history.Enqueue(outgoing);
            }
            else
                recycled[i] = outgoing;
        }
        Array.Copy(
            grid,
            down ? start : start + count,
            grid,
            down ? start + count : start,
            end - start + 1 - count
        );
        for (int i = 0; i < count; i++)
        {
            int row = down ? start + i : end - i;
            grid[row] = recycled[i] is { } reuse && reuse.Length == Cols ? reuse : new Cell[Cols];
            recycled[i] = null;
            Array.Fill(grid[row], Blank);
        }
        Dirty?.Invoke(start, end);
    }

    void LineFeed()
    {
        if (y == bottom)
            Scroll(top, bottom, 1, false);
        else
            y = Math.Min(Rows - 1, y + 1);
        wrap = false;
    }

    void Put(Rune rune)
    {
        var cat = Rune.GetUnicodeCategory(rune);
        if (
            cat
            is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.EnclosingMark
        )
        {
            int prev = Math.Max(0, wrap ? x : x - 1);
            if (grid[y][prev].WideTail)
                prev = Math.Max(0, prev - 1);
            var cell = grid[y][prev];
            if ((cell.Text?.Length ?? 0) < 32)
                grid[y][prev] = cell with { Text = cell.Text + rune };
            Dirty?.Invoke(y, y);
            return;
        }
        int n = rune.Value;
        bool wide =
            n
            is >= 0x1100
                and <= 0x115F
                or >= 0x2E80
                and <= 0xA4CF
                or >= 0xAC00
                and <= 0xD7A3
                or >= 0xF900
                and <= 0xFAFF
                or >= 0xFE10
                and <= 0xFE6F
                or >= 0xFF01
                and <= 0xFF60
                or >= 0x1F300
                and <= 0x1FAFF
                or >= 0x20000
                and <= 0x3FFFD;
        if (autoWrap && (wrap || wide && x == Cols - 1))
        {
            x = 0;
            LineFeed();
        }
        if (insert)
            Shift(wide ? 2 : 1, true);
        var fore = bold && fg == DefaultFore ? Color.White : fg;
        if (grid[y][x].WideTail && x > 0)
            grid[y][x - 1] = Blank;
        if (x + 1 < Cols && grid[y][x + 1].WideTail)
            grid[y][x + 1] = Blank;
        grid[y][x] = new(
            rune.IsAscii ? Ascii[n] : rune.ToString(),
            inverse ? bg : fore,
            inverse ? fore : bg
        );
        if (wide && x + 1 < Cols)
            grid[y][++x] = new(null, fg, inverse ? fore : bg, true);
        Dirty?.Invoke(y, y);
        if (x == Cols - 1)
            wrap = true;
        else
            x++;
    }

    public void Feed(ReadOnlySpan<char> chars)
    {
        int oldY = y;
        foreach (char c in chars)
        {
            if (state == Parse.Text && high is char h)
            {
                high = null;
                if (Rune.TryCreate(h, c, out var pair))
                {
                    Put(pair);
                    continue;
                }
                Put(Rune.ReplacementChar);
            }
            switch (state)
            {
                case Parse.Text:
                    switch (c)
                    {
                        case '\x1b':
                            state = Parse.Escape;
                            break;
                        case '\r':
                            x = 0;
                            wrap = false;
                            break;
                        case '\n':
                        case '\v':
                        case '\f':
                            LineFeed();
                            break;
                        case '\b':
                            Move(x - 1, y);
                            break;
                        case '\t':
                            Move((x / 8 + 1) * 8, y);
                            break;
                        default:
                            if (char.IsHighSurrogate(c))
                                high = c;
                            else if (!char.IsControl(c))
                                Put(Rune.TryCreate(c, out var r) ? r : Rune.ReplacementChar);
                            break;
                    }
                    break;
                case Parse.Escape:
                    state = Parse.Text;
                    switch (c)
                    {
                        case '[':
                        case ']':
                            control.Clear();
                            overflow = false;
                            state = c == '[' ? Parse.Csi : Parse.Osc;
                            break;
                        case 'P':
                        case '_':
                        case '^':
                            state = Parse.Ignore;
                            break;
                        case '(':
                        case ')':
                            state = Parse.Charset;
                            break;
                        case '7':
                            savedX = x;
                            savedY = y;
                            break;
                        case '8':
                            Move(savedX, savedY);
                            break;
                        case 'D':
                            LineFeed();
                            break;
                        case 'E':
                            x = 0;
                            LineFeed();
                            break;
                        case 'M':
                            if (y == top)
                                Scroll(top, bottom, 1, true);
                            else
                                Move(x, y - 1);
                            break;
                        case 'c':
                            grid = Grid(Cols, Rows);
                            primary = null;
                            top = 0;
                            bottom = Rows - 1;
                            Move(0, 0);
                            fg = DefaultFore;
                            bg = DefaultBack;
                            bold = inverse = insert = ApplicationCursor = BracketedPaste = false;
                            CursorVisible = autoWrap = true;
                            Dirty?.Invoke(0, bottom);
                            break;
                    }
                    break;
                case Parse.Charset:
                    state = Parse.Text;
                    break;
                case Parse.Csi:
                    if (c is >= '@' and <= '~')
                    {
                        if (!overflow)
                            Csi(c, control.ToString());
                        state = Parse.Text;
                    }
                    else if (c == '\x1b')
                        state = Parse.Escape;
                    else
                        Append(c, 128);
                    break;
                case Parse.Osc:
                    if (c == '\a')
                        EndOsc();
                    else if (c == '\x1b')
                        state = Parse.OscEnd;
                    else
                        Append(c, 4096);
                    break;
                case Parse.OscEnd:
                    if (c == '\\')
                        EndOsc();
                    else
                        state = Parse.Osc;
                    break;
                case Parse.Ignore:
                    if (c == '\x1b')
                        state = Parse.IgnoreEnd;
                    break;
                case Parse.IgnoreEnd:
                    state = c == '\\' ? Parse.Text : Parse.Ignore;
                    break;
            }
        }
        Dirty?.Invoke(oldY, oldY);
        Dirty?.Invoke(y, y);
    }

    void Append(char c, int max)
    {
        if (control.Length < max)
            control.Append(c);
        else
            overflow = true;
    }

    void EndOsc()
    {
        state = Parse.Text;
        if (overflow)
            return;
        var value = control.ToString();
        if (value.StartsWith("633;", StringComparison.Ordinal))
        {
            var marker = value[4..];
            if (marker.StartsWith("E;", StringComparison.Ordinal))
            {
                shellCommand = DecodeProperty(marker[2..].Split(';', 2)[0]);
                shellExecuting = false;
            }
            else if (marker == "C")
                shellExecuting = shellCommand != null;
            else if (marker == "D" || marker.StartsWith("D;", StringComparison.Ordinal))
            {
                if (
                    shellExecuting
                    && shellCommand is { Length: > 0 } cmd
                    && !cmd.Any(char.IsControl)
                )
                    CommandFinished?.Invoke(cmd);
                shellExecuting = false;
                shellCommand = null;
            }
            else if (marker == "A")
            {
                shellCommand = null;
                shellExecuting = false;
            }
            else if (marker.StartsWith("P;Cwd=", StringComparison.Ordinal))
            {
                string path = DecodeProperty(marker[6..]).Replace('\\', '/');
                if (!path.Any(char.IsControl))
                    DirectoryReported?.Invoke(path);
            }
            return;
        }
        if (
            value.StartsWith("7;")
            && Uri.TryCreate(value[2..], UriKind.Absolute, out var uri)
            && uri.IsFile
        )
        {
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            if (!path.Any(char.IsControl))
                DirectoryReported?.Invoke(path);
        }
    }

    static string DecodeProperty(string value)
    {
        var result = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                if (value[i + 1] == '\\')
                {
                    result.Append('\\');
                    i++;
                    continue;
                }
                if (
                    value[i + 1] == 'x'
                    && i + 3 < value.Length
                    && byte.TryParse(
                        value.AsSpan(i + 2, 2),
                        System.Globalization.NumberStyles.HexNumber,
                        null,
                        out var b
                    )
                )
                {
                    result.Append((char)b);
                    i += 3;
                    continue;
                }
            }
            result.Append(value[i]);
        }
        return result.ToString();
    }

    void Shift(int count, bool right)
    {
        count = Math.Clamp(count, 1, Cols - x);
        Array.Copy(
            grid[y],
            right ? x : x + count,
            grid[y],
            right ? x + count : x,
            Cols - x - count
        );
        Clear(y, right ? x : Cols - count, right ? x + count : Cols);
    }

    void Csi(char op, string raw)
    {
        bool priv = raw.StartsWith('?');
        int[] a = raw.TrimStart('?', '>')
            .Split(';')
            .Select(s => int.TryParse(s, out var n) ? Math.Clamp(n, 0, 65535) : 0)
            .ToArray();
        int n = Math.Max(1, a[0]);
        switch (op)
        {
            case 'A':
                Move(x, y - n);
                break;
            case 'B':
            case 'e':
                Move(x, y + n);
                break;
            case 'C':
            case 'a':
                Move(x + n, y);
                break;
            case 'D':
                Move(x - n, y);
                break;
            case 'E':
                Move(0, y + n);
                break;
            case 'F':
                Move(0, y - n);
                break;
            case 'G':
            case '\x60':
                Move(n - 1, y);
                break;
            case 'd':
                Move(x, n - 1);
                break;
            case 'H':
            case 'f':
                Move(Math.Max(1, a.ElementAtOrDefault(1)) - 1, n - 1);
                break;
            case 'K':
                if (a[0] <= 2)
                    Clear(y, a[0] == 0 ? x : 0, a[0] == 1 ? x + 1 : Cols);
                break;
            case 'J':
                if (a[0] == 3)
                {
                    history.Clear();
                    break;
                }
                if (a[0] is 0 or 1 or 2)
                    for (int r = a[0] == 0 ? y : 0; r <= (a[0] == 1 ? y : Rows - 1); r++)
                        Clear(r, r == y && a[0] == 0 ? x : 0, r == y && a[0] == 1 ? x + 1 : Cols);
                break;
            case 'L':
            case 'M':
                if (y >= top && y <= bottom)
                    Scroll(y, bottom, n, op == 'L');
                break;
            case 'S':
            case 'T':
                Scroll(top, bottom, n, op == 'T');
                break;
            case 'P':
            case '@':
                Shift(n, op == '@');
                break;
            case 'X':
                Clear(y, x, Math.Min(Cols, x + n));
                break;
            case 'r':
                int last = a.ElementAtOrDefault(1);
                if (n - 1 < Rows && (last == 0 || last > n))
                {
                    top = n - 1;
                    bottom = last == 0 ? Rows - 1 : Math.Min(last, Rows) - 1;
                    Move(0, 0);
                }
                break;
            case 's':
                savedX = x;
                savedY = y;
                break;
            case 'u':
                Move(savedX, savedY);
                break;
            case 'h':
            case 'l':
                foreach (int mode in a)
                    Mode(priv, mode, op == 'h');
                break;
            case 'm':
                Style(a);
                break;
            case 'n':
                if (n == 6)
                    Reply?.Invoke($"\x1b[{y + 1};{x + 1}R");
                else if (n == 5)
                    Reply?.Invoke("\x1b[0n");
                break;
            case 'c':
                Reply?.Invoke("\x1b[?1;2c");
                break;
        }
    }

    void Mode(bool priv, int mode, bool on)
    {
        if (!priv)
        {
            if (mode == 4)
                insert = on;
            return;
        }
        switch (mode)
        {
            case 1:
                ApplicationCursor = on;
                break;
            case 7:
                autoWrap = on;
                break;
            case 25:
                CursorVisible = on;
                break;
            case 2004:
                BracketedPaste = on;
                break;
            case 47:
            case 1047:
            case 1049:
                if (on && primary == null)
                {
                    primary = (grid, x, y);
                    grid = Grid(Cols, Rows);
                    Move(0, 0);
                }
                if (!on && primary is { } p)
                {
                    grid = p.Grid;
                    Move(p.X, p.Y);
                    primary = null;
                }
                top = 0;
                bottom = Rows - 1;
                Dirty?.Invoke(0, bottom);
                break;
        }
    }

    static Color Indexed(int n)
    {
        n = Math.Clamp(n, 0, 255);
        if (n < 16)
            return Palette[n];
        if (n >= 232)
        {
            int l = 8 + (n - 232) * 10;
            return Color.FromArgb(l, l, l);
        }
        n -= 16;
        static int Channel(int c) => c == 0 ? 0 : 55 + c * 40;
        return Color.FromArgb(Channel(n / 36), Channel(n / 6 % 6), Channel(n % 6));
    }

    void Style(int[] a)
    {
        for (int i = 0; i < a.Length; i++)
        {
            int v = a[i];
            switch (v)
            {
                case 0:
                    fg = DefaultFore;
                    bg = DefaultBack;
                    inverse = bold = false;
                    break;
                case 1:
                    bold = true;
                    break;
                case 22:
                    bold = false;
                    break;
                case 7:
                    inverse = true;
                    break;
                case 27:
                    inverse = false;
                    break;
                case 39:
                    fg = DefaultFore;
                    break;
                case 49:
                    bg = DefaultBack;
                    break;
                case >= 30 and <= 37:
                    fg = Palette[v - 30];
                    break;
                case >= 40 and <= 47:
                    bg = Palette[v - 40];
                    break;
                case >= 90 and <= 97:
                    fg = Palette[v - 90 + 8];
                    break;
                case >= 100 and <= 107:
                    bg = Palette[v - 100 + 8];
                    break;
                case 38:
                case 48:
                    Color color;
                    if (i + 2 < a.Length && a[i + 1] == 5)
                    {
                        color = Indexed(a[i + 2]);
                        i += 2;
                    }
                    else if (i + 4 < a.Length && a[i + 1] == 2)
                    {
                        color = Color.FromArgb(
                            Math.Min(255, a[i + 2]),
                            Math.Min(255, a[i + 3]),
                            Math.Min(255, a[i + 4])
                        );
                        i += 4;
                    }
                    else
                        break;
                    if (v == 38)
                        fg = color;
                    else
                        bg = color;
                    break;
            }
        }
    }
}
