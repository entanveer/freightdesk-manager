namespace FreightDesk.Manager.Scales.Parsing;

/// <summary>
/// Tries several parsers in order and locks onto the first one that matches, so a stream is
/// read with one format. The lock is released after <see cref="UnlockAfter"/> consecutive
/// frames the locked parser cannot read (e.g. the indicator was reconfigured).
/// </summary>
public sealed class CompositeParser : IFrameParser
{
    public const int UnlockAfter = 10;

    private readonly IFrameParser[] _parsers;
    private IFrameParser? _locked;
    private int _misses;

    public CompositeParser(string name, params IFrameParser[] parsers)
    {
        Name = name;
        _parsers = parsers;
    }

    public string Name { get; }

    /// <summary>The parser currently in use, if one has matched.</summary>
    public IFrameParser? Locked => _locked;

    public ParseResult Parse(string frame)
    {
        if (_locked is not null)
        {
            var r = _locked.Parse(frame);
            if (r.IsMatch)
            {
                _misses = 0;
                return r;
            }
            if (++_misses < UnlockAfter) return r;
            _locked = null;
            _misses = 0;
        }

        foreach (var p in _parsers)
        {
            var r = p.Parse(frame);
            if (r.Kind is ParseKind.Reading or ParseKind.Pending)
            {
                _locked = p;
                _misses = 0;
                return r;
            }
            if (r.Kind == ParseKind.Ignored) return r;
        }
        return ParseResult.NoMatch;
    }

    public void Reset()
    {
        foreach (var p in _parsers) p.Reset();
        _locked = null;
        _misses = 0;
    }
}
