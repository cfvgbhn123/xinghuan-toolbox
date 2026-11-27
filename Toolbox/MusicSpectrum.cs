using System.Numerics;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

// WASAPI loopback: reads the default speaker output, never opens the microphone.
internal sealed class MusicSpectrum : IDisposable
{
    readonly object gate = new();
    readonly float[] bands = new float[32];
    CancellationTokenSource? cancellation;
    Task? worker;
    long lastPacket;
    string? error;
    bool disposed;
    public string? Error { get { lock(gate)return error; } }
    public bool Start()
    {
        if(disposed)return false;
        if(worker is { IsCompleted:false })return cancellation is {IsCancellationRequested:false};
        cancellation?.Dispose();cancellation=new();var token=cancellation.Token;
        lock(gate){error=null;Array.Clear(bands);}
        worker=Task.Run(()=>Capture(token));
        return true;
    }
    public void Stop(){cancellation?.Cancel();lock(gate)Array.Clear(bands);}
    public void Read(float[] target)
    {
        lock(gate)
        {
            if(Environment.TickCount64-lastPacket>250)Array.Clear(bands);
            Array.Copy(bands,target,Math.Min(target.Length,bands.Length));
        }
    }
    void Capture(CancellationToken token)
    {
        object? enumerator=null,device=null,client=null,capture=null;
        IntPtr format=IntPtr.Zero;bool started=false;
        try
        {
            enumerator=new DeviceEnumerator();((IDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(0,1,out var endpoint);device=endpoint;
            var clientId=typeof(IAudioClient).GUID;endpoint.Activate(ref clientId,23,IntPtr.Zero,out client);
            var audio=(IAudioClient)client;audio.GetMixFormat(out format);
            int tag=(ushort)Marshal.ReadInt16(format,0),channels=(ushort)Marshal.ReadInt16(format,2),rate=Marshal.ReadInt32(format,4),align=(ushort)Marshal.ReadInt16(format,12),bits=(ushort)Marshal.ReadInt16(format,14);
            if(tag==65534)tag=Marshal.ReadInt32(format,24);
            if(channels<1 || align<1 || !(tag==3&&bits==32 || tag==1&&(bits==16||bits==24||bits==32)))throw new IOException("输出设备音频格式暂不支持");
            audio.Initialize(0,0x20000,1000000,0,format,IntPtr.Zero);
            var captureId=typeof(IAudioCaptureClient).GUID;audio.GetService(ref captureId,out capture);var reader=(IAudioCaptureClient)capture;
            audio.Start();started=true;
            var window=new float[2048];int filled=0;byte[] bytes=[];
            while(!token.IsCancellationRequested)
            {
                reader.GetNextPacketSize(out uint frames);
                while(frames>0 && !token.IsCancellationRequested)
                {
                    reader.GetBuffer(out var data,out frames,out uint flags,out _,out _);
                    try
                    {
                        int count=checked((int)frames*align);if(bytes.Length<count)bytes=new byte[count];
                        bool silent=(flags&2)!=0;if(!silent)Marshal.Copy(data,bytes,0,count);
                        for(int f=0;f<frames;f++)
                        {
                            // Preserve energy for out-of-phase stereo instead of cancelling it by downmixing.
                            float sample=0;
                            for(int ch=0;ch<channels;ch++)
                            {
                                int offset=f*align+ch*(bits/8);
                                float value=silent?0:tag==3?BitConverter.ToSingle(bytes,offset):bits==16?BitConverter.ToInt16(bytes,offset)/32768f:bits==24?((bytes[offset]|bytes[offset+1]<<8|bytes[offset+2]<<16)<<8)/2147483648f:BitConverter.ToInt32(bytes,offset)/2147483648f;
                                if(float.IsFinite(value) && Math.Abs(value)>Math.Abs(sample))sample=value;
                            }
                            window[filled++]=sample;
                            if(filled==window.Length){var next=Analyze(window,rate);lock(gate){Array.Copy(next,bands,bands.Length);lastPacket=Environment.TickCount64;}filled=0;}
                        }
                    }
                    finally{reader.ReleaseBuffer(frames);}
                    reader.GetNextPacketSize(out frames);
                }
                if(token.WaitHandle.WaitOne(15))break;
            }
        }
        catch(Exception ex){if(!token.IsCancellationRequested)lock(gate){error="频谱暂不可用 · "+ex.Message;Array.Clear(bands);}}
        finally
        {
            if(started)try{((IAudioClient)client!).Stop();}catch{}
            if(format!=IntPtr.Zero)Marshal.FreeCoTaskMem(format);
            foreach(var item in new[]{capture,client,device,enumerator})if(item!=null && Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
        }
    }
    internal static float[] Analyze(float[] samples,int sampleRate)
    {
        int n=samples.Length;var fft=new Complex[n];
        for(int i=0;i<n;i++)fft[i]=samples[i]*(0.5-0.5*Math.Cos(2*Math.PI*i/(n-1)));
        for(int i=1,j=0;i<n;i++){int bit=n>>1;for(;(j&bit)!=0;bit>>=1)j^=bit;j^=bit;if(i<j)(fft[i],fft[j])=(fft[j],fft[i]);}
        for(int len=2;len<=n;len<<=1)
        {
            var step=Complex.FromPolarCoordinates(1,-2*Math.PI/len);
            for(int i=0;i<n;i+=len){var w=Complex.One;for(int j=0;j<len/2;j++){var a=fft[i+j];var b=fft[i+j+len/2]*w;fft[i+j]=a+b;fft[i+j+len/2]=a-b;w*=step;}}
        }
        var result=new float[32];double max=Math.Min(16000,sampleRate/2d);
        for(int b=0;b<result.Length;b++)
        {
            int lo=Math.Clamp((int)(40*Math.Pow(max/40,b/32d)*n/sampleRate),1,n/2-1);
            int hi=Math.Clamp((int)Math.Ceiling(40*Math.Pow(max/40,(b+1)/32d)*n/sampleRate),lo+1,n/2);
            double peak=0;for(int i=lo;i<hi;i++)peak=Math.Max(peak,fft[i].Magnitude*4/n);
            result[b]=(float)Math.Clamp((20*Math.Log10(Math.Max(1e-8,peak))+65)/65,0,1);
        }
        return result;
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;Stop();
        var cts=cancellation;if(worker!=null)_=worker.ContinueWith(_=>cts?.Dispose());else cts?.Dispose();
    }

    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]class DeviceEnumerator { }
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow,uint mask,out IntPtr devices);
        void GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IDevice
    {
        void Activate(ref Guid iid,uint context,IntPtr parameters,[MarshalAs(UnmanagedType.IUnknown)]out object instance);
    }
    [ComImport,Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IAudioClient
    {
        void Initialize(int mode,uint flags,long duration,long periodicity,IntPtr format,IntPtr session);
        void GetBufferSize(out uint frames);void GetStreamLatency(out long latency);void GetCurrentPadding(out uint padding);
        [PreserveSig]int IsFormatSupported(int mode,IntPtr format,out IntPtr closest);
        void GetMixFormat(out IntPtr format);void GetDevicePeriod(out long normal,out long minimum);
        void Start();void Stop();void Reset();void SetEventHandle(IntPtr handle);
        void GetService(ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)]out object service);
    }
    [ComImport,Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data,out uint frames,out uint flags,out ulong devicePosition,out ulong counterPosition);
        void ReleaseBuffer(uint frames);void GetNextPacketSize(out uint frames);
    }
}
