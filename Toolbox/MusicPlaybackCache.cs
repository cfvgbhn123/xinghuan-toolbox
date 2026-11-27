using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;
internal sealed class CacheReceipt
{
    public string Key { get; set; } = "";
    public long Total { get; set; }
    public long Prefix { get; set; }
    public string Fingerprint { get; set; } = "";
    public string Validator { get; set; } = "";
    public string Mime { get; set; } = "audio/mpeg";
    public string Extension { get; set; } = ".mp3";
}
// The media engine consumes this loopback stream. Only bytes delivered on that playback
// path are committed. No platform download endpoint, sound-card capture or transcoding.
internal sealed class MusicPlaybackCache : IDisposable
{
    readonly HttpClient http;
    readonly string stem;
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly string token = Guid.NewGuid().ToString("N");
    CacheReceipt receipt = new();
    string remote = "";
    bool ranges, disposed;
    public string? Error { get; private set; }
    public DateTime LastProgress { get; private set; } = DateTime.UtcNow;
    public long Received { get { lock(gate)return receipt.Prefix; } }
    public long Total { get { lock(gate)return receipt.Total; } }
    public bool Complete { get { lock(gate)return receipt.Total>0 && receipt.Prefix==receipt.Total && File.Exists(FinalPath); } }
    public string FinalPath => stem + receipt.Extension;
    string Part => stem + ".part";
    string Manifest => stem + ".json";
    public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{token}/audio{receipt.Extension}";
    public static string Stem(string folder,string key) => Path.Combine(folder,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant());
    public MusicPlaybackCache(string folder,string key,HttpMessageHandler? handler=null)
    {
        Directory.CreateDirectory(folder);stem=Stem(folder,key);
        http=handler==null?new(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(15)}):new(handler);
        http.Timeout=TimeSpan.FromSeconds(30);http.DefaultRequestHeaders.UserAgent.ParseAdd("OrbitToolbox/1.1");
        foreach(var path in new[]{Manifest,Manifest+".bak"})try { var saved=JsonSerializer.Deserialize<CacheReceipt>(File.ReadAllText(path));if(saved?.Key==key && saved.Prefix>=0 && saved.Total>=saved.Prefix){receipt=saved;break;} }catch { }
        receipt.Key=key;
        if(!new[]{".mp3",".m4a",".flac",".wav",".ogg",".aac"}.Contains(receipt.Extension)){receipt=new(){Key=key};}
        // A checkpoint can never claim bytes which did not reach durable storage.
        if(!File.Exists(FinalPath) || new FileInfo(FinalPath).Length!=receipt.Total)
            receipt.Prefix=File.Exists(Part)?Math.Min(receipt.Prefix,new FileInfo(Part).Length):0;
    }
    public static string? FindCompleted(string folder,string key)
    {
        string stem=Stem(folder,key);
        try { var r=JsonSerializer.Deserialize<CacheReceipt>(File.ReadAllText(stem+".json"));if(r?.Key!=key || r.Total<=0 || r.Prefix!=r.Total || !new[]{".mp3",".m4a",".flac",".wav",".ogg",".aac"}.Contains(r.Extension))return null;string path=stem+r.Extension;return File.Exists(path)&&new FileInfo(path).Length==r.Total?path:null; }catch{return null;}
    }
    public async Task Prepare(string url,CancellationToken cancellation)
    {
        if(!MusicSources.SafeMediaUrl(url))throw new IOException("音源未提供可用播放地址");remote=url;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,cancellation);
        using var request=new HttpRequestMessage(HttpMethod.Get,url);request.Headers.Range=new(0,65535);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,linked.Token).ConfigureAwait(false);response.EnsureSuccessStatusCode();
        ranges=response.StatusCode==HttpStatusCode.PartialContent;
        var cr=response.Content.Headers.ContentRange;
        if(ranges && (cr?.From!=0 || cr.Unit!="bytes"))throw new IOException("音源返回了无效的播放范围");
        long total=(ranges?cr?.Length:response.Content.Headers.ContentLength)??0;
        if(total<=0 || total>2L*1024*1024*1024)throw new IOException("音源未提供可靠的音频长度");
        using var body=await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
        byte[] probe=new byte[(int)Math.Min(65536,total)];await body.ReadExactlyAsync(probe,linked.Token).ConfigureAwait(false);
        string fingerprint=Convert.ToHexString(SHA256.HashData(probe));
        string validator=response.Headers.ETag?.ToString()??response.Content.Headers.LastModified?.ToString("R")??"";
        string mime=response.Content.Headers.ContentType?.MediaType??"audio/mpeg";
        if(mime.Contains("json")||mime.Contains("html"))throw new IOException("播放地址返回了错误页面");
        string ext=mime switch { "audio/flac" or "audio/x-flac"=>".flac","audio/mp4" or "audio/x-m4a"=>".m4a","audio/wav" or "audio/x-wav"=>".wav","audio/ogg"=>".ogg","audio/aac"=>".aac",_=>".mp3"};
        if(probe.Length>=12){if(Encoding.ASCII.GetString(probe,0,4)=="fLaC")ext=".flac";else if(Encoding.ASCII.GetString(probe,0,4)=="OggS")ext=".ogg";else if(Encoding.ASCII.GetString(probe,0,4)=="RIFF" && Encoding.ASCII.GetString(probe,8,4)=="WAVE")ext=".wav";else if(Encoding.ASCII.GetString(probe,4,4)=="ftyp")ext=".m4a";}
        // If ranges are ignored, a partial file must restart; never append a 200 body.
        lock(gate)
        {
            bool same=receipt.Total==total && receipt.Fingerprint==fingerprint && receipt.Validator==validator && receipt.Extension==ext;
            if(!same || (!ranges && receipt.Prefix<total)){receipt.Prefix=0;if(File.Exists(Part))File.Delete(Part);}
            receipt.Total=total;receipt.Fingerprint=fingerprint;receipt.Validator=validator;receipt.Mime=mime;receipt.Extension=ext;
            if(receipt.Prefix==total && !File.Exists(FinalPath) && File.Exists(Part))File.Move(Part,FinalPath,true);
            Checkpoint();
        }
        listener.Start();_=Accept();
    }
    async Task Accept()
    {
        try {while(!stop.IsCancellationRequested){var client=await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);_=Serve(client);}}
        catch(OperationCanceledException){}catch(ObjectDisposedException){}catch(Exception ex){if(!stop.IsCancellationRequested)Error=ex.Message;}
    }
    async Task Serve(TcpClient client)
    {
        using(client)
        try
        {
            client.ReceiveTimeout=15000;client.SendTimeout=30000;
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);linked.CancelAfter(TimeSpan.FromMinutes(30));var ct=linked.Token;
            var stream=client.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,false,1024,true);
            string first=await reader.ReadLineAsync(ct).ConfigureAwait(false)??"";var parts=first.Split(' ');
            string? range=null;int headerBytes=first.Length;
            while(await reader.ReadLineAsync(ct).ConfigureAwait(false) is {Length:>0} line){headerBytes+=line.Length;if(headerBytes>16384)return;if(line.StartsWith("Range:",StringComparison.OrdinalIgnoreCase))range=line[6..].Trim();}
            if(parts.Length<2 || parts[1]!=$"/{token}/audio{receipt.Extension}" || parts[0] is not ("GET" or "HEAD")){await Header(stream,"404 Not Found",0,null,ct);return;}
            long start=0,end=Total-1;bool partial=range!=null;
            if(range!=null && !ParseRange(range,Total,out start,out end)){await Header(stream,"416 Range Not Satisfiable",0,$"bytes */{Total}",ct);return;}
            await Header(stream,partial?"206 Partial Content":"200 OK",end-start+1,partial?$"bytes {start}-{end}/{Total}":null,ct).ConfigureAwait(false);
            if(parts[0]=="HEAD")return;
            long at=start;byte[] buffer=new byte[64*1024];
            while(at<=end)
            {
                long prefix=Received;
                if(at<prefix)
                {
                    string path=File.Exists(FinalPath)?FinalPath:Part;
                    using var local=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);local.Position=at;
                    int n=await local.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,Math.Min(prefix-at,end-at+1))),ct).ConfigureAwait(false);if(n==0)throw new IOException("本地缓存不完整");
                    await stream.WriteAsync(buffer.AsMemory(0,n),ct).ConfigureAwait(false);at+=n;continue;
                }
                using var request=new HttpRequestMessage(HttpMethod.Get,remote);
                if(ranges){request.Headers.Range=new(at,end);if(receipt.Validator.Length>0)request.Headers.TryAddWithoutValidation("If-Range",receipt.Validator);}
                using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);response.EnsureSuccessStatusCode();
                if(ranges && (response.StatusCode!=HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From!=at || response.Content.Headers.ContentRange?.Length!=Total))throw new IOException("播放源已变化，等待重新校验后续传");
                using var body=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                if(!ranges && at>0)await Discard(body,at,ct).ConfigureAwait(false);
                while(at<=end)
                {
                    int n=await body.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,end-at+1)),ct).ConfigureAwait(false);if(n==0)throw new IOException("播放数据意外中断");
                    await stream.WriteAsync(buffer.AsMemory(0,n),ct).ConfigureAwait(false);
                    Commit(at,buffer,n);at+=n;
                }
            }
        }
        catch(OperationCanceledException){}catch(Exception ex){if(!stop.IsCancellationRequested)Error=ex.Message;}
    }
    internal static bool ParseRange(string value,long total,out long start,out long end)
    {
        start=0;end=total-1;if(!value.StartsWith("bytes=",StringComparison.OrdinalIgnoreCase)||value.Contains(','))return false;
        var pair=value[6..].Split('-');if(pair.Length!=2)return false;
        if(pair[0].Length==0){if(!long.TryParse(pair[1],out long suffix)||suffix<=0)return false;start=Math.Max(0,total-suffix);}
        else {if(!long.TryParse(pair[0],out start)||start<0)return false;if(pair[1].Length>0 && !long.TryParse(pair[1],out end))return false;end=Math.Min(end,total-1);}
        return total>0 && start<=end && start<total;
    }
    static async Task Discard(Stream body,long count,CancellationToken ct){byte[] b=new byte[65536];while(count>0){int n=await body.ReadAsync(b.AsMemory(0,(int)Math.Min(count,b.Length)),ct).ConfigureAwait(false);if(n==0)throw new EndOfStreamException();count-=n;}}
    async Task Header(Stream stream,string status,long length,string? range,CancellationToken ct)
    {
        string text=$"HTTP/1.1 {status}\r\nContent-Length: {length}\r\nContent-Type: {receipt.Mime}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n"+(range==null?"":$"Content-Range: {range}\r\n")+"\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text),ct).ConfigureAwait(false);
    }
    void Commit(long position,byte[] data,int count)
    {
        lock(gate)
        {
            if(disposed || position!=receipt.Prefix || receipt.Prefix==receipt.Total)return;
            using(var file=new FileStream(Part,FileMode.OpenOrCreate,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete)){file.Position=position;file.Write(data,0,count);file.Flush(true);}
            receipt.Prefix+=count;LastProgress=DateTime.UtcNow;
            if(receipt.Prefix==receipt.Total)File.Move(Part,FinalPath,true);
            Checkpoint();
        }
    }
    void Checkpoint()
    {
        string temp=Manifest+".tmp";using(var f=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(f,receipt);f.Flush(true);}
        if(File.Exists(Manifest))File.Replace(temp,Manifest,Manifest+".bak");else File.Move(temp,Manifest);
    }
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;stop.Cancel();listener.Stop();}http.Dispose();}
}
