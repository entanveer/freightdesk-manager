using System.Globalization;
using System.IO.Ports;
using System.Text;

// Serial scale simulator (plan §10.3). Use a com0com virtual pair (e.g. COM20<->COM21: the agent reads
// COM21, the simulator writes COM20) or two USB-serial adapters with a null-modem cable.
//
//   FreightDesk.ScaleSim --port COM20 [--baud 9600] [--format 7E1|8N1] --protocol <name> [--curve <name>]
//
// protocols: fairbanks | toledo | cardinal | condec | weightronix | generic   (continuous output)
//            sma | nci | sics                                                 (answer W\r / SI\r\n requests)
// curves:    parcel (0 → 12.40 lb, settles in ~2 s)   ltl (0 → 1,240 lb by 5 lb, slow forklift settle)
//            motion (never settles)   over (over capacity)
// Keys while running: p = place/remove the load, o = toggle overload, q = quit.
var o = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["port"] = "COM20", ["baud"] = "9600", ["format"] = "8N1", ["protocol"] = "fairbanks", ["curve"] = "parcel", ["hz"] = "10",
};
for (var i = 0; i + 1 < args.Length; i += 2) o[args[i].TrimStart('-')] = args[i + 1];

var format = o["format"].ToUpperInvariant();
using var port = new SerialPort(o["port"], int.Parse(o["baud"], CultureInfo.InvariantCulture),
    format[1] switch { 'E' => Parity.Even, 'O' => Parity.Odd, _ => Parity.None },
    format[0] - '0', format[2] == '2' ? StopBits.Two : StopBits.One)
{ Encoding = Encoding.Latin1, NewLine = "\r" };
port.Open();

var protocol = o["protocol"].ToLowerInvariant();
var curve = o["curve"].ToLowerInvariant();
var (target, decimals, increment) = curve == "ltl" ? (1240m, 0, 5m) : (12.40m, 2, 0.01m);
var loaded = true;
var overload = curve == "over";
var placedAt = DateTime.UtcNow;
var rng = new Random(42);
var polled = protocol is "sma" or "nci" or "sics";
Console.WriteLine($"ScaleSim on {o["port"]} {o["baud"]} {format}, protocol {protocol}, curve {curve}. Keys: p place/remove, o overload, q quit.");

(decimal Value, bool Motion) Sample()
{
    var t = (DateTime.UtcNow - placedAt).TotalSeconds;
    var settle = curve == "ltl" ? 5.0 : 2.0;
    var goal = loaded ? target : 0m;
    if (curve == "motion") return (goal + (decimal)(rng.NextDouble() - 0.5) * 2m, true);
    if (t >= settle) return (goal, false);
    var k = (decimal)(1 - Math.Exp(-3 * t / settle) * Math.Cos(8 * t));
    var v = goal * k + (decimal)(rng.NextDouble() - 0.5) * increment * 4;
    return (Math.Round(v / increment) * increment, true);
}

string Frame()
{
    var (v, motion) = Sample();
    var neg = v < 0;
    var abs = Math.Abs(v);
    var digits = (long)Math.Round(abs * (decimal)Math.Pow(10, decimals));
    var text = abs.ToString("F" + decimals, CultureInfo.InvariantCulture);
    switch (protocol)
    {
        case "fairbanks":
        case "toledo":
        {
            var a = (char)(0x20 | (decimals + 2) | (increment == 5m ? 0x18 : 0x08));
            var b = (char)(0x20 | (neg ? 0x02 : 0) | (overload ? 0x04 : 0) | (motion ? 0x08 : 0));
            var w = protocol == "fairbanks" ? digits.ToString(CultureInfo.InvariantCulture).PadLeft(6) : digits.ToString("D6", CultureInfo.InvariantCulture);
            var tare = protocol == "fairbanks" ? "     0" : "000000";
            return $"\u0002{a}{b} {w}{tare}\r";
        }
        case "cardinal":
            return $"\r{(neg ? '-' : '+')}{text.PadLeft(6, '0')}{(overload ? 'O' : motion ? 'M' : ' ')} lb G  \u0003";
        case "condec":
            return $"\u0002  {text.PadLeft(6)}LG{(motion ? 'M' : ' ')}\r\n";
        case "weightronix":
            return $" G{(motion ? 'm' : ' ')}{text.PadLeft(6)} lb\r\n";
        case "sma":
            return $"\n{(overload ? 'O' : abs == 0 ? 'Z' : neg ? 'U' : ' ')}1G{(motion ? 'M' : ' ')} {(neg ? "-" : "") + text,10}lb \r";
        case "nci":
            var s1 = (char)(0x30 | (motion ? 1 : 0) | (abs == 0 ? 2 : 0));
            var s2 = (char)(0x30 | (overload ? 2 : 0) | (neg ? 1 : 0));
            return $"\n{text.PadLeft(8)}lb\r\n{s1}{s2}\r\u0003";
        case "sics":
            return $"S {(motion ? 'D' : 'S')} {(neg ? "-" : "") + text,10} lb\r\n";
        default:
            return $"{(motion ? "US" : "ST")},GS,{(neg ? '-' : '+')}{text.PadLeft(8, '0')}lb\r\n";
    }
}

using var cts = new CancellationTokenSource();
var rx = new StringBuilder();
port.DataReceived += (_, _) =>
{
    var data = port.ReadExisting();
    if (!polled) return;
    rx.Append(data);
    var s = rx.ToString();
    if (s.Contains("W\r", StringComparison.Ordinal) || s.Contains("SI\r\n", StringComparison.Ordinal) || s.Contains("S\r\n", StringComparison.Ordinal))
    {
        rx.Clear();
        port.Write(Frame());
    }
    if (rx.Length > 64) rx.Clear();
};

var hz = int.Parse(o["hz"], CultureInfo.InvariantCulture);
var sender = Task.Run(async () =>
{
    while (!cts.IsCancellationRequested)
    {
        if (!polled) port.Write(Frame());
        await Task.Delay(1000 / Math.Max(1, hz), cts.Token).ContinueWith(_ => { });
    }
});

while (true)
{
    var key = Console.ReadKey(intercept: true).KeyChar;
    if (key == 'q') break;
    if (key == 'p') { loaded = !loaded; placedAt = DateTime.UtcNow; Console.WriteLine(loaded ? "load placed" : "load removed"); }
    if (key == 'o') { overload = !overload; Console.WriteLine($"overload {(overload ? "on" : "off")}"); }
}
cts.Cancel();
await sender;
