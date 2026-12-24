using System.Globalization;
using System.IO.Ports;
using System.Text;

namespace FreightDesk.ScaleSimulator;

internal static class Program
{
    [STAThread]
    // Usage: FreightDesk.ScaleSimulator [--port COM20] [--protocol 0-7] [--weight 12.40] [--no-open]
    // The port opens automatically on start, so the app sees data without an extra click.
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var form = new SimulatorForm(Arg("--port"), int.TryParse(Arg("--protocol"), out var p) ? p : null,
            decimal.TryParse(Arg("--weight"), NumberStyles.Number, CultureInfo.InvariantCulture, out var w) ? w : null,
            autoOpen: !args.Contains("--no-open"));
        Application.Run(form);
    }
}

/// <summary>
/// Serial scale simulator. Writes on one end of a com0com pair (default COM20); FreightDesk Manager reads the
/// other end (COM21, "FreightDesk Virtual Scale"). Protocols match the agent's serial presets.
/// </summary>
internal sealed class SimulatorForm : Form
{
    private static readonly string[] Protocols =
    [
        "Fairbanks / Toledo continuous (STX status frame)",
        "Cardinal continuous",
        "Condec continuous",
        "Weightronix continuous",
        "Generic continuous (ST,GS,+00012.40lb)",
        "NCI poll (answers W<CR>)",
        "SMA poll (answers W<CR>)",
        "Mettler Toledo SICS (answers SI / S)",
    ];

