using System;
using System.Net;
using System.Net.Http;

namespace Knossos.NET.Classes.Tasks
{
    internal static class TaskError
    {
        internal static string Describe(Exception error) => error switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "The server denied access. Check your permissions or try again with a fresh download link.",
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "The requested file was not found on the server.",
            HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError and { } status } => $"The server could not complete the request (HTTP {(int)status}). Try again later.",
            HttpRequestException { StatusCode: { } status } => $"The server returned HTTP {(int)status}.",
            HttpIOException => "The server interrupted the download before the file was complete.",
            HttpRequestException => "Could not connect to the download or upload server. Check your connection and try again.",
            TimeoutException or OperationCanceledException { InnerException: TimeoutException } => "The operation timed out. Try again.",
            OperationCanceledException => "The operation was interrupted before it finished. Try again.",
            _ => error.Message
        };
    }
}
