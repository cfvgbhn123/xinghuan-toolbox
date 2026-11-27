using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

internal sealed record MusicCookie(string Name,string Value,string Domain,string Path,bool Secure,bool HttpOnly,DateTime? ExpiresUtc);
// Only this application's own WebView profile is read. No credentials are logged or stored in the music library.
internal sealed class MusicAccounts
{
    readonly string folder;
    public MusicAccounts(string folder){this.folder=Path.Combine(folder,"music-accounts");}
    public static bool Supports(string source)=>source is "netease" or "kugou" or "kuwo" or "migu";
    static bool Domain(string host,string domain)=>host.Equals(domain,StringComparison.OrdinalIgnoreCase)||host.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase);
    public static string? SourceFor(Uri uri)
    {
        if(uri.Scheme!="https" || uri.UserInfo.Length>0 || !uri.IsDefaultPort)return null;
        string host=uri.IdnHost;
        if(Domain(host,"music.163.com"))return "netease";
        if(Domain(host,"kugou.com"))return "kugou";
        if(Domain(host,"kuwo.cn"))return "kuwo";
        if(Domain(host,"migu.cn"))return "migu";
        return null;
    }
    public static bool CookieAllowed(string source,MusicCookie cookie)
    {
        string domain=cookie.Domain.TrimStart('.');
        return source switch {"netease"=>Domain(domain,"music.163.com")||domain.Equals("163.com",StringComparison.OrdinalIgnoreCase),"kugou"=>Domain(domain,"kugou.com"),"kuwo"=>Domain(domain,"kuwo.cn"),"migu"=>Domain(domain,"migu.cn"),_=>false};
    }
    string PathFor(string source)
    {
        if(!Supports(source))throw new ArgumentException("不支持此音乐平台");
        return Path.Combine(folder,source+".session");
    }
    public string ProfileFolder(string source){_ = PathFor(source);return Path.Combine(folder,source+"-web-profile");}
    public void Save(string source,IEnumerable<MusicCookie> cookies)
    {
        var selected=cookies.Where(c=>CookieAllowed(source,c) && (c.ExpiresUtc==null || c.ExpiresUtc>DateTime.UtcNow)).ToArray();
        byte[] plain=JsonSerializer.SerializeToUtf8Bytes(selected);
        try
        {
            byte[] encrypted=ProtectedData.Protect(plain,Encoding.UTF8.GetBytes("OrbitMusic:"+source),DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(folder);string path=PathFor(source);File.WriteAllBytes(path+".tmp",encrypted);File.Move(path+".tmp",path,true);
        }
        finally{CryptographicOperations.ZeroMemory(plain);}
    }
    public IEnumerable<MusicCookie> Load(string source)
    {
        byte[]? plain=null;
        try
        {
            plain=ProtectedData.Unprotect(File.ReadAllBytes(PathFor(source)),Encoding.UTF8.GetBytes("OrbitMusic:"+source),DataProtectionScope.CurrentUser);
            return (JsonSerializer.Deserialize<MusicCookie[]>(plain)??[]).Where(c=>CookieAllowed(source,c) && (c.ExpiresUtc==null || c.ExpiresUtc>DateTime.UtcNow)).ToArray();
        }
        catch{return [];}
        finally{if(plain!=null)CryptographicOperations.ZeroMemory(plain);}
    }
    public string CookieHeader(Uri uri)
    {
        return CookiesFor(uri).GetCookieHeader(uri);
    }
    CookieContainer CookiesFor(Uri uri)
    {
        var source=SourceFor(uri);if(source==null)return new CookieContainer();
        var jar=new CookieContainer();
        foreach(var c in Load(source))try
        {
            var cookie=new Cookie(c.Name,c.Value,c.Path.Length>0?c.Path:"/",c.Domain){Secure=c.Secure,HttpOnly=c.HttpOnly};
            if(c.ExpiresUtc is {} expiry)cookie.Expires=expiry;
            jar.Add(cookie);
        }
        catch(CookieException){}
        return jar;
    }
    public string CookieValue(Uri uri,string name)
    {
        return CookiesFor(uri).GetCookies(uri)[name]?.Value??"";
    }
    public void Clear(string source){string path=PathFor(source);if(File.Exists(path))File.Delete(path);}
    public static string OfficialPage(MusicTrack track)=>track.Source switch
    {
        "netease"=>"https://music.163.com/#/song?id="+Uri.EscapeDataString(track.Id),
        "kugou"=>"https://www.kugou.com/song/#hash="+Uri.EscapeDataString(track.Id),
        "kuwo"=>"https://www.kuwo.cn/play_detail/"+Uri.EscapeDataString(track.Id),
        "migu"=>"https://music.migu.cn/v5/",_=>throw new ArgumentException("不支持此音乐平台")
    };
}
