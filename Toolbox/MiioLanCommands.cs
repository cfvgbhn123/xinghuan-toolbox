using System.Text.Json;
namespace OrbitToolbox;
internal static class MiioLanCommands
{
    internal static int Import()
    {
        try
        {
            var buffer = new char[16385]; int count = 0, read;
            while (count < buffer.Length && (read = Console.In.Read(buffer, count, buffer.Length - count)) > 0) count += read;
            if (count == buffer.Length) return 1;
            var device = JsonSerializer.Deserialize<MiioLanDevice>(new string(buffer, 0, count));
            Array.Clear(buffer);
            if (device == null) return 1;
            var store = new MiioLanStore(Path.Combine(Entry.Folder, "home", "miio"));
            var devices = store.Load(); devices.RemoveAll(d => d.Ip == device.Ip); devices.Add(device); store.Save(devices);
            Console.Out.WriteLine(JsonSerializer.Serialize(new { saved = true, ip = device.Ip, model = device.Model })); return 0;
        }
        catch { Console.Out.WriteLine("{\"saved\":false}"); return 1; }
    }
    internal static async Task<int> Read(string? ip)
    {
        try
        {
            var device = new MiioLanStore(Path.Combine(Entry.Folder, "home", "miio")).Load().SingleOrDefault(d => d.Ip == ip);
            if (device == null) { Console.Out.WriteLine("{\"connected\":false,\"reason\":\"not_saved\"}"); return 1; }
            using var client = new MiioLanClient(device);
            var info = await client.InfoAsync(); var status = await client.ReadPurifierAsync();
            Console.Out.WriteLine(JsonSerializer.Serialize(new { connected = true, ip = device.Ip, model = info.Model, firmware = info.Firmware, status })); return 0;
        }
        catch { Console.Out.WriteLine("{\"connected\":false,\"reason\":\"read_failed\"}"); return 1; }
    }
    internal static async Task<int> ReadTv(string? ip)
    {
        try
        {
            using var client = new MiTvLanClient(ip ?? ""); var info = await client.GetInfoAsync();
            Console.Out.WriteLine(JsonSerializer.Serialize(new { connected = true, ip, name = info.Name, feature = info.Feature })); return 0;
        }
        catch { Console.Out.WriteLine("{\"connected\":false,\"reason\":\"read_failed\"}"); return 1; }
    }

}
