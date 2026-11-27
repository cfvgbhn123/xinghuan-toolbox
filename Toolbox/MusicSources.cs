using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OrbitToolbox;

internal sealed record MusicTrack(string Source, string Id, string Title, string Artist, string Album, double Duration, string PageUrl, string Cover = "", string LyricUrl = "", string Hint = "待检查播放权限")
{
    public string OriginalTitle { get; init; } = "";
    public string Key => Source.ToLowerInvariant() + ":" + Id.ToLowerInvariant();
    public string SourceName => MusicSources.Name(Source);
}
internal sealed record LyricLine(double Seconds, string Text);
internal sealed record PlayResource(string? Url, string State, string Message, double Duration = 0, double TimelineOffset = 0, double? PreviewLimit = null, IReadOnlyList<LyricLine>? Lyrics = null)
{
    public bool Playable => MusicSources.SafeMediaUrl(Url) && State is "available" or "preview";
}
internal sealed record SourceSearch(string Source, List<MusicTrack> Tracks, string Message, bool Success);

internal sealed class MusicSources : IDisposable
{
    readonly HttpClient http;
    readonly MusicAccounts? accounts;
    public static readonly (string Id, string Label, string Capability, string Home)[] Providers = [
        ("netease", "网易云", "搜索 · 部分歌曲播放 · 歌词", "https://music.163.com/"),
        ("kugou", "酷狗", "搜索 · 部分免费歌曲播放 · 歌词", "https://www.kugou.com/"),
        ("kuwo", "酷我", "搜索 · 登录后重试播放 · 歌词 · 官网播放", "https://www.kuwo.cn/"),
        ("migu", "咪咕", "搜索 · 歌词 · 官网播放", "https://music.migu.cn/"),
        ("qishui", "汽水", "导入歌曲分享链接 · 平台试听", "https://www.qishui.com/")
    ];
    public static string Name(string id) => id == "local" ? "本地" : Providers.FirstOrDefault(p => p.Id == id).Label ?? id;
    public MusicSources(HttpMessageHandler? handler = null,MusicAccounts? accounts=null)
    {
        this.accounts=accounts??(handler==null?new MusicAccounts(Entry.Folder):null);
        http = handler == null ? new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false, UseProxy = false,AllowAutoRedirect=false }) : new(handler);
        http.Timeout = TimeSpan.FromSeconds(15); http.DefaultRequestHeaders.UserAgent.ParseAdd("OrbitToolbox/1.0");
    }
    internal static string S(JsonElement e, string key, string fallback = "") => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? v.ToString() : fallback;
    internal static JsonElement Child(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;
    internal static IEnumerable<JsonElement> Items(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
    internal static double Number(JsonElement e, string key, double fallback = 0) => double.TryParse(S(e,key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : fallback;
    static string Clean(string text) => WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", ""));
    static string Query(string value) => Uri.EscapeDataString(value);
    public static bool SafeMediaUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && string.IsNullOrEmpty(u.UserInfo);
    async Task<string> Get(string url, CancellationToken ct)
    {
        var uri=new Uri(url);
        for(int redirect=0;redirect<6;redirect++)
        {
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        var source=MusicAccounts.SourceFor(uri);
        if(source!=null)
        {
            string cookie=accounts?.CookieHeader(uri)??"";if(cookie.Length>0)request.Headers.TryAddWithoutValidation("Cookie",cookie);
            request.Headers.Referrer=new Uri(Providers.First(p=>p.Id==source).Home);
            if(source=="kuwo")
            {
                string token=accounts?.CookieValue(uri,"kw_token")??"";if(token.Length>0)request.Headers.TryAddWithoutValidation("csrf",token);
            }
        }
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
        {
            var location=response.Headers.Location??throw new IOException("音源重定向缺少地址。");var next=location.IsAbsoluteUri?location:new Uri(uri,location);
            if(!SafeMediaUrl(next.AbsoluteUri)||next.Scheme!="https")throw new IOException("音源返回了不安全的重定向。");
            uri=next;continue; // Rebuild headers for each destination; never forward an account cookie to a redirected host.
        }
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 2_500_000) throw new IOException("音源返回内容过大。");
        using var stream = await response.Content.ReadAsStreamAsync(ct); using var data = new MemoryStream(); var buffer = new byte[8192];
        int read; while ((read = await stream.ReadAsync(buffer, ct)) > 0) { if (data.Length + read > 2_500_000) throw new IOException("音源返回内容过大。"); data.Write(buffer,0,read); }
        return System.Text.Encoding.UTF8.GetString(data.ToArray()).TrimStart('\uFEFF');
        }
        throw new IOException("音源重定向次数过多。");
    }
    public async Task<SourceSearch> Search(string source, string query, CancellationToken ct)
    {
        try
        {
            string q = Query(query.Trim()); if (q.Length == 0) return new(source, [], "请输入歌曲或歌手", true);
            string url = source switch {
                "netease" => $"https://music.163.com/api/search/get/web?s={q}&type=1&limit=20&offset=0",
                "kugou" => $"https://mobiles.kugou.com/api/v3/search/song?keyword={q}&page=1&pagesize=20&showtype=1",
                "kuwo" => $"https://www.kuwo.cn/search/searchMusicBykeyWord?all={q}&pn=0&rn=20&vipver=1&client=kt&ft=music&cluster=0&strategy=2012&encoding=utf8&rformat=json&mobi=1&issubtitle=1&show_copyright_off=1",
                "migu" => $"https://app.u.nf.migu.cn/pc/resource/song/item/search/v1.0?text={q}&pageNo=1&pageSize=20",
                _ => ""
            };
            if(url.Length==0)return new(source, [], "此音源支持导入官方分享链接", false);
            string text = await Get(url,ct); var tracks = ParseSearch(source,text);
            return new(source,tracks,$"{Name(source)} {tracks.Count} 首",true);
        }
        catch(OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch(Exception ex) { return new(source,[],Name(source)+"："+(ex is TaskCanceledException?"请求超时":ex.Message),false); }
    }
    internal static List<MusicTrack> ParseSearch(string source,string text)
    {
        using var doc=JsonDocument.Parse(text);var root=doc.RootElement;var result=new List<MusicTrack>();
        IEnumerable<JsonElement> rows=source switch {
            "netease" => Items(Child(Child(root,"result"),"songs")),
            "kugou" => Items(Child(Child(root,"data"),"info")),
            "kuwo" => Items(Child(root,"abslist")),
            "migu" => Items(root), _=>[]
        };
        if(source=="netease" && S(root,"code") is var nc && nc!="" && nc!="200")throw new IOException("网站暂时拒绝查询，请稍后重试。");
        if(source=="kugou" && S(root,"status")!="1")throw new IOException("网站暂时拒绝查询，请前往官网。");
        if(source=="kuwo" && Child(root,"abslist").ValueKind!=JsonValueKind.Array)throw new IOException("网站未返回歌曲列表。");
        if(source=="migu" && root.ValueKind!=JsonValueKind.Array)throw new IOException("网站未返回歌曲列表。");
        foreach(var row in rows.Take(20))
        {
            string id,title,artist,album,cover="",lyric="",page,hint="待检查播放权限";double duration;
            if(source=="netease")
            {
                id=S(row,"id");title=S(row,"name");artist=string.Join(" / ",Items(Child(row,"artists")).Select(a=>S(a,"name")));var a=Child(row,"album");album=S(a,"name");cover=S(a,"picUrl");duration=Number(row,"duration")/1000;page="https://music.163.com/song?id="+Query(id);
            }
            else if(source=="kugou")
            {
                id=S(row,"hash");title=S(row,"songname",S(row,"filename"));artist=S(row,"singername");album=S(row,"album_name");duration=Number(row,"duration");cover=S(row,"trans_param")==""?"":S(Child(row,"trans_param"),"union_cover").Replace("{size}","400");page="https://www.kugou.com/song/#hash="+Query(id);
            }
            else if(source=="kuwo")
            {
                id=S(row,"MUSICRID").Replace("MUSIC_","");title=S(row,"SONGNAME",S(row,"NAME"));artist=S(row,"ARTIST");album=S(row,"ALBUM");duration=Number(row,"DURATION");page="https://www.kuwo.cn/play_detail/"+Query(id);var pic=S(row,"web_albumpic_short");cover=pic.Length>0?"https://img2.kuwo.cn/star/albumcover/"+pic:"";hint="搜索 / 歌词可用 · 官网播放";
            }
            else
            {
                id=S(row,"contentId");title=S(row,"songName");artist=string.Join(" / ",Items(Child(row,"singerList")).Select(a=>S(a,"name")));album=S(row,"album");duration=Number(row,"duration");cover=S(row,"img1");lyric=S(row,"lrcUrl");page="https://music.migu.cn/v5/";hint="搜索 / 歌词可用 · 官网播放";
            }
            if(id.Length>0 && title.Length>0)result.Add(new(source,id,Clean(title),Clean(artist),Clean(album),duration,page,cover,lyric,hint));
        }
        return result;
    }
    public async Task<PlayResource> Resolve(MusicTrack track, CancellationToken ct)
    {
        if(track.Source=="local")return new(track.Id,"available","本地文件",track.Duration);
        if(track.Source=="migu")return new(null,"website","咪咕的账号播放使用官方网页播放器；登录会话已在窗口中保留，请在官网页面选择歌曲播放。");
        if(track.Source=="kuwo")
        {
            if(string.IsNullOrEmpty(accounts?.CookieHeader(new Uri("https://www.kuwo.cn/"))))return new(null,"website","请先登录酷我，再检查播放权限；也可使用官网播放器。");
            try
            {
                string info=await Get("https://www.kuwo.cn/api/www/music/musicInfo?mid="+Query(track.Id),ct);
                string play=await Get("https://www.kuwo.cn/api/v1/www/music/playUrl?mid="+Query(track.Id)+"&type=music",ct);
                return ParseKuwoPlayback(info,play,track.Duration);
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch{return new(null,"website","酷我当前接口未提供可用的账号音频，请在已登录的官网窗口播放。");}
        }
        if(track.Source=="qishui")return (await ImportQishui(track.PageUrl,ct)).Resource;
        string endpoint=track.Source=="netease" ? "https://music.163.com/api/song/enhance/player/url/v1?ids="+Query("["+track.Id+"]")+"&level=standard&encodeType=mp3" : "https://m.kugou.com/app/i/getSongInfo.php?cmd=playInfo&hash="+Query(track.Id);
        var text=await Get(endpoint,ct);return ParsePlayback(track.Source,text);
    }
    internal static PlayResource ParsePlayback(string source,string text)
    {
        using var doc=JsonDocument.Parse(text);var r=doc.RootElement;
        if(source=="netease")
        {
            var d=Items(Child(r,"data")).FirstOrDefault();string url=S(d,"url");
            if(S(d,"code")!="200" || !SafeMediaUrl(url))return new(null,"unavailable","平台未提供可用音频，可能需要登录、会员或当前版本不可听。");
            var trial=Child(d,"freeTrialInfo");bool preview=trial.ValueKind==JsonValueKind.Object;
            double? limit=preview?Math.Max(0,Number(trial,"end")-Number(trial,"start")):null;
            if(preview && !(limit>0))return new(null,"website","平台提供了试听标识，但未提供有效试听时长，请前往官网。");
            return new(url,preview?"preview":"available",preview?"平台试听 · "+limit!.Value.ToString("0")+" 秒":"平台已提供音频 · "+(Number(d,"br")/1000).ToString("0")+" kbps",Number(d,"time")/1000,0,limit);
        }
        else
        {
            string url=S(r,"url");if(S(r,"status")!="1" || !SafeMediaUrl(url))return new(null,"unavailable","平台未提供音频；需会员、登录或前往官网播放。");
            // Do not treat a payment-restricted response as a free full song.
            bool restricted=Number(r,"pay_type")>0;
            if(restricted)return new(null,"website","此版本存在平台权限限制，请在官网播放。");
            return new(url,"available","平台已提供免费音频",Number(r,"timeLength"));
        }
    }
    internal static PlayResource ParseKuwoPlayback(string info,string play,double duration)
    {
        using var details=JsonDocument.Parse(info);using var response=JsonDocument.Parse(play);
        var metadata=Child(details.RootElement,"data");var media=Child(response.RootElement,"data");
        // The current official web player delegates fee-marked songs to its own membership flow.
        if(S(details.RootElement,"code")!="200" || S(response.RootElement,"code")!="200" || S(metadata,"isListenFee").ToLowerInvariant()!="false")
            return new(null,"website","酷我要求在官网确认会员或单曲权限，请在已登录的窗口播放。");
        string url=S(media,"url");if(!SafeMediaUrl(url))return new(null,"unavailable","酷我未提供可用音频，登录状态或歌曲权限可能已变化。");
        return new(url,"available","酷我当前会话已获准播放",duration);
    }
    public async Task<IReadOnlyList<LyricLine>> Lyrics(MusicTrack track,CancellationToken ct)
    {
        if(track.Source=="qishui")return (await ImportQishui(track.PageUrl,ct)).Resource.Lyrics??[];
        string url=track.Source switch {
            "netease"=>"https://music.163.com/api/song/lyric?id="+Query(track.Id)+"&lv=1&kv=1&tv=-1",
            "kugou"=>"https://m.kugou.com/app/i/krc.php?cmd=100&hash="+Query(track.Id)+"&timelength="+((long)(track.Duration*1000)).ToString(),
            "kuwo"=>"https://www.kuwo.cn/openapi/v1/www/lyric/getlyric?musicId="+Query(track.Id)+"&httpsStatus=1",
            "migu" when SafeMediaUrl(track.LyricUrl)=>track.LyricUrl,
            _=>""
        };
        if(url.Length==0)return [];
        var text=await Get(url,ct);
        if(track.Source=="netease"){using var d=JsonDocument.Parse(text);return ParseLrc(S(Child(d.RootElement,"lrc"),"lyric"));}
        if(track.Source=="kuwo"){using var d=JsonDocument.Parse(text);return Items(Child(Child(d.RootElement,"data"),"lrclist")).Select(l=>new LyricLine(Number(l,"time"),S(l,"lineLyric"))).OrderBy(l=>l.Seconds).ToList();}
        return ParseLrc(text);
    }
    internal static List<LyricLine> ParseLrc(string text)
    {
        var rows=new List<LyricLine>();foreach(var line in text.Split('\n'))
        {
            var matches=Regex.Matches(line,@"\[(\d+):(\d+(?:\.\d+)?)\]");if(matches.Count==0)continue;
            string content=Regex.Replace(line,@"\[[^\]]*\]","").Trim();foreach(Match m in matches)if(double.TryParse(m.Groups[2].Value,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double sec))rows.Add(new(int.Parse(m.Groups[1].Value)*60+sec,content));
        }
        return rows.OrderBy(l=>l.Seconds).ToList();
    }
    internal static string QishuiId(string input)
    {
        if(!Uri.TryCreate(input,UriKind.Absolute,out var u) || u.Scheme!="https" || u.Host is not ("www.qishui.com" or "qishui.com") || u.AbsolutePath!="/share/track")throw new IOException("请粘贴汽水官方歌曲分享链接：https://www.qishui.com/share/track?track_id=…");
        var match=Regex.Match(u.Query,@"(?:[?&])track_id=(\d{6,30})(?:&|$)");if(!match.Success)throw new IOException("分享链接缺少 track_id。");return match.Groups[1].Value;
    }
    public async Task<(MusicTrack Track,PlayResource Resource)> ImportQishui(string input,CancellationToken ct)
    {
        string id=QishuiId(input);string page="https://www.qishui.com/share/track?track_id="+id;
        string text=await Get(page+"&__loader=track_page&__ssrDirect=true",ct);return ParseQishui(id,text);
    }
    internal static (MusicTrack Track,PlayResource Resource) ParseQishui(string id,string text)
    {
        using var d=JsonDocument.Parse(text);var a=Child(d.RootElement,"audioWithLyricsOption");
        if(a.ValueKind!=JsonValueKind.Object || S(a,"trackName").Length==0)throw new IOException("分享页未返回可用歌曲。");
        string page="https://www.qishui.com/share/track?track_id="+id;double duration=Number(a,"duration"),offset=Number(a,"offsetStart"),clip=Number(a,"offsetDuration");
        double? preview=clip>0 && (offset>0 || clip+1<duration)?clip:null;
        var track=new MusicTrack("qishui",id,S(a,"trackName"),S(a,"artistName"),"",duration,page,S(a,"coverURL"),"",preview.HasValue?"平台试听":"待检查播放权限");
        var lyrics=Items(Child(Child(a,"lyrics"),"sentences")).Select(l=>new LyricLine(Number(l,"startMs")/1000,S(l,"text"))).ToList();
        if(!S(a,"encrypt").Equals("false",StringComparison.OrdinalIgnoreCase))return(track,new(null,"website","此音源需要官方播放组件，请前往官网。"));
        if(S(a,"hasCopyright").Equals("false",StringComparison.OrdinalIgnoreCase)||Number(a,"status_code")!=0)return(track,new(null,"unavailable","平台未允许播放此歌曲。"));
        string url=S(a,"url");if(!SafeMediaUrl(url))return(track,new(null,"unavailable","分享页没有提供可用试听。"));
        // Paid material is playable here only as the explicitly returned preview clip.
        if(S(a,"group_playable_level")=="pay" && !preview.HasValue)return(track,new(null,"website","此歌曲需要平台会员，请前往官网。"));
        return(track,new(url,preview.HasValue?"preview":"available",preview.HasValue?$"平台试听 {preview:0} 秒 · 原曲 {duration:0} 秒":"分享页提供音频",preview??duration,offset,preview,lyrics));
    }
    public void Dispose()=>http.Dispose();
}
