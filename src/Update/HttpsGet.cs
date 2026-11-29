using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Threading;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The only code in the mod that opens an internet connection: the adapter behind IHttpsGet, used by the
    /// self-updater to ask GitHub about releases and to download one.
    ///
    /// Rail contract
    ///   Address   https only, on every hop. Redirects are followed by hand, at most five, each checked the same way.
    ///   Identity  Each request uses a connection of its own and accepts the server's certificate only if the
    ///             system finds nothing wrong with it. (Measured in this game: a request that reuses a connection
    ///             another part of the program opened is not checked at all, and a certificate rule set for the
    ///             whole program by another plugin is ignored once a request brings its own.)
    ///   Limits    Two time limits, both counted from when this object was made: one for each Get (redirects,
    ///             body and the retry included) and one for all Gets together. A request that runs into either is
    ///             aborted, also in the middle of a slow answer. The body may be at most maxBytes.
    ///   Retry     At most once, after two seconds, only for no answer at all or a 5xx answer, and only while
    ///             there is time left for it.
    ///   Failure   Everything else is an HttpsGetException with the HTTP status, or 0 when there was none.
    ///             Nothing else is thrown, whatever the system's network classes throw.
    /// </summary>
    internal sealed class HttpsGet : IHttpsGet
    {
        private const int kMaxHops = 5;
        private const int kMaxWaitMs = 15000; // for the connection, and for each read
        private const int kRetryPauseMs = 2000;
        private readonly Stopwatch mSince = Stopwatch.StartNew();
        private readonly string mUserAgent;
        private readonly int mTotalMs;
        private readonly int mPerGetMs;
        private readonly int mAttempts;

        /// <param name="totalMs">For every Get made through this object together.</param>
        /// <param name="perGetMs">For one Get, its redirects, body and retry included.</param>
        public HttpsGet(string userAgent, int totalMs, int perGetMs, bool retryOnce)
        {
            mUserAgent = userAgent;
            mTotalMs = Math.Max(1000, totalMs);
            mPerGetMs = Math.Max(1000, perGetMs);
            mAttempts = retryOnce ? 2 : 1;
        }

        public byte[] Get(string url, int maxBytes)
        {
            long deadline = Math.Min(mTotalMs, mSince.ElapsedMilliseconds + mPerGetMs); // on mSince's clock
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return GetOnce(url, maxBytes, deadline);
                }
                catch (Failure f) when (f.Transient && attempt < mAttempts && deadline - mSince.ElapsedMilliseconds > kRetryPauseMs + 1000)
                {
                    Thread.Sleep(kRetryPauseMs);
                }
                catch (Failure f)
                {
                    throw new HttpsGetException(f.Message, f.Status, f.TooLarge);
                }
                catch (Exception ex)
                {
                    // Not one of the failures this adapter knows: reported as no answer, and not tried again.
                    throw new HttpsGetException(ex.GetType().Name + ": " + ex.Message, 0);
                }
            }
        }

        private sealed class Failure : Exception
        {
            public readonly int Status;
            public readonly bool Transient;
            public readonly bool TooLarge;

            public Failure(string message, int status, bool transient, bool tooLarge = false) : base(message)
            {
                Status = status;
                Transient = transient;
                TooLarge = tooLarge;
            }
        }

        private byte[] GetOnce(string url, int maxBytes, long deadline)
        {
            try
            {
                // Process-wide, and only ever adds: GitHub needs TLS 1.2, and another plugin may have narrowed the list.
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch (NotSupportedException)
            {
                // the connection attempt below reports what is wrong
            }
            string current = url;
            for (int hop = 0; hop <= kMaxHops; hop++)
            {
                if (current == null || !current.StartsWith("https://", StringComparison.Ordinal))
                {
                    throw new Failure("the address is not https", 0, false);
                }
                int left = (int)(deadline - mSince.ElapsedMilliseconds);
                if (left <= 0)
                {
                    throw new Failure("it took too long", 0, true);
                }
                var request = (HttpWebRequest)WebRequest.Create(current);
                request.Method = "GET";
                request.UserAgent = mUserAgent;
                request.Accept = "*/*";
                request.AllowAutoRedirect = false;
                request.KeepAlive = false;
                request.ConnectionGroupName = "ShipbreakerCoop.Update." + Guid.NewGuid().ToString("N");
                request.Timeout = Math.Min(left, kMaxWaitMs);
                request.ReadWriteTimeout = Math.Min(left, kMaxWaitMs);
                request.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => errors == SslPolicyErrors.None;
                using (new Timer(state => Abort(request), null, left, Timeout.Infinite))
                {
                    HttpWebResponse response;
                    try
                    {
                        response = (HttpWebResponse)request.GetResponse();
                    }
                    catch (WebException ex)
                    {
                        var refused = ex.Response as HttpWebResponse;
                        if (refused != null)
                        {
                            int code = (int)refused.StatusCode;
                            refused.Close();
                            throw new Failure("the server answered " + code, code, code >= 500);
                        }
                        bool identity = ex.Status == WebExceptionStatus.TrustFailure || ex.Status == WebExceptionStatus.SecureChannelFailure;
                        throw new Failure(identity ? "the server's identity could not be confirmed" : "no answer (" + ex.Status + ")", 0, !identity);
                    }
                    using (response)
                    {
                        int status = (int)response.StatusCode;
                        if (status >= 300 && status < 400)
                        {
                            string location = response.Headers["Location"];
                            if (string.IsNullOrEmpty(location) || !Uri.TryCreate(new Uri(current), location, out Uri next))
                            {
                                throw new Failure("a redirect without a usable address", status, false);
                            }
                            current = next.AbsoluteUri;
                            continue;
                        }
                        if (status != 200)
                        {
                            throw new Failure("the server answered " + status, status, status >= 500);
                        }
                        try
                        {
                            using (Stream body = response.GetResponseStream())
                            using (var bytes = new MemoryStream())
                            {
                                var buffer = new byte[64 * 1024];
                                while (true)
                                {
                                    int n = body.Read(buffer, 0, buffer.Length);
                                    if (n <= 0)
                                    {
                                        return bytes.ToArray();
                                    }
                                    if (bytes.Length + n > maxBytes)
                                    {
                                        throw new Failure("the answer is larger than expected", 0, false, true);
                                    }
                                    if (mSince.ElapsedMilliseconds > deadline)
                                    {
                                        throw new Failure("it took too long", 0, true);
                                    }
                                    bytes.Write(buffer, 0, n);
                                }
                            }
                        }
                        catch (Exception ex) when (ex is IOException || ex is WebException || ex is ObjectDisposedException)
                        {
                            throw new Failure(mSince.ElapsedMilliseconds >= deadline ? "it took too long" : "the answer was cut off (" + ex.Message + ")", 0, true);
                        }
                    }
                }
            }
            throw new Failure("too many redirects", 0, false);
        }

        private static void Abort(HttpWebRequest request)
        {
            try
            {
                request.Abort();
            }
            catch (Exception)
            {
                // the request is over one way or another
            }
        }
    }
}
