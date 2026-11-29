using System;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The one way the mod reaches the internet: fetch what an https address answers. The updater depends on this
    /// port only; the adapter (HttpsGet) is the only file that uses the system's network classes, and the tests use
    /// a fake.
    ///
    /// Contract: returns the whole answer, at most maxBytes long. Anything else (no connection, a time-out, a
    /// certificate that does not check out, an answer that is not "200 OK", too many bytes) throws HttpsGetException,
    /// and nothing else is ever thrown.
    /// </summary>
    internal interface IHttpsGet
    {
        byte[] Get(string url, int maxBytes);
    }

    internal sealed class HttpsGetException : Exception
    {
        /// <summary>The HTTP status the server answered with, or 0 when no usable answer came back at all.</summary>
        public int Status { get; }

        /// <summary>True when the answer was longer than the caller allowed. That says something about the answer, not about the connection.</summary>
        public bool TooLarge { get; }

        public HttpsGetException(string message, int status, bool tooLarge = false) : base(message)
        {
            Status = status;
            TooLarge = tooLarge;
        }
    }
}
