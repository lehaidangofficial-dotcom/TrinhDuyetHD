using System.IO;
using System.Reflection;

namespace HDBrowser;

/// <summary>Mã JS đi kèm (Scripts/*.js, nhúng trong HDBrowser.dll).</summary>
static class EmbeddedScripts
{
    static readonly Dictionary<string, string> Cache = [];

    public static string Get(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var s))
                return s;
            using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("HDBrowser.Scripts." + name)
                ?? throw new FileNotFoundException("Thiếu mã nhúng " + name);
            using var rd = new StreamReader(st);
            return Cache[name] = rd.ReadToEnd();
        }
    }
}

