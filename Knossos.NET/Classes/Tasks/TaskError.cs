using System;
using System.Net.Http;

namespace Knossos.NET.Classes.Tasks
{
    internal static class TaskError
    {
        internal static string Describe(Exception error) => error switch
        {
            HttpRequestException { StatusCode: { } status } => $"The server returned HTTP {(int)status} ({status}).",
            HttpIOException => "The server interrupted the download before the file was complete.",
            HttpRequestException => "Could not connect to the download or upload server. Check your connection and try again.",
            OperationCanceledException => "The operation timed out or was interrupted. Try again.",
            _ => error.Message
        };
    }
}