    private readonly ComboBox _port = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 110 };
    private readonly ComboBox _baud = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly ComboBox _format = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
    private readonly ComboBox _protocol = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Button _connect = new() { Text = "Open port", AutoSize = true };
    private readonly NumericUpDown _weight = new() { DecimalPlaces = 2, Maximum = 99999, Increment = 0.1m, Width = 110, Value = 12.40m };
    private readonly TrackBar _slider = new() { Minimum = 0, Maximum = 2000, TickFrequency = 100, Width = 420, Value = 124 };
    private readonly ComboBox _unit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 60 };
    private readonly CheckBox _motion = new() { Text = "In motion (unstable)", AutoSize = true };
    private readonly CheckBox _overload = new() { Text = "Overload / over capacity", AutoSize = true };
    private readonly CheckBox _negative = new() { Text = "Under zero (negative)", AutoSize = true };
    private readonly NumericUpDown _hz = new() { Minimum = 1, Maximum = 20, Value = 10, Width = 50 };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
    private readonly Label _state = new() { AutoSize = true, ForeColor = Color.Gray, Text = "Port closed" };
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly StringBuilder _rx = new();
    private SerialPort? _serial;
    private long _sent;

    public SimulatorForm(string? port = null, int? protocol = null, decimal? weight = null, bool autoOpen = true)
    {
        Text = "FreightDesk Scale Simulator";
        ClientSize = new Size(720, 520);
        MinimumSize = new Size(640, 460);
        StartPosition = FormStartPosition.CenterScreen;

        _port.Items.AddRange(SerialPort.GetPortNames().OrderBy(p => p).Cast<object>().ToArray());
        _port.Text = _port.Items.Contains("COM20") ? "COM20" : (_port.Items.Count > 0 ? (string)_port.Items[0]! : "COM20");
        _baud.Items.AddRange(["1200", "2400", "4800", "9600", "19200", "38400"]);
        _baud.SelectedItem = "9600";
        _format.Items.AddRange(["8N1", "7E1", "7O1", "8N2"]);
        _format.SelectedItem = "8N1";
        _protocol.Items.AddRange(Protocols);
        // Generic continuous by default: FreightDesk Manager auto-detects it without any configuration.
        _protocol.SelectedIndex = protocol is >= 0 and < 8 ? protocol.Value : 4;
        if (port is not null) _port.Text = port;
        if (weight is not null) _weight.Value = Math.Min(_weight.Maximum, weight.Value);
        _unit.Items.AddRange(["lb", "kg", "oz"]);
        _unit.SelectedIndex = 0;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(Row(L("Port:"), _port, L("Baud:"), _baud, L("Format:"), _format, _connect, _state), 0, 0);
        root.Controls.Add(Row(L("Protocol:"), _protocol, L("Frames/s:"), _hz), 0, 1);
        root.Controls.Add(Row(L("Weight:"), _weight, _unit, _slider), 0, 2);
        root.Controls.Add(Row(_motion, _overload, _negative,
            Btn("Zero", () => SetWeight(0)), Btn("Parcel 12.40", () => SetWeight(12.40m)), Btn("LTL 1240", () => SetWeight(1240m)),
            Btn("Simulate placing", Settle)), 0, 3);
        root.Controls.Add(_log, 0, 4);
        Controls.Add(root);

        _connect.Click += (_, _) => Toggle();
        _weight.ValueChanged += (_, _) => { var v = (int)Math.Min(_slider.Maximum, Math.Round(_weight.Value * 10)); if (_slider.Value != v) _slider.Value = v; };
        _slider.Scroll += (_, _) => _weight.Value = _slider.Value / 10m;
        _hz.ValueChanged += (_, _) => _timer.Interval = 1000 / (int)_hz.Value;
        _timer.Interval = 100;
        _timer.Tick += (_, _) => SendContinuous();
        FormClosing += (_, _) => Close(_serial);
        if (autoOpen) Shown += (_, _) => { if (SerialPort.GetPortNames().Contains(_port.Text.Trim(), StringComparer.OrdinalIgnoreCase)) Toggle(); };
        Log("Use a com0com pair: the simulator opens COM20, FreightDesk Manager reads COM21 (\"FreightDesk Virtual Scale\").");
    }

    private static Label L(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(3, 7, 0, 0) };

    private static Button Btn(string t, Action a)
    {
        var b = new Button { Text = t, AutoSize = true };
        b.Click += (_, _) => a();
        return b;
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        p.Controls.AddRange(controls);
        return p;
    }

    private void SetWeight(decimal v)
    {
        _weight.Value = Math.Min(_weight.Maximum, v);
        _motion.Checked = false;
        _overload.Checked = false;
        _negative.Checked = false;
    }

    private async void Settle()
    {
        var target = _weight.Value;
        _motion.Checked = true;
        var rng = new Random();
        for (var i = 0; i < 15; i++)
        {
            _weight.Value = Math.Max(0, Math.Round(target * (decimal)(1 - Math.Exp(-i / 4.0) * Math.Cos(i)) + (decimal)(rng.NextDouble() - 0.5) * 0.2m, 2));
            await Task.Delay(130);
        }
        _weight.Value = target;
        _motion.Checked = false;
    }

    private bool Polled => _protocol.SelectedIndex >= 5;

    private void Toggle()
    {
        if (_serial is not null)
        {
            Close(_serial);
            _serial = null;
            _timer.Stop();
            _connect.Text = "Open port";
            _state.Text = "Port closed";
            _state.ForeColor = Color.Gray;
            return;
        }
        var f = (string)_format.SelectedItem!;
        try
        {
            var sp = new SerialPort(_port.Text.Trim(), int.Parse((string)_baud.SelectedItem!, CultureInfo.InvariantCulture),
                f[1] switch { 'E' => Parity.Even, 'O' => Parity.Odd, _ => Parity.None }, f[0] - '0', f[2] == '2' ? StopBits.Two : StopBits.One)
            { Encoding = Encoding.Latin1, WriteTimeout = 500 };
            sp.DataReceived += OnData;
            sp.Open();
            _serial = sp;
            _timer.Start();
            _connect.Text = "Close port";
            _state.Text = $"Open: {sp.PortName} {sp.BaudRate} {f}";
            _state.ForeColor = Color.Green;
            Log($"Opened {sp.PortName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open {_port.Text}: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void Close(SerialPort? sp)
    {
        try { sp?.Close(); sp?.Dispose(); } catch (IOException) { }
    }

    private void SendContinuous()
    {
        if (_serial is null || Polled) return;
        Write(Frame());
    }

    private void OnData(object? sender, SerialDataReceivedEventArgs e)
    {
        var sp = _serial;
        if (sp is null) return;
        string data;
        try { data = sp.ReadExisting(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { return; }
        BeginInvoke(() =>
        {
            _rx.Append(data);
            var s = _rx.ToString();
            if (s.Contains("W\r", StringComparison.Ordinal) || s.Contains("SI\r\n", StringComparison.Ordinal) || s.Contains("S\r\n", StringComparison.Ordinal) || s.Contains("SI\r", StringComparison.Ordinal))
            {
                _rx.Clear();
                Write(Frame());
                Log("poll " + Escape(s) + " -> " + Escape(Frame()));
            }
            if (_rx.Length > 64) _rx.Clear();
        });
    }

    private void Write(string frame)
    {
        try
        {
            _serial?.Write(frame);
            if (++_sent % 50 == 1 && !Polled) Log("sent " + Escape(frame));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            Log("write failed: " + ex.Message);
        }
    }

    /// <summary>Builds one frame in the selected protocol from the current UI state.</summary>
    internal string Frame()
    {
        var unit = (string)_unit.SelectedItem!;
        var v = _weight.Value;
        var neg = _negative.Checked;
        var motion = _motion.Checked;
        var overload = _overload.Checked;
        var decimals = v >= 1000 ? 0 : 2;
        var text = v.ToString("F" + decimals, CultureInfo.InvariantCulture);
        var digits = (long)Math.Round(v * (decimal)Math.Pow(10, decimals));
        switch (_protocol.SelectedIndex)
        {
            case 0:
            {
                var a = (char)(0x20 | (decimals + 2) | (decimals == 0 ? 0x18 : 0x08));
                var b = (char)(0x20 | (neg ? 0x02 : 0) | (overload ? 0x04 : 0) | (motion ? 0x08 : 0) | (unit == "kg" ? 0x10 : 0));
                return $"\u0002{a}{b} {digits.ToString(CultureInfo.InvariantCulture).PadLeft(6)}     0\r";
            }
            case 1: return $"\r{(neg ? '-' : '+')}{text.PadLeft(6, '0')}{(overload ? 'O' : motion ? 'M' : ' ')} {unit} G  \u0003";
            case 2: return $"\u0002  {text.PadLeft(6)}{(unit == "kg" ? 'K' : 'L')}G{(motion ? 'M' : ' ')}\r\n";
            case 3: return $" G{(motion ? 'm' : ' ')}{text.PadLeft(6)} {unit}\r\n";
            case 4: return $"{(overload ? "OL" : motion ? "US" : "ST")},GS,{(neg ? '-' : '+')}{text.PadLeft(8, '0')}{unit}\r\n";
            case 5:
            {
                var s1 = (char)(0x30 | (motion ? 1 : 0) | (v == 0 ? 2 : 0));
                var s2 = (char)(0x30 | (overload ? 2 : 0) | (neg ? 1 : 0));
                return $"\n{text.PadLeft(8)}{unit}\r\n{s1}{s2}\r\u0003";
            }
            case 6: return $"\n{(overload ? 'O' : v == 0 ? 'Z' : neg ? 'U' : ' ')}1G{(motion ? 'M' : ' ')} {(neg ? "-" : "") + text,10}{unit} \r";
            default: return overload ? "S +\r\n" : $"S {(motion ? 'D' : 'S')} {(neg ? "-" : "") + text,10} {unit}\r\n";
        }
    }

    private static string Escape(string s) => s.Replace("\r", "<CR>", StringComparison.Ordinal).Replace("\n", "<LF>", StringComparison.Ordinal)
        .Replace("\u0002", "<STX>", StringComparison.Ordinal).Replace("\u0003", "<ETX>", StringComparison.Ordinal);

    private void Log(string line)
    {
        _log.AppendText($"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}");
        if (_log.TextLength > 50000) _log.Text = _log.Text[^20000..];
    }
}
