using DailyMemo;
using System.Media;
using System.Text.Json;
namespace OrbitToolbox;

internal sealed class MemoService : IDisposable
{
    readonly MemoStore store;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly bool test;
    int ticks;
    string day = DateTime.Today.ToString("yyyy-MM-dd");
    ReminderWindow? popup;
    public MemoData Data { get; }
    public string? Error => store.Error;
    public int TickCount { get; private set; }
    public event Action? Changed;
    public event Action<string,string>? Notification;
    public event Action? OpenRequested;
    public MemoService(string? folder = null, bool testMode = false)
    {
        test = testMode; store = new MemoStore(folder); Data = store.Load();
        timer.Tick += (_,_) => Tick(); timer.Start();
    }
    void Tick()
    {
        TickCount++; ticks++; var now = DateTime.Now;
        if (day != now.ToString("yyyy-MM-dd")) { day = now.ToString("yyyy-MM-dd"); popup?.Close(); Changed?.Invoke(); }
        if (test || ticks % 5 != 1) return;
        var due = Data.Tasks.Where(t => t.Due(now, Data.RepeatMinutes)).ToList();
        if(due.Count == 0) return;
        foreach(var task in due) { task.LastReminder=now; task.SnoozedUntil=null; }
        Save();
        Notification?.Invoke($"事项提醒 · {due.Count} 项待处理",string.Join("\n",due.Take(4).Select(t=>t.TimeText+"  "+t.Title)));
        if(Data.Sound) SystemSounds.Exclamation.Play();
        if(Data.Popup)
        {
            popup?.Close(); popup = new ReminderWindow(due, Toggle, tasks => { foreach(var t in tasks) t.SnoozedUntil=DateTime.Now.AddMinutes(10); Save(); Changed?.Invoke(); },()=>OpenRequested?.Invoke());
            popup.Text="星环工具箱 · 事项提醒"; Ui.Skin(popup); popup.Show();
        }
        Changed?.Invoke();
    }
    public int Done => Data.Tasks.Count(t=>t.Enabled && t.Done(DateTime.Now));
    public int Total => Data.Tasks.Count(t=>t.Enabled);
    public MemoTask? Next => Data.Tasks.Where(t=>t.Enabled && t.Timed && !t.Done(DateTime.Now)).OrderBy(t=>t.MinuteOfDay).FirstOrDefault();
    public void Toggle(MemoTask task) {task.Complete(DateTime.Now,!task.Done(DateTime.Now));Save();Changed?.Invoke();popup?.RefreshItems();}
    public void Save() { store.Save(Data); }
    public void Edit(IWin32Window owner, MemoTask? task)
    {
        using var dialog=new TaskEditor(task); Ui.Skin(dialog);
        if(dialog.ShowDialog(owner)!=DialogResult.OK)return;
        if(task==null)Data.Tasks.Add(dialog.Result);Save();Changed?.Invoke();popup?.RefreshItems();
    }
    public void Settings(IWin32Window owner)
    {
        using var dialog=new Preferences(Data);Ui.Skin(dialog);if(dialog.ShowDialog(owner)==DialogResult.OK){Save();Changed?.Invoke();}
    }
    public void Dispose(){timer.Stop();timer.Dispose();popup?.Close();Save();}
}
internal sealed class MemoPage : UserControl
{
    readonly MemoService service;
    readonly FlowLayoutPanel list = new() { Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new(0,8,16,0) };
    readonly Label stats=Ui.Label("",14,Ui.Green,true), next=Ui.Label("",10,Ui.Muted), footer=Ui.Label("",9,Ui.Muted);
    readonly TextBox search=new(){PlaceholderText="搜索事项",Width=200,BackColor=Ui.Card,ForeColor=Ui.Text,BorderStyle=BorderStyle.FixedSingle};
    readonly ComboBox filter=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=130,BackColor=Ui.Card,ForeColor=Ui.Text};
    public MemoPage(MemoService service)
    {
        this.service=service;Dock=DockStyle.Fill;BackColor=Ui.Bg;Padding=new(24);Font=Ui.Font();
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=5};
        foreach(int height in new[]{58,48,46})layout.RowStyles.Add(new(SizeType.Absolute,height));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,30));
        stats.Dock=DockStyle.Fill;next.Dock=DockStyle.Fill;footer.Dock=DockStyle.Fill;layout.Controls.Add(stats,0,0);layout.Controls.Add(next,0,1);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
        bar.Controls.Add(Ui.Button("＋ 新增事项",()=>service.Edit(FindForm()!,null),true));
        filter.Items.AddRange(["今日全部","每日常驻","到点提醒","今日已完成","已暂停"]);filter.SelectedIndex=0;filter.Margin=new(0,5,12,0);bar.Controls.Add(filter);
        search.Margin=new(0,5,12,0);bar.Controls.Add(search);
        bar.Controls.Add(Ui.Button("提醒设置",()=>service.Settings(FindForm()!)));bar.Controls.Add(Ui.Button("导出备份",Backup));
        layout.Controls.Add(bar,0,2);layout.Controls.Add(list,0,3);layout.Controls.Add(footer,0,4);Controls.Add(layout);
        search.TextChanged+=(_,_)=>Render();filter.SelectedIndexChanged+=(_,_)=>Render();list.SizeChanged+=(_,_)=>ResizeCards();
        service.Changed+=Render;Render();
    }
    void Render()
    {
        if(IsDisposed)return;var now=DateTime.Now;
        stats.Text=$"{now:M 月 d 日}    今日已完成 {service.Done} / {service.Total}    ·    待办 {service.Total-service.Done}";
        next.Text=service.Next is {} n ? $"◷ {(now.TimeOfDay.TotalMinutes>=n.MinuteOfDay?"已到提醒时间":"下一项提醒")}  {n.TimeText}  {n.Title}" : "✓ 今日没有待处理的定时提醒";
        var tasks=service.Data.Tasks.Where(t=>filter.SelectedIndex switch {1=>!t.Timed,2=>t.Timed,3=>t.Done(now),4=>!t.Enabled,_=>true}).Where(t=>(t.Title+" "+t.Note).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).OrderBy(t=>t.Done(now)).ThenBy(t=>t.Timed?t.MinuteOfDay:-1).ToList();
        int scroll=-list.AutoScrollPosition.Y;list.SuspendLayout();foreach(Control c in list.Controls.Cast<Control>().ToArray())c.Dispose();
        foreach(var task in tasks)list.Controls.Add(new TaskCard(task,service.Toggle,t=>service.Edit(FindForm()!,t),Remove));
        if(tasks.Count==0)list.Controls.Add(Ui.Label("这里没有事项。可以新增，或换一个分类查看。",11,Ui.Muted));
        ResizeCards();list.ResumeLayout();list.AutoScrollPosition=new(0,scroll);
        footer.Text=service.Error??$"后台提醒运行中  ·  未完成每 {service.Data.RepeatMinutes} 分钟提醒  ·  完成记录自动保存";
    }
    void ResizeCards(){foreach(Control c in list.Controls)c.Width=Math.Max(300,list.ClientSize.Width-30);}
    void Remove(MemoTask task)
    {
        if(MessageBox.Show(FindForm(),"删除“"+task.Title+"”及其完成记录？","删除事项",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        service.Data.Tasks.Remove(task);service.Save();Render();
    }
    void Backup()
    {
        using var d=new SaveFileDialog{Filter="JSON 备份|*.json",FileName="事项提醒-"+DateTime.Now.ToString("yyyyMMdd-HHmm")+".json"};
        if(d.ShowDialog(FindForm())!=DialogResult.OK)return;
        try{File.WriteAllText(d.FileName,JsonSerializer.Serialize(service.Data,new JsonSerializerOptions{WriteIndented=true}));}catch(Exception ex){MessageBox.Show(ex.Message,"备份失败");}
    }
    protected override void Dispose(bool disposing){if(disposing)service.Changed-=Render;base.Dispose(disposing);}
}
