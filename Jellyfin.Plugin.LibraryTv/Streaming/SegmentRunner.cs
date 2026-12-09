using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LibraryTv.Streaming;

/// <summary>
/// Runs one ffmpeg process and pipes its stdout into a stream.
/// </summary>
public static class SegmentRunner
{
    /// <summary>Runs ffmpeg until it exits, copying its output.</summary>
    /// <param name="ffmpegPath">ffmpeg executable.</param>
    /// <param name="arguments">Arguments.</param>
    /// <param name="output">Where the MPEG-TS goes.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="cancellationToken">Cancelled when the viewer goes away.</param>
    /// <returns>True if ffmpeg exited cleanly.</returns>
    public static async Task<bool> RunAsync(
        string ffmpegPath,
        IReadOnlyList<string> arguments,
        Stream output,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        logger.LogDebug("Library TV: {Ffmpeg} {Args}", ffmpegPath, string.Join(' ', arguments));
        process.Start();

        // Drain stderr so ffmpeg never blocks on a full pipe.
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(output, 128 * 1024, cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Already gone.
                }
            }
        }

        var errors = (await stderr.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0)
        {
            logger.LogWarning("Library TV: ffmpeg exited with code {Code}: {Errors}", process.ExitCode, errors);
            return false;
        }

        if (errors.Length > 0)
        {
            logger.LogDebug("Library TV: ffmpeg reported: {Errors}", errors);
        }

        return true;
    }
}
