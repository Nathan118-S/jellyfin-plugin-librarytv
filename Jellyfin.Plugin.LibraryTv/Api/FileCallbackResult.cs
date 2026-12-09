using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LibraryTv.Api;

/// <summary>
/// Streams a response produced by a callback, so large guides are never built in memory as a string.
/// </summary>
public sealed class FileCallbackResult : IActionResult
{
    private readonly string _contentType;
    private readonly Func<Stream, Task> _callback;

    /// <summary>Initializes a new instance of the <see cref="FileCallbackResult"/> class.</summary>
    /// <param name="contentType">Content type.</param>
    /// <param name="callback">Writes the body.</param>
    public FileCallbackResult(string contentType, Func<Stream, Task> callback)
    {
        _contentType = contentType;
        _callback = callback;
    }

    /// <inheritdoc />
    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        response.ContentType = _contentType;

        // XmlWriter writes synchronously; buffer to a temp stream, then copy asynchronously,
        // because Kestrel disallows synchronous writes to the response body.
        await using var buffer = new FileStream(
            Path.GetTempFileName(),
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        await _callback(buffer).ConfigureAwait(false);
        buffer.Position = 0;
        response.ContentLength = buffer.Length;
        await buffer.CopyToAsync(response.Body, context.HttpContext.RequestAborted).ConfigureAwait(false);
    }
}
