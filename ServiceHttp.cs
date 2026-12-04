using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class ServiceHttp
{
    internal static async Task<string> Post(Uri address, byte[] body, string contentType, string token,
                                           int seconds, CancellationToken cancellation, Func<int,string> error)
    {
        var request = WebRequest.CreateHttp(address);
        request.Method = "POST";
        request.ContentType = contentType;
        request.ContentLength = body.Length;
        request.AllowAutoRedirect = false;
        request.Proxy = address.IsLoopback ? null : WebRequest.GetSystemWebProxy();
        request.UserAgent = "FlyPin/0.26";
        if (!string.IsNullOrEmpty(token)) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        using (timeout.Token.Register(() => request.Abort()))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            try
            {
                using (var upload = await request.GetRequestStreamAsync())
                    await upload.WriteAsync(body, 0, body.Length, timeout.Token);
                using (var response = (HttpWebResponse)await request.GetResponseAsync())
                {
                    if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300)
                        throw new IOException(error((int)response.StatusCode));
                    const int maxResponse = 4 * 1024 * 1024;
                    using (var stream = response.GetResponseStream())
                    using (var data = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int count;
                        while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token)) != 0)
                        {
                            if (data.Length + count > maxResponse) throw new IOException("服务响应超过 4 MB。");
                            data.Write(buffer, 0, count);
                        }
                        return Encoding.UTF8.GetString(data.ToArray());
                    }
                }
            }
            catch (WebException ex)
            {
                timeout.Token.ThrowIfCancellationRequested();
                using (var response = ex.Response as HttpWebResponse)
                {
                    if (response != null) throw new IOException(error((int)response.StatusCode), ex);
                }
                throw new IOException("服务连接失败（" + ex.Status + "）。", ex);
            }
        }
    }
}
