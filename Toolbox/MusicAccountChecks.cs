using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OrbitToolbox;
internal static class MusicAccountChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(object p,string name)=>(T)p.GetType().GetField(name,Private)!.GetValue(p)!;
    static object? Call(object p,string name,params object?[] args)=>p.GetType().GetMethod(name,Private)!.Invoke(p,args);
    sealed class RedirectHandler : HttpMessageHandler
    {
        public List<(Uri Uri,bool HasCookie)> Requests=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!,request.Headers.Contains("Cookie")));
            return Task.FromResult(Requests.Count==1?new HttpResponseMessage(HttpStatusCode.Found){Headers={Location=new Uri("https://outside.example/search")}}:new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"code\":200,\"result\":{\"songs\":[]}}")});
        }
    }
    public static int Run()
    {
        var report=new List<string>();int result=0;string folder=Path.Combine(Path.GetTempPath(),"OrbitAccounts-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        void Check(bool value,string name){report.Add((value?"PASS ":"FAIL ")+name);if(!value)throw new Exception(name);}
        try
        {
            var accounts=new MusicAccounts(folder);string marker="synthetic-session-"+Guid.NewGuid().ToString("N");
            accounts.Save("netease",[new("MUSIC_U",marker,".music.163.com","/",true,true,null),new("expired","ignore",".music.163.com","/",true,true,DateTime.UtcNow.AddDays(-1)),new("foreign","ignore",".kugou.com","/",true,true,null)]);
            Check(new MusicAccounts(folder).CookieHeader(new("https://music.163.com/api/test")).Contains(marker),"Session survives store recreation under the same Windows account");
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder,"music-accounts","netease.session"))).Contains(marker),"Session values are not stored as plaintext");
            Check(accounts.Load("netease").Count()==1 && accounts.CookieHeader(new("https://www.kugou.com/")).Length==0 && accounts.CookieHeader(new("https://music.163.com.evil.example/")).Length==0 && accounts.CookieHeader(new("http://music.163.com/")).Length==0,"Reject expired, foreign, lookalike-host and non-HTTPS cookie destinations");
            using(var handler=new RedirectHandler())using(var sources=new MusicSources(handler,accounts))
            {
                var searched=sources.Search("netease","test",CancellationToken.None).GetAwaiter().GetResult();
                Check(searched.Success && handler.Requests.Count==2 && handler.Requests[0].HasCookie && !handler.Requests[1].HasCookie,"Authenticated request retains source scope across an external redirect");
            }
            var denied=MusicSources.ParseKuwoPlayback("{\"code\":200,\"data\":{\"isListenFee\":true}}","{\"code\":200,\"data\":{\"url\":\"https://example.com/paid.mp3\"}}",200);
            Check(!denied.Playable,"Do not convert a fee restriction into full playback");
            var allowed=MusicSources.ParseKuwoPlayback("{\"code\":200,\"data\":{\"isListenFee\":false}}","{\"code\":200,\"data\":{\"url\":\"https://example.com/free.mp3\"}}",200);
            Check(allowed.Playable,"Accept an explicitly available official Kuwo response");
            var tracks=new[]{"netease","kugou","kuwo","migu","local"}.Select(s=>new MusicTrack(s,"test",s+" 测试歌曲","测试歌手","",200,"")).ToList();
            new MusicLibraryStore(folder).Save(new(){LastSearchResults=tracks});
            using var form=new Form{ClientSize=new(1500,900),Text="星环音乐 · 平台登录入口验证",ShowInTaskbar=false};using var page=new MusicPage(folder);form.Controls.Add(page);
            form.Shown+=(_,_)=>
            {
                try
                {
                    var grid=Field<DataGridView>(page,"grid");
                    Check(grid.Rows.Cast<DataGridViewRow>().Take(4).All(r=>r.Cells["Account"] is DataGridViewButtonCell && r.Cells["Account"].Value?.ToString()=="登录 / 重试") && grid.Rows[4].Cells["Account"] is not DataGridViewButtonCell,"All four online providers expose login while local tracks have no login button");
                    var states=Field<Dictionary<string,string>>(page,"accessStates");states[tracks[0].Key]="available";Call(page,"UpdateRow",tracks[0],"可播放");
                    Check(grid.Rows[0].Cells["Account"] is not DataGridViewButtonCell,"Hide login action for an already available full track");
                    states[tracks[0].Key]="preview";Call(page,"UpdateRow",tracks[0],"平台试听");
                    Check(grid.Rows[0].Cells["Account"] is DataGridViewButtonCell,"Keep login action for trial playback");
                    using var bmp=new Bitmap(form.Width,form.Height);form.DrawToBitmap(bmp,new(Point.Empty,form.Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,"music-accounts-preview.png"));
                    Check(!page.EngineCreated,"Account action rendering creates neither audio nor a browser");
                }
                catch(Exception ex){result=1;report.Add(ex.ToString());}
                finally{form.Close();}
            };
            Application.Run(form);accounts.Clear("netease");Check(accounts.CookieHeader(new("https://music.163.com/")).Length==0,"Clearing an account removes the reusable session");
        }
        catch(Exception ex){result=1;report.Add(ex.ToString());}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-account-checks.txt"),report);Directory.Delete(folder,true);}
        return result;
    }
    public static int Web()
    {
        var report=new List<string>();int result=0,ticks=0;bool busy=false,hooked=false;string folder=Path.Combine(Path.GetTempPath(),"OrbitAccountWeb-"+Guid.NewGuid().ToString("N"));
        var accounts=new MusicAccounts(folder);var track=new MusicTrack("netease","synthetic","本地测试","测试歌手","",0,"");
        var ended=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var window=new MusicAccountWindow(accounts,track,()=>Task.FromResult(new PlayResource(null,"website","本地模拟：此版本需官网播放")),"<html><body style='background:#141c2b;color:#e8eff9;font:20px sans-serif;padding:40px'><h2>网页登录组件验证</h2><p>本地测试页面，不连接音乐平台，不使用真实账号。</p></body></html>");
        using var timer=new System.Windows.Forms.Timer{Interval=250};
        timer.Tick+=async(_,_)=>
        {
            if(busy)return;
            try
            {
                var browser=Field<WebView2>(window,"browser");
                if(!Field<bool>(window,"ready") || browser.CoreWebView2==null){if(++ticks>100)throw new Exception("WebView2 initialization timeout");return;}
                if(!hooked){hooked=true;browser.CoreWebView2.Environment.BrowserProcessExited+=(_,_)=>ended.TrySetResult();browser.CoreWebView2.ProcessFailed+=(_,e)=>report.Add("Browser process failure: "+e.ProcessFailedKind+" / "+e.Reason);}
                string rendered=await browser.CoreWebView2.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                if(!rendered.Contains("网页登录组件验证")){if(++ticks>100)throw new Exception("WebView2 did not render the local test document; "+Field<Label>(window,"message").Text+"; document="+rendered);return;}
                busy=true;timer.Stop();
                var cookie=browser.CoreWebView2.CookieManager.CreateCookie("orbit_test","synthetic",".music.163.com","/");cookie.IsSecure=true;cookie.IsHttpOnly=true;browser.CoreWebView2.CookieManager.AddOrUpdateCookie(cookie);
                await (Task)Call(window,"SaveAndRetry")!;
                if(!accounts.CookieHeader(new("https://music.163.com/")).Contains("orbit_test=synthetic") || window.Result?.State!="website")throw new Exception("Session handoff and permission retry failed");
                report.Add("PASS actual WebView2 initialization, synthetic cookie capture, encrypted handoff and permission retry");
                using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,"music-account-web-content.png")))await browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
                using(var bmp=new Bitmap(window.Width,window.Height)){window.DrawToBitmap(bmp,new(Point.Empty,window.Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,"music-account-window-preview.png"));}
                window.Close();
            }
            catch(Exception ex){result=1;report.Add(ex.ToString());timer.Stop();typeof(MusicAccountWindow).GetField("allowClose",Private)!.SetValue(window,true);window.Close();}
        };
        window.Shown+=(_,_)=>timer.Start();
        try
        {
            Application.Run(window);window.Dispose();
            using var waitForm=new Form{Opacity=0,ShowInTaskbar=false,Size=new(1,1)};using var waitTimer=new System.Windows.Forms.Timer{Interval=200};int waits=0;
            waitTimer.Tick+=(_,_)=>{if(ended.Task.IsCompleted || ++waits>50){waitTimer.Stop();waitForm.Close();}};waitForm.Shown+=(_,_)=>waitTimer.Start();Application.Run(waitForm);
            if(!ended.Task.IsCompleted)throw new Exception("WebView2 browser did not exit after disposal");
            report.Add("PASS closing the login window releases its browser process group");
        }
        catch(Exception ex){result=1;report.Add(ex.ToString());}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-account-web-checks.txt"),report);}
        return result;
    }
}
