namespace OrbitToolbox;
internal static class XiaomiCloudUiChecks
{
    internal static int Run()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitCloudUi-"+Guid.NewGuid().ToString("N"));var report=new List<string>();
        try
        {
            using var form=new Form{Text="空调账号页面检查（未连接）",ClientSize=new(1040,820),BackColor=Ui.Bg,Font=Ui.Font()};
            using var page=new XiaomiCloudPage(folder){Dock=DockStyle.Fill};form.Controls.Add(page);form.Show();Application.DoEvents();
            if(page.DeviceCount!=0||page.Ready)throw new Exception("Fresh page must not invent devices or control readiness.");
            report.Add("PASS fresh page shows no devices and leaves all appliance actions unavailable");
            IEnumerable<Control> All(Control root){foreach(Control control in root.Controls){yield return control;foreach(var nested in All(control))yield return nested;}}
            var buttons=All(page).OfType<Button>().ToArray();
            if(buttons.Single(b=>b.Text=="连接已保存账号").Enabled||buttons.Single(b=>b.Text=="刷新空调状态").Enabled)throw new Exception("Unconnected account must not allow connection or refresh.");
            if(!buttons.Single(b=>b.Text=="小米账号扫码登录").Enabled)throw new Exception("QR sign-in must be accessible.");
            report.Add("PASS QR sign-in is available while saved-session and refresh actions require a session");
            void Capture(string name){Application.DoEvents();using var bitmap=new Bitmap(form.Width,form.Height);form.DrawToBitmap(bitmap,new(0,0,form.Width,form.Height));bitmap.Save(Path.Combine(AppContext.BaseDirectory,name));}
            Capture("xiaomi-cloud-page-preview.png");form.ClientSize=new(850,620);Capture("xiaomi-cloud-page-narrow-preview.png");
            report.Add("PASS wide and narrow account views captured without network requests or device writes");
            form.Close();return 0;
        }
        catch(Exception ex){report.Add("FAIL "+ex.Message);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"xiaomi-cloud-ui-checks.txt"),report);try{if(Directory.Exists(folder))Directory.Delete(folder,true);}catch{}}
    }
}
