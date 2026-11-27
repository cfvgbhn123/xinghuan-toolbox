using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OrbitToolbox;

internal sealed class MusicAccountWindow : Form
{
    readonly MusicAccounts accounts;
    readonly MusicTrack track;
    readonly Func<Task<PlayResource>> retry;
    readonly WebView2 browser=new(){Dock=DockStyle.Fill,DefaultBackgroundColor=Color.FromArgb(20,24,34)};
    readonly Label message=Ui.Label("正在打开平台官方网页…",9,Ui.Muted);
    readonly Label address=Ui.Label("",9,Ui.Cyan);
    readonly Button retryButton,clearButton;
    bool ready,busy,closing,allowClose;
    public PlayResource? Result { get; private set; }
    public MusicAccountWindow(MusicAccounts accounts,MusicTrack track,Func<Task<PlayResource>> retry,string? testHtml=null)
    {
        this.accounts=accounts;this.track=track;this.retry=retry;
        Text=track.SourceName+" · 官方登录与播放";ClientSize=new(1080,760);MinimumSize=new(800,580);StartPosition=FormStartPosition.CenterParent;BackColor=Ui.Bg;ForeColor=Ui.Text;Font=Ui.Font();
        var header=new Panel{Dock=DockStyle.Top,Height=92,Padding=new(16,8,16,6)};
        var hint=Ui.Label("在平台网页中完成登录，再点击“保存登录并重试”。平台要求官网播放时，可在此窗口继续听歌。",9,Ui.Text);hint.Dock=DockStyle.Top;hint.Height=36;
        address.Dock=DockStyle.Fill;address.AutoEllipsis=true;header.Controls.Add(address);header.Controls.Add(hint);
        var footer=new Panel{Dock=DockStyle.Bottom,Height=104,Padding=new(16,6,16,10)};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=42,WrapContents=false};
        retryButton=Ui.Button("保存登录并重试",()=>_=SaveAndRetry(),true);retryButton.Width=160;retryButton.Enabled=false;
        clearButton=Ui.Button("退出本平台登录",()=>_=Clear());clearButton.Width=150;clearButton.Enabled=false;
        actions.Controls.Add(retryButton);actions.Controls.Add(clearButton);actions.Controls.Add(Ui.Button("返回音乐",Close));
        message.Dock=DockStyle.Fill;message.AutoEllipsis=true;footer.Controls.Add(message);footer.Controls.Add(actions);
        Controls.Add(browser);Controls.Add(header);Controls.Add(footer);
        Shown+=async(_,_)=>await Initialize(testHtml);
        FormClosing+=async(_,e)=>
        {
            if(allowClose || !ready)return;
            e.Cancel=true;if(closing || busy)return;closing=true;
            try{await SaveSession();allowClose=true;Close();}
            catch{message.Text="登录数据保存失败，请重试；关闭窗口后可重新登录。";allowClose=true;Close();}
        };
    }
    internal async Task Initialize(string? localTestHtml=null)
    {
        try
        {
            var environment=await CoreWebView2Environment.CreateAsync(null,accounts.ProfileFolder(track.Source));
            if(IsDisposed)return;
            await browser.EnsureCoreWebView2Async(environment);if(IsDisposed)return;
            var core=browser.CoreWebView2;core.Settings.IsPasswordAutosaveEnabled=false;core.Settings.IsGeneralAutofillEnabled=false;core.Settings.AreDevToolsEnabled=false;
            foreach(var saved in accounts.Load(track.Source))
            {
                var cookie=core.CookieManager.CreateCookie(saved.Name,saved.Value,saved.Domain,saved.Path.Length>0?saved.Path:"/");
                cookie.IsSecure=saved.Secure;cookie.IsHttpOnly=saved.HttpOnly;if(saved.ExpiresUtc is {} expiry)cookie.Expires=expiry;
                core.CookieManager.AddOrUpdateCookie(cookie);
            }
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.DownloadStarting+=(_,e)=>{e.Cancel=true;message.Text="此窗口用于网页登录与播放。";};
            core.NewWindowRequested+=(_,e)=>{e.Handled=true;if(AllowedNavigation(e.Uri))core.Navigate(e.Uri);else message.Text="此链接需要离开平台，请在系统浏览器中自行打开。";};
            core.NavigationStarting+=(_,e)=>{if(!AllowedNavigation(e.Uri) && !(localTestHtml!=null && e.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase))){e.Cancel=true;message.Text="已阻止离开平台的页面跳转。";}};
            core.NavigationCompleted+=(_,e)=>{if(!IsDisposed){address.Text=browser.Source?.GetLeftPart(UriPartial.Authority)??"";message.Text=e.IsSuccess?"请使用网页中的登录入口。会话保存在此电脑，是否可播放由平台决定。":"页面未能加载（"+e.WebErrorStatus+"），可刷新或稍后再试。";}};
            core.ProcessFailed+=(_,e)=>{if(!IsDisposed)message.Text="网页进程暂不可用（"+e.ProcessFailedKind+"），请关闭窗口后重试。";};
            ready=true;retryButton.Enabled=clearButton.Enabled=true;
            if(localTestHtml!=null)core.NavigateToString(localTestHtml);else core.Navigate(MusicAccounts.OfficialPage(track));
        }
        catch(WebView2RuntimeNotFoundException){message.Text="本机缺少 Microsoft Edge WebView2 运行时，请安装后重试。";}
        catch(Exception){if(!IsDisposed)message.Text="网页登录组件启动失败，请关闭窗口后重试。";}
    }
    bool AllowedNavigation(string url)
    {
        if(url=="about:blank")return true;
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length>0||!uri.IsDefaultPort)return false;
        if(MusicAccounts.SourceFor(uri)==track.Source)return true;
        // Official identity providers used by the platforms' own login pages.
        var host=uri.IdnHost;
        return host is "ssl.ptlogin2.qq.com" or "xui.ptlogin2.qq.com" or "open.weixin.qq.com" or "graph.qq.com"
            || track.Source=="netease" && (host=="reg.163.com" || host.EndsWith(".reg.163.com",StringComparison.OrdinalIgnoreCase))
            || track.Source=="migu" && (host=="passport.migu.cn" || host=="passport.10086.cn");
    }
    async Task SaveSession()
    {
        if(!ready || browser.CoreWebView2==null)return;
        var cookies=await browser.CoreWebView2.CookieManager.GetCookiesAsync(null);
        accounts.Save(track.Source,cookies.Select(c=>new MusicCookie(c.Name,c.Value,c.Domain,c.Path,c.IsSecure,c.IsHttpOnly,c.IsSession?null:c.Expires.ToUniversalTime())));
    }
    async Task SaveAndRetry()
    {
        if(!ready || busy)return;busy=true;retryButton.Enabled=clearButton.Enabled=false;
        try
        {
            await SaveSession();message.Text="网页登录数据已保存，正在重新检查这首歌的播放权限…";
            Result=await retry();if(IsDisposed)return;
            if(Result.Playable){allowClose=true;DialogResult=DialogResult.OK;Close();}
            else message.Text=Result.Message+" · 可留在此窗口使用官网播放器。";
        }
        catch{if(!IsDisposed)message.Text="保存或检查未完成，请检查网络后重试。";}
        finally{busy=false;if(!IsDisposed)retryButton.Enabled=clearButton.Enabled=ready;}
    }
    async Task Clear()
    {
        if(!ready || busy)return;busy=true;retryButton.Enabled=clearButton.Enabled=false;
        try{await browser.CoreWebView2.Profile.ClearBrowsingDataAsync();accounts.Clear(track.Source);Result=null;browser.CoreWebView2.Navigate(MusicAccounts.OfficialPage(track));message.Text="已清除本平台在工具箱中的登录。";}
        catch{message.Text="清除未完成，请重试。";}
        finally{busy=false;if(!IsDisposed)retryButton.Enabled=clearButton.Enabled=ready;}
    }
    protected override void Dispose(bool disposing){if(disposing)browser.Dispose();base.Dispose(disposing);}
}
