using System;
using System.Diagnostics;

namespace Jellyfin.Plugin.LibraryTv.Streaming;

/// <summary>
/// Tracks where each segment goes on a connection's output timeline.
/// </summary>
/// <remarks>
/// Each ffmpeg segment starts its timestamps at <c>-output_ts_offset</c>. Using the wall clock
/// alone is not enough: <c>-re</c> sends an initial burst (up to ~0.5s) ahead of real time, so a
/// segment can finish before the wall clock reaches its last timestamp. Starting the next segment
/// at the wall clock would then overlap timestamps. This keeps the timeline strictly forward.
/// </remarks>
public sealed class StreamTimeline
{
    /// <summary>Upper bound on how far ahead of real time ffmpeg can deliver a segment.</summary>
    public static readonly TimeSpan MaxReadAhead = TimeSpan.FromSeconds(1);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _end;
    private TimeSpan _segmentStartWall;
    private TimeSpan _segmentOffset;

    /// <summary>Gets the offset for the segment about to start, and starts timing it.</summary>
    /// <returns>The output timestamp offset.</returns>
    public TimeSpan BeginSegment()
    {
        _segmentStartWall = _clock.Elapsed;
        _segmentOffset = _segmentStartWall > _end ? _segmentStartWall : _end;
        return _segmentOffset;
    }

    /// <summary>Records that the current segment has finished.</summary>
    /// <param name="plannedDuration">The duration the segment was asked to play.</param>
    public void EndSegment(TimeSpan plannedDuration)
    {
        // Content written can't exceed what was asked for, nor run more than the
        // read-ahead past the real time spent writing it.
        var wall = _clock.Elapsed - _segmentStartWall;
        var written = wall + MaxReadAhead < plannedDuration ? wall + MaxReadAhead : plannedDuration;
        _end = _segmentOffset + written;
    }
}
