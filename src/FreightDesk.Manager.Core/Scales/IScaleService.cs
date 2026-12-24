using FreightDesk.Manager.Core.V0;

namespace FreightDesk.Manager.Core.Scales;

/// <summary>Result of a <c>read_weight</c>: a reading, or an error code from <see cref="ScaleErrorCodes"/>.</summary>
public readonly record struct ReadWeightResult(string Port, ScaleReading? Reading, string? Error)
{
    public static ReadWeightResult Fail(string port, string code) => new(port, null, code);
}

/// <summary>What the agent offers to the PR 2335 <c>fdpm</c> transport (plan §4.5–§4.6).</summary>
public interface IScaleService
{
    IReadOnlyList<ScaleListEntry> ListScales();

    /// <summary>Answers from cache; never waits on device I/O.</summary>
    ReadWeightResult ReadWeight(string port, SerialLineSettings line);

    /// <summary>Raised (debounced) when the <c>scales</c> list changes; connections that sent <c>scales</c> get a push.</summary>
    event Action? ScalesChanged;
}
