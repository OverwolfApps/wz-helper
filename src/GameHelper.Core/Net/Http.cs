using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace GameHelper.Core.Net
{
    /// <summary>
    /// One shared HttpClient for the helper's few downloads (public IP, GeoLite2, tessdata).
    /// Synchronous wrappers because the callers run on worker/startup threads.
    /// </summary>
    internal static class Http
    {
        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            // The console host (built for 4.8) lets the OS pick TLS versions. A host process built
            // for an older framework (the Overwolf plugin runs inside one) may still default to
            // SSL3/TLS1.0, which GitHub refuses: only then add TLS 1.2, never pin or downgrade.
            if (System.Net.ServicePointManager.SecurityProtocol != System.Net.SecurityProtocolType.SystemDefault)
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            return new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        }

        /// <summary>GETs <paramref name="url"/> as a string.</summary>
        public static string GetString(string url) =>
            Task.Run(() => Client.GetStringAsync(url)).GetAwaiter().GetResult();

        /// <summary>Downloads <paramref name="url"/> to <paramref name="path"/> (overwritten).</summary>
        public static void DownloadFile(string url, string path) =>
            Task.Run(async () =>
            {
                using (var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using (var src = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                        await src.CopyToAsync(dst).ConfigureAwait(false);
                }
            }).GetAwaiter().GetResult();
    }
}
