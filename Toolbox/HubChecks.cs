namespace OrbitToolbox;
internal static class HubChecks
{
    public static int Run()
    {
        int network=NetSentinel.SelfTests.Run(),memo=DailyMemo.Checks.Run();var report=new List<string>();
        string folder=Path.Combine(Path.GetTempPath(),"OrbitChecks-"+Guid.NewGuid().ToString("N"));
        void Check(bool pass,string name){report.Add((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
        try
        {
            Check(network==0,"network regression suite");Check(memo==0,"reminder regression suite");
            var catalog=new Catalog(folder);Check(Catalog.Modules.Count(m=>m.Mode==ActivationMode.Resident)==4,"four resident modules");
            Check(Catalog.Modules.Count(m=>m.Mode==ActivationMode.OnDemand)==6,"six on-demand category slots");
            Check(catalog.Config.Favorites.Count==6&&catalog.Config.Favorites.Count(x=>x==null)==4,"six favorites with four vacant slots");
            Check(catalog.LaunchCount==0,"constructing catalog never launches on-demand tools");
            catalog.Config.Favorites[2]="music";catalog.Save();var reload=new Catalog(folder);
            Check(reload.Config.Favorites[2]=="music"&&reload.LaunchCount==0,"pinning and reloading a tool does not activate it");
            bool rejected=false;try{catalog.Connect("music",Path.Combine(folder,"absent.exe"));}catch(IOException){rejected=true;}Check(rejected,"reject missing executable");
            string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"notepad.exe");catalog.Connect("music",exe);
            Check(catalog.Connected("music")&&catalog.LaunchCount==0,"connecting a real executable does not launch it");
            Check(new Catalog(folder).Connected("music"),"tool connection persists");
            Check(Entry.ValidRoute("network")&&Entry.ValidRoute("add")&&Entry.ValidRoute("photos")&&Entry.ValidRoute("home-control")&&!Entry.ValidRoute("cmd.exe"),"IPC accepts only known routes");
            Check(Entry.Argument(["--page","memo"],"--page")=="memo","direct subpanel route");
            File.WriteAllText(Path.Combine(folder,"tools.json"),"broken{");var recovery=new Catalog(folder);
            Check(recovery.Error!=null&&Directory.GetFiles(folder,"*.corrupt-*").Length==1,"corrupt tool config preserved");
            return 0;
        }
        catch(Exception ex){report.Add(ex.ToString());return 1;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"hub-checks.txt"),report);if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }
}
