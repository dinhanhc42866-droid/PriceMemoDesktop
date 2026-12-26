using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

partial class PriceMemoLive {
 const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
 const string BrowserAccept = "text/html,application/xhtml+xml,application/xml;q=0.9,application/json;q=0.9,*/*;q=0.8";
 const string ApiAccept = "application/json,text/plain,*/*;q=0.8";
 const string BrowserAcceptLanguage = "zh-CN,zh;q=0.9,en;q=0.8";
 const int MaxSafeRedirects = 5;

 static HttpClient CreateHttpClient(bool useProxy, int timeoutSeconds) {
  var handler = new HttpClientHandler {
   UseProxy = useProxy,
   AllowAutoRedirect = false,
   AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
  };
  return new HttpClient(handler) {
   Timeout = TimeSpan.FromSeconds(timeoutSeconds),
   MaxResponseContentBufferSize = 8000000
  };
 }

 readonly HttpClient directFeeds = CreateHttpClient(false, 14);

 internal static bool IsSafeHttpsUri(Uri u) {
  if (u == null || !u.IsAbsoluteUri) return false;
  if (!string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
  if (u.IsLoopback || !string.IsNullOrEmpty(u.UserInfo)) return false;
  string host = u.Host ?? "";
  if (host.Length == 0 || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return false;
  string parseHost = (host.Length >= 2 && host[0] == '[' && host[host.Length - 1] == ']')
   ? host.Substring(1, host.Length - 2)
   : host;
  int zoneIdx = parseHost.IndexOf('%');
  if (zoneIdx >= 0) parseHost = parseHost.Substring(0, zoneIdx);
  IPAddress ip;
  if (IPAddress.TryParse(parseHost, out ip)) {
   if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
   if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip)) return false;
   byte[] bytes = ip.GetAddressBytes();
   if (bytes.Length == 4) {
    if (bytes[0] == 0 || bytes[0] == 10 || bytes[0] == 127) return false;
    if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return false;
    if (bytes[0] == 169 && bytes[1] == 254) return false;
    if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
    if (bytes[0] == 192 && bytes[1] == 168) return false;
   } else if (bytes.Length == 16) {
    if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (bytes[0] & 0xFE) == 0xFC) return false;
   }
  }
  return true;
 }

 static bool IsRedirectStatus(HttpStatusCode statusCode) {
  int code = (int)statusCode;
  return code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
 }

 internal static bool IsTransientTransportError(Exception ex) {
  if (ex == null) return false;
  var agg = ex as AggregateException;
  if (agg != null) {
   foreach (var inner in agg.InnerExceptions) {
    if (IsTransientTransportError(inner)) return true;
   }
  }
  for (Exception cur = ex; cur != null; cur = cur.InnerException) {
   if (cur is HttpRequestException
    || cur is TaskCanceledException
    || cur is OperationCanceledException
    || cur is IOException
    || cur is WebException
    || cur is SocketException
    || cur is AuthenticationException
    || cur is ObjectDisposedException) {
    return true;
   }
  }
  return false;
 }

 static Task<HttpResponseMessage> SendWithSafeRedirectsAsync(HttpClient client, string url, string etag, string accept) {
  return SendWithSafeRedirectsAsync(client, url, etag, accept, CancellationToken.None);
 }

 internal static async Task<HttpResponseMessage> SendWithSafeRedirectsAsync(HttpClient client, string url, string etag, string accept, CancellationToken cancellationToken) {
  Uri currentUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out currentUri) || !IsSafeHttpsUri(currentUri)) {
   throw new InvalidOperationException("Blocked unsafe request URI");
  }
  for (int hop = 0; hop <= MaxSafeRedirects; hop++) {
   using (var req = new HttpRequestMessage(HttpMethod.Get, currentUri)) {
    req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
    req.Headers.TryAddWithoutValidation("Accept", accept ?? BrowserAccept);
    req.Headers.TryAddWithoutValidation("Accept-Language", BrowserAcceptLanguage);
    if (hop == 0 && !string.IsNullOrEmpty(etag)) {
     req.Headers.TryAddWithoutValidation("If-None-Match", etag);
    }
    var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken);
    try {
     if (!IsRedirectStatus(resp.StatusCode) || hop == MaxSafeRedirects) {
      return resp;
     }
     Uri location = resp.Headers.Location;
     if (location == null) {
      System.Collections.Generic.IEnumerable<string> values;
      if (resp.Headers.TryGetValues("Location", out values)) {
       foreach (string v in values) {
        if (!string.IsNullOrWhiteSpace(v)) {
         Uri.TryCreate(v.Trim(), UriKind.RelativeOrAbsolute, out location);
         break;
        }
       }
      }
     }
     if (location == null) {
      return resp;
     }
     Uri nextUri;
     if (!Uri.TryCreate(currentUri, location, out nextUri)) {
      return resp;
     }
     if (!IsSafeHttpsUri(nextUri)) {
      throw new InvalidOperationException("Blocked unsafe redirect URI");
     }
     resp.Dispose();
     currentUri = nextUri;
    } catch (Exception) {
     resp.Dispose();
     throw;
    }
   }
  }
  throw new HttpRequestException("Too many redirects");
 }

 async Task<HttpResponseMessage> FetchPublic(string url, string etag) {
  Exception lastError = null;
  var clients = new[] { directFeeds, rssHttp };
  for (int i = 0; i < clients.Length; i++) {
   var client = clients[i];
   bool isLast = (i == clients.Length - 1);
   try {
    return await SendWithSafeRedirectsAsync(client, url, etag, BrowserAccept);
   } catch (Exception ex) {
    lastError = ex;
    if (isLast || IsDisposed || !IsTransientTransportError(ex)) {
     throw;
    }
   }
  }
  throw lastError ?? new HttpRequestException("FetchPublic failed");
 }

 async Task<string> FetchHttpStringAsync(string url) {
  Exception lastError = null;
  var clients = new[] { http, directFeeds };
  for (int i = 0; i < clients.Length; i++) {
   var client = clients[i];
   bool isLast = (i == clients.Length - 1);
   try {
    using (var resp = await SendWithSafeRedirectsAsync(client, url, null, ApiAccept)) {
     resp.EnsureSuccessStatusCode();
     return await resp.Content.ReadAsStringAsync();
    }
   } catch (Exception ex) {
    lastError = ex;
    if (isLast || IsDisposed || !IsTransientTransportError(ex)) {
     throw;
    }
   }
  }
  throw lastError ?? new HttpRequestException("FetchHttpStringAsync failed");
 }

 async Task<string> FetchOrigin(string suffix) {
  using (var response = await FetchPublic("https://openorigin.link/feed.xml" + suffix, null)) {
   response.EnsureSuccessStatusCode();
   return await response.Content.ReadAsStringAsync();
  }
 }
}
