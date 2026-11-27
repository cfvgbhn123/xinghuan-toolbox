using System.Text.Json;
namespace OrbitToolbox;
internal static class XiaomiCloudCommands
{
    internal static int Login()
    {
        using var form=new Form { Text="星环工具箱 · 小米账号与空调", ClientSize=new(1060,860), MinimumSize=new(850,620), BackColor=Ui.Bg, Font=Ui.Font(), StartPosition=FormStartPosition.CenterScreen };
        using var page=new XiaomiCloudPage(Entry.Folder){Dock=DockStyle.Fill};form.Controls.Add(page);
        form.Shown+=(_,_)=>page.BeginQrSignIn();Application.Run(form);return 0;
    }
    internal static async Task<int> Read()
    {
        try
        {
            var session=new XiaomiCloudStore(Path.Combine(Entry.Folder,"home")).Load();
            if(session==null){Console.Out.WriteLine("{\"connected\":false,\"reason\":\"login_required\"}");return 1;}
            using var client=new XiaomiCloudClient(session);var devices=await client.GetDevicesAsync();
            Console.Out.WriteLine(JsonSerializer.Serialize(new{connected=true,devices=devices.Select(d=>new{d.Name,d.Model,d.SpecType,d.Online})}));
            foreach(var device in devices.Where(d=>d.Online&&d.SpecType.Contains(":air-conditioner:",StringComparison.OrdinalIgnoreCase)))
            {
                var spec=await client.GetAirConditionerSpecAsync(device);var readings=await client.ReadAirConditionerAsync(device,spec);
                Console.Out.WriteLine(JsonSerializer.Serialize(new{device.Name,device.Model,readings=spec.Properties.Where(p=>p.Readable).Select(p=>new{p.Description,p.Name,p.Unit,Value=readings.TryGetValue(p.Key,out var value)?(object)value:null})}));
            }
            return 0;
        }
        catch {Console.Out.WriteLine("{\"connected\":false,\"reason\":\"read_failed\"}");return 1;}
    }
}
