using System.Text.Json;
namespace OrbitToolbox;

internal sealed class XiaomiCloudPage : UserControl
{
    readonly XiaomiCloudStore store;
    readonly CancellationTokenSource lifetime = new();
    readonly System.Windows.Forms.Timer poll = new() { Interval = 15000 };
    readonly DataGridView devices = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoGenerateColumns = false, RowHeadersVisible = false, BackgroundColor = Ui.Bg, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    readonly Label account = Ui.Label("尚未连接小米账号。", 9, Ui.Muted);
    readonly Label selectedLabel = Ui.Label("连接账号后选择空调。", 10, Ui.Text, true);
    readonly Label status = Ui.Label("扫码授权后读取账号中的设备；无需开发者资格。", 9, Ui.Muted);
    readonly FlowLayoutPanel metrics = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
    readonly FlowLayoutPanel actions = new() { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    readonly Button login, connect, refresh, clear;
    readonly Dictionary<string,Label> metricLabels = new(StringComparer.Ordinal);
    readonly Dictionary<string,Control> editors = new(StringComparer.Ordinal);
    readonly HashSet<string> dirty = new(StringComparer.Ordinal);
    XiaomiCloudClient? client;
    XiaomiCloudSession? session;
    XiaomiCloudDevice? selected;
    XiaomiDeviceSpec? spec;
    List<XiaomiCloudDevice> savedDevices = [];
    bool busy, released, binding, ready, hasLocalError;
    int selectionVersion;
    DateTime? lastRead;
    Form? loginDialog;
    internal int DeviceCount => savedDevices.Count;
    internal bool Ready => ready;

    public XiaomiCloudPage(string folder)
    {
        store = new XiaomiCloudStore(Path.Combine(folder,"home"));
        BackColor=Ui.Bg; ForeColor=Ui.Text; Font=Ui.Font(); Padding=new(16); AutoScroll=true;
        var layout=new TableLayoutPanel { Dock=DockStyle.Top, Height=780, MinimumSize=new(630,780), ColumnCount=1, RowCount=8 };
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int height in new[]{60,48,35,75,150,46,140,226}) layout.RowStyles.Add(new(SizeType.Absolute,height));
        Controls.Add(layout);
        var intro=Ui.Label("空调 · 小米账号连接\n使用与米家相同的账号扫码授权，按设备实际规格提供控制。当前使用中国大陆服务。",11,Ui.Text,true); intro.Dock=DockStyle.Fill; layout.Controls.Add(intro,0,0);
        var buttons=new FlowLayoutPanel { Dock=DockStyle.Fill, WrapContents=true };
        login=HomeUi.Button("小米账号扫码登录",()=>_ = Run(LoginAsync),true); login.Width=180;
        connect=HomeUi.Button("连接已保存账号",()=>_ = Run(ConnectSavedAsync)); connect.Width=155;
        refresh=HomeUi.Button("刷新空调状态",()=>_ = Run(ReadAsync)); refresh.Width=145;
        clear=HomeUi.Button("退出本机账号",Clear); clear.Width=135;
        buttons.Controls.AddRange([login,connect,refresh,clear]); layout.Controls.Add(buttons,0,1);
        account.Dock=DockStyle.Fill; layout.Controls.Add(account,0,2);
        status.Dock=DockStyle.Fill; layout.Controls.Add(status,0,3);
        ConfigureGrid(); layout.Controls.Add(devices,0,4); selectedLabel.Dock=DockStyle.Fill; layout.Controls.Add(selectedLabel,0,5);
        layout.Controls.Add(metrics,0,6); layout.Controls.Add(actions,0,7);
        try { session=store.Load(); account.Text=session==null?"尚无已保存的账号。":"已载入本机加密会话，点击“连接已保存账号”读取设备。"; }
        catch { hasLocalError=true; account.Text="本机会话读取失败，原文件已保留。"; status.Text="请检查当前 Windows 账号及会话文件；退出本机账号可清除这份配置。"; }
        poll.Tick+=async(_,_)=> { if(!released&&!busy&&Visible&&IsHandleCreated&&FindForm()?.Visible==true&&client!=null&&selected!=null&&spec!=null) await Run(ReadAsync); };
        poll.Start(); SetEnabledState();
    }
    internal void BeginQrSignIn()=>_ = Run(LoginAsync);
    void ConfigureGrid()
    {
        devices.ColumnHeadersDefaultCellStyle=new(){BackColor=Ui.Side,ForeColor=Ui.Text,Font=Ui.Font(9,FontStyle.Bold)};
        devices.DefaultCellStyle=new(){BackColor=Ui.Card,ForeColor=Ui.Text,SelectionBackColor=Color.FromArgb(35,72,89),SelectionForeColor=Ui.Text,Font=Ui.Font(9)};
        devices.GridColor=Ui.Border; devices.RowTemplate.Height=32;
        foreach(var item in new[]{("name","设备",130f),("home","家庭",85f),("model","型号",140f),("online","账号状态",80f)})devices.Columns.Add(new DataGridViewTextBoxColumn{Name=item.Item1,HeaderText=item.Item2,FillWeight=item.Item3});
        devices.SelectionChanged+=(_,_)=> {if(!binding&&!busy&&!released) _ = Run(SelectAsync);};
    }
    async Task LoginAsync()
    {
        if(hasLocalError){status.Text="请先退出本机账号，清除无法读取的配置后再登录。";return;}
        using var candidate=new XiaomiCloudClient();
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        status.Text="正在向小米请求登录二维码…";
        var code=await candidate.BeginQrLoginAsync(cancellation.Token);
        if(released)return;
        using var dialog=new Form { Text="小米账号扫码授权", ClientSize=new(430,500), StartPosition=FormStartPosition.CenterParent, FormBorderStyle=FormBorderStyle.FixedDialog, MaximizeBox=false, MinimizeBox=false, BackColor=Ui.Bg, ForeColor=Ui.Text, Font=Ui.Font() };
        using var stream=new MemoryStream(code.PngBytes); using var decoded=Image.FromStream(stream); using var picture=new Bitmap(decoded);
        var qr=new PictureBox { Image=picture,SizeMode=PictureBoxSizeMode.Zoom,Bounds=new(50,50,330,330),BackColor=Color.White };
        var caption=Ui.Label("用 iPhone 米家的“扫一扫”扫描并确认登录",11,Ui.Text,true); caption.SetBounds(18,15,400,30);
        var note=Ui.Label("授权用于电脑读取并控制账号中的家电。\n二维码过期后可重新点击扫码登录。",10,Ui.Muted); note.SetBounds(35,395,370,52);
        var cancel=HomeUi.Button("取消",dialog.Close); cancel.SetBounds(155,452,120,34);
        dialog.Controls.AddRange([caption,qr,note,cancel]);
        dialog.FormClosed+=(_,_)=>cancellation.Cancel(); loginDialog=dialog;
        try
        {
            dialog.Show(FindForm()); status.Text="等待扫码确认；可关闭二维码窗口取消。";
            var authenticated=await candidate.WaitForLoginAsync(code,cancellation.Token);
            if(released)return;
            cancellation.Token.ThrowIfCancellationRequested();
            store.Save(authenticated); ResetConnection(); session=authenticated; client=new XiaomiCloudClient(authenticated);
            account.Text="已通过扫码授权，会话已在本机加密保存。";
            dialog.Close(); await LoadDevicesAsync();
        }
        finally {loginDialog=null;if(!dialog.IsDisposed)dialog.Close();}
    }
    async Task ConnectSavedAsync()
    {
        if(session==null)return;
        ResetConnection(); client=new XiaomiCloudClient(session); account.Text="正在连接已保存账号…"; await LoadDevicesAsync();
    }
    async Task LoadDevicesAsync()
    {
        var current=client; if(current==null)return;
        var entries=await current.GetDevicesAsync(lifetime.Token);
        if(released||!ReferenceEquals(client,current))return;
        savedDevices=entries.ToList();
        binding=true;
        try
        {
            devices.Rows.Clear(); foreach(var device in entries){int row=devices.Rows.Add(device.Name,device.HomeName,device.Model,device.Online?"在线":"离线");devices.Rows[row].Tag=device;}
            int first=savedDevices.FindIndex(IsAirConditioner); if(first>=0)devices.CurrentCell=devices.Rows[first].Cells[0];
        }
        finally{binding=false;}
        account.Text="已读取 "+entries.Count+" 台账号设备 · 会话保存在当前 Windows 账号。";
        status.Text=entries.Count==0?"账号中没有返回设备，请确认与米家使用同一个中国大陆账号。":"选择空调后读取实际规格和状态。净化器与电视可使用各自的局域网页面。";
        await SelectAsync();
    }
    static bool IsAirConditioner(XiaomiCloudDevice device)=>device.SpecType.Contains(":air-conditioner:",StringComparison.OrdinalIgnoreCase)||device.SpecType.Contains(":air-condition-outlet:",StringComparison.OrdinalIgnoreCase)||device.Model.Contains("aircondition",StringComparison.OrdinalIgnoreCase)||device.Model.Contains("acpartner",StringComparison.OrdinalIgnoreCase);
    async Task SelectAsync()
    {
        selectionVersion++; ready=false; selected=devices.CurrentRow?.Tag as XiaomiCloudDevice; spec=null; lastRead=null; dirty.Clear(); ClearDetails();
        var device=selected;var current=client;int version=selectionVersion;
        if(device==null||current==null){selectedLabel.Text="尚未选择设备。";return;}
        selectedLabel.Text=device.Name+" · "+device.Model;
        if(!IsAirConditioner(device)){status.Text="此设备请在对应的净化器或电视页面操作；本页提供空调控制。";return;}
        if(!device.Online){status.Text="账号上报此空调离线。检查电源与联网后，重新连接账号刷新设备列表。";return;}
        status.Text="正在读取空调规格…";
        var profile=await current.GetAirConditionerSpecAsync(device,lifetime.Token);
        if(released||version!=selectionVersion||!ReferenceEquals(current,client))return;
        spec=profile; BuildDetails(profile); await ReadAsync();
    }
    void ClearDetails()
    {
        foreach(Control control in metrics.Controls.Cast<Control>().ToArray())control.Dispose();metrics.Controls.Clear();metricLabels.Clear();
        foreach(Control control in actions.Controls.Cast<Control>().ToArray())control.Dispose();actions.Controls.Clear();editors.Clear();
    }
    static string PropertyName(XiaomiCloudProperty property)=>property.Name switch{"on"=>"电源","heater"=>"电辅热","mode"=>"运行模式","target-temperature"=>"目标温度","temperature"=>"当前温度","relative-humidity"=>"湿度","fan-level"=>"风速","fan-speed"=>"风速","speed-level"=>"风速",_=>property.Description};
    void BuildDetails(XiaomiDeviceSpec profile)
    {
        foreach(var property in profile.Properties.Where(p=>p.Readable))
        {
            var label=Ui.Label(PropertyName(property)+"\n—",10,Ui.Text);label.Size=new(170,64);label.Margin=new(0,0,8,8);label.BackColor=Ui.Card;label.Padding=new(10,5,0,0);metrics.Controls.Add(label);metricLabels[property.Key]=label;
        }
        foreach(var property in profile.Properties.Where(p=>p.Writable&&p.Name is "on" or "heater" or "mode" or "target-temperature" or "fan-level" or "fan-speed" or "speed-level"))
        {
            var row=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new(0,0,0,10)};
            var label=Ui.Label(PropertyName(property),10);label.Size=new(115,32);row.Controls.Add(label);
            if(property.Name is "on" or "heater" && property.Format=="bool")
            {
                string target=property.Name=="heater"?"辅热":"空调";
                row.Controls.Add(HomeUi.Button("开启"+target,()=>_ = SendAsync(property,true)));row.Controls.Add(HomeUi.Button("关闭"+target,()=>_ = SendAsync(property,false)));
            }
            else if(property.Values.Count>0)
            {
                var combo=new ComboBox{Width=220,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=Ui.Side,ForeColor=Ui.Text,Font=Ui.Font(9)};
                foreach(var value in property.Values)combo.Items.Add(new Choice(value.Value,Translate(value.Description)));
                combo.SelectedIndexChanged+=(_,_)=>{if(!binding)dirty.Add(property.Key);};editors[property.Key]=combo;row.Controls.Add(combo);
                row.Controls.Add(HomeUi.Button("应用",()=>{if(combo.SelectedItem is Choice choice)_ = SendAsync(property,choice.Value);}));
            }
            else if(property.Min is double min&&property.Max is double max&&property.Step is double step&&double.IsFinite(min)&&double.IsFinite(max)&&double.IsFinite(step)&&min<=max&&min>=-10000&&max<=100000&&step>0&&step<=100000)
            {
                decimal minimum=(decimal)min,maximum=(decimal)max,increment=(decimal)step;
                if(increment==0){row.Dispose();continue;}
                int places=new[]{minimum,maximum,increment}.Max(value=>(decimal.GetBits(value)[3]>>16)&255);
                var numeric=new NumericUpDown{Width=150,Minimum=minimum,Maximum=maximum,DecimalPlaces=places,Increment=increment,BackColor=Ui.Side,ForeColor=Ui.Text,Font=Ui.Font(9)};
                numeric.ValueChanged+=(_,_)=>{if(!binding)dirty.Add(property.Key);};editors[property.Key]=numeric;row.Controls.Add(numeric);
                row.Controls.Add(HomeUi.Button("应用",()=>_ = SendAsync(property,numeric.Value)));
                var unit=Ui.Label(property.Unit,9,Ui.Muted);unit.Size=new(100,32);row.Controls.Add(unit);
            }
            else {row.Dispose();continue;}
            actions.Controls.Add(row);
        }
        if(actions.Controls.Count==0){var note=Ui.Label("此型号没有返回可写的空调控制属性。",10,Ui.Muted);note.Size=new(500,40);actions.Controls.Add(note);}
    }
    static string Translate(string text)=>text.Trim().ToLowerInvariant() switch{"auto"=>"自动","cool" or "cooling"=>"制冷","heat" or "heating"=>"制热","dry"=>"除湿","fan" or "wind"=>"送风","low"=>"低风","medium" or "middle"=>"中风","high"=>"高风","sleep"=>"睡眠",_=>text};
    static bool SameValue(JsonElement left,JsonElement right)=>left.ValueKind==JsonValueKind.Number&&right.ValueKind==JsonValueKind.Number?left.TryGetDecimal(out decimal a)&&right.TryGetDecimal(out decimal b)&&a==b:left.ValueKind==right.ValueKind&&left.GetRawText()==right.GetRawText();
    static string ValueText(XiaomiCloudProperty property,JsonElement value)
    {
        if(value.ValueKind is JsonValueKind.True or JsonValueKind.False)return value.GetBoolean()?"开启":"关闭";
        foreach(var choice in property.Values)if(SameValue(choice.Value,value))return Translate(choice.Description);
        return value.ValueKind is JsonValueKind.String or JsonValueKind.Number?value.ToString()+ (property.Unit.Length>0?" "+property.Unit:""):"—";
    }
    async Task ReadAsync()
    {
        var current=client;var device=selected;var profile=spec;int version=selectionVersion;
        if(current==null||device==null||profile==null)return;
        var values=await current.ReadAirConditionerAsync(device,profile,lifetime.Token);
        if(released||version!=selectionVersion||!ReferenceEquals(current,client))return;
        binding=true;
        try
        {
            foreach(var property in profile.Properties)
            {
                bool available=values.TryGetValue(property.Key,out var value);
                if(metricLabels.TryGetValue(property.Key,out var label))label.Text=PropertyName(property)+"\n"+(available?ValueText(property,value):"读取不可用");
                if(!available||dirty.Contains(property.Key)||!editors.TryGetValue(property.Key,out var editor))continue;
                if(editor is ComboBox combo){combo.SelectedIndex=-1;foreach(Choice choice in combo.Items)if(SameValue(choice.Value,value)){combo.SelectedItem=choice;break;}}
                if(editor is NumericUpDown numeric&&value.ValueKind==JsonValueKind.Number&&value.TryGetDecimal(out decimal number))numeric.Value=Math.Clamp(number,numeric.Minimum,numeric.Maximum);
            }
        }
        finally{binding=false;}
        ready=profile.Properties.Where(p=>p.Readable&&p.Name=="on").All(p=>values.ContainsKey(p.Key))&&values.Count>0;
        lastRead=DateTime.Now;status.Text="已读取空调状态 · "+lastRead.Value.ToString("HH:mm:ss")+" · 页面可见时每 15 秒刷新。";
    }
    Task SendAsync(XiaomiCloudProperty property,object value)
    {
        var current=client;var device=selected;var profile=spec;int version=selectionVersion;
        if(busy||released||!ready||current==null||device==null||profile==null)return Task.CompletedTask;
        return Run(async()=>
        {
            await current.SetAirConditionerPropertyAsync(device,profile,property.Key,value,lifetime.Token);
            if(released||version!=selectionVersion||!ReferenceEquals(current,client))return;
            dirty.Remove(property.Key);status.Text="设备接口已接受设置，正在重新读取状态…";
            await Task.Delay(500,lifetime.Token);await ReadAsync();
        });
    }
    async Task Run(Func<Task> work)
    {
        if(busy||released||IsDisposed)return;busy=true;SetEnabledState();
        try{await work();}
        catch(OperationCanceledException){if(!released&&!IsDisposed)status.Text="操作已取消，可重新连接。";}
        catch(Exception ex)
        {
            if(!released&&!IsDisposed)
            {
                ready=false;foreach(var metric in metricLabels.Values)metric.Text=metric.Text.Split('\n')[0]+"\n—";
                status.Text=(ex is XiaomiCloudException?ex.Message:"连接或操作失败，请重新连接账号后重试。")+(lastRead is DateTime last?" 最近成功读取："+last.ToString("HH:mm:ss")+"。":"");
            }
        }
        finally{busy=false;if(!released&&!IsDisposed)SetEnabledState();}
    }
    void ResetConnection()
    {
        selectionVersion++;ready=false;client?.Dispose();client=null;selected=null;spec=null;lastRead=null;savedDevices=[];binding=true;
        try{devices.Rows.Clear();ClearDetails();}finally{binding=false;}
        selectedLabel.Text="尚未选择设备。";
    }
    void Clear()
    {
        if(busy)return;
        try{store.Clear();ResetConnection();session=null;hasLocalError=false;account.Text="本机账号会话已清除。";status.Text="可重新扫码授权。";}
        catch{status.Text="本机会话清除失败，请检查文件权限。";}
        SetEnabledState();
    }
    void SetEnabledState()
    {
        login.Enabled=!busy&&!hasLocalError;connect.Enabled=!busy&&session!=null&&!hasLocalError;refresh.Enabled=!busy&&client!=null&&selected!=null&&spec!=null;clear.Enabled=!busy&&(session!=null||hasLocalError);devices.Enabled=!busy;
        void Toggle(Control parent){foreach(Control control in parent.Controls){if(control is Button or ComboBox or NumericUpDown)control.Enabled=!busy&&ready;else if(control.HasChildren)Toggle(control);}}Toggle(actions);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing&&!released){released=true;selectionVersion++;poll.Stop();poll.Dispose();lifetime.Cancel();loginDialog?.Close();client?.Dispose();lifetime.Dispose();}
        base.Dispose(disposing);
    }
    sealed record Choice(JsonElement Value,string Label){public override string ToString()=>Label;}
}
