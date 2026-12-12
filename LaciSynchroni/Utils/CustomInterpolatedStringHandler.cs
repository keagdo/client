using LaciSynchroni.Services;
using System.Runtime.CompilerServices;
using System.Text;

namespace LaciSynchroni.Utils;

[InterpolatedStringHandler]
public readonly ref struct CustomInterpolatedStringHandler
{
    readonly StringBuilder? _logMessageStringbuilder;

    // With perf logging off (the default) the label is never built: no StringBuilder, no formatting of its parts.
    public CustomInterpolatedStringHandler(int literalLength, int formattedCount, PerformanceCollectorService collector, out bool shouldAppend)
    {
        shouldAppend = collector.IsEnabled;
        _logMessageStringbuilder = shouldAppend ? new StringBuilder(literalLength) : null;
    }

    public void AppendLiteral(string s)
    {
        _logMessageStringbuilder!.Append(s);
    }

    public void AppendFormatted<T>(T t)
    {
        _logMessageStringbuilder!.Append(t);
    }

    public string BuildMessage() => _logMessageStringbuilder?.ToString() ?? string.Empty;
}