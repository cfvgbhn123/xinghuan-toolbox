namespace OrbitToolbox;

internal enum MusicPlaybackMode { ListLoop, Shuffle, SingleLoop }

internal sealed class MusicPlaybackOrder
{
    string[] keys=[];
    readonly List<string> history=[];
    readonly List<string> remaining=[];
    int cursor=-1;
    public void Reset(){keys=[];history.Clear();remaining.Clear();cursor=-1;}
    public MusicTrack? Next(IReadOnlyList<MusicTrack> tracks,string? current,MusicPlaybackMode mode,int delta,bool automatic)
    {
        if(tracks.Count==0)return null;
        int index=-1;for(int i=0;i<tracks.Count;i++)if(tracks[i].Key==current){index=i;break;}
        if(automatic && mode==MusicPlaybackMode.SingleLoop)return tracks[index<0?0:index];
        if(mode!=MusicPlaybackMode.Shuffle)
        {
            if(index<0)return tracks[delta<0?tracks.Count-1:0];
            return tracks[(index+(delta<0?-1:1)+tracks.Count)%tracks.Count];
        }
        var nextKeys=tracks.Select(t=>t.Key).ToArray();
        if(!keys.SequenceEqual(nextKeys) || cursor<0 || history[cursor]!=current)
        {
            Reset();keys=nextKeys;
            if(index>=0){history.Add(tracks[index].Key);cursor=0;}
            remaining.AddRange(keys.Where(k=>k!=current));
        }
        if(delta<0 && cursor>0){string previous=history[--cursor];return tracks.First(t=>t.Key==previous);}
        if(delta<0 && cursor==0)return tracks[index<0?0:index];
        if(cursor+1<history.Count){string forward=history[++cursor];return tracks.First(t=>t.Key==forward);}
        if(remaining.Count==0)remaining.AddRange(keys.Where(k=>k!=current));
        string chosen=remaining.Count==0?keys[0]:remaining[Random.Shared.Next(remaining.Count)];remaining.Remove(chosen);
        history.Add(chosen);cursor=history.Count-1;
        if(history.Count>500){history.RemoveAt(0);cursor--;}
        return tracks.First(t=>t.Key==chosen);
    }
}
