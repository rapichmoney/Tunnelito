namespace Tunnelito;

public static class ServerLatencyOrder
{
    public static IEnumerable<Profile> Sort(IEnumerable<Profile> profiles,IReadOnlyDictionary<string,long?> delays,bool descending=false)
    {
        long? Delay(Profile p)=>delays.TryGetValue(p.Id,out var value)&&value>=0?value:null;
        return profiles.OrderBy(p=>!Delay(p).HasValue).ThenBy(p=>descending?-(Delay(p)??0):Delay(p)??0);
    }
}
