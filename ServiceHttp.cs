using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class ServiceHttp
{
    // Read complete SSE records, including UTF-8 characters split across network packets.
    static async Task ReadEvents(Stream stream,Action<string> receive,int limit,CancellationToken cancel)
    {
        var bytes=new byte[8192];
        bool afterCR=false;
        var line=new MemoryStream();
        var data=new StringBuilder();
        using(line)
        {
            while(true)
            {
                int count=await stream.ReadAsync(bytes,0,bytes.Length,cancel);
                limit-=count;
                if(limit<0) throw new IOException("服务响应超过 4 MB。");
                for(int i=0;i<Math.Max(1,count);i++)
                {
                    bool skip=count!=0 && afterCR && bytes[i]==10;
                    afterCR=count!=0 && bytes[i]==13;
                    if(skip) continue;
                    if(count!=0 && bytes[i]!=10 && bytes[i]!=13)
                    {
                        line.WriteByte(bytes[i]);
                        continue;
                    }
                    var field=Encoding.UTF8.GetString(line.GetBuffer(),0,(int)line.Length);
                    line.SetLength(0);
                    if(field.StartsWith("data:",StringComparison.Ordinal))
                    {
                        var value=field.Substring(5).TrimStart();
                        if(value=="[DONE]") { receive(value); return; }
                        if(data.Length!=0) data.Append('\n');
                        data.Append(value);
                    }
                    if((field.Length==0 || count==0) && data.Length!=0)
                    {
                        receive(data.ToString());
                        data.Clear();
                    }
                }
                if(count==0) return;
            }
        }
    }

    internal static async Task<string> Post(Uri address, byte[] body, string contentType, string token,
                                           int seconds, CancellationToken cancellation, Func<int,string> error,
                                           Action<string> onEvent = null)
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
                        if (onEvent!=null && response.ContentType.StartsWith("text/event-stream",StringComparison.OrdinalIgnoreCase))
                        {
                            await ReadEvents(stream,onEvent,maxResponse,timeout.Token);
                            return null;
                        }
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
            catch (IOException)
            {
                timeout.Token.ThrowIfCancellationRequested();
                throw;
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
