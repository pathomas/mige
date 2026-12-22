namespace Mige.Core;

/// <summary>
/// Extra information about the source being decoded. <see cref="SourcePath"/>
/// is the full path of the input file when known, so a decoder can look for
/// companion files (for example a sidecar) next to it.
/// </summary>
public sealed record DecodeContext(string? SourcePath = null);
